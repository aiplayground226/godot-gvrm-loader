using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Numerics;

namespace GodotGvrm
{
    /// <summary>Parses a Mixamo FBX (text or binary) into rotation/translation tracks.</summary>
    internal static class MixamoParser
    {
        internal sealed class Node
        {
            public string Name = "";
            public readonly List<object> Values = new();
            public List<Node> Children = new();

            public long Id(int i) => (long)(double)Values[i];
            public string? Text(int i) => i < Values.Count ? Values[i] as string : null;
            public Node? Child(string name) => Children.Find(c => c.Name == name);
        }

        internal sealed class JointTrack
        {
            public string Bone = "";
            public float[] Times = Array.Empty<float>();
            public float[] Values = Array.Empty<float>();
            public Quaternion ParentRest = Quaternion.Identity;
            public Quaternion InverseRest = Quaternion.Identity;
        }

        internal sealed class HipsTrack
        {
            public float[] Times = Array.Empty<float>();
            public float[] Values = Array.Empty<float>();
            public double Height;
        }

        internal sealed class Result
        {
            public List<JointTrack> Rotations = new();
            public HipsTrack? Hips;
        }

        static List<Node> ParseText(string text)
        {
            var open = new Stack<Node>();
            open.Push(new Node());
            Node? last = null;
            var property = new Regex(@"^(\w+):(.*)$");
            var words = new Regex("\"([^\"]*)\"|[^\\s,{]+");

            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == ';') continue;
                if (line[0] == '}')
                {
                    var node = open.Pop();
                    if (node.Children.Count > 0 && node.Children[0].Name == "a")
                    {
                        var array = node.Children[0].Values.Select(v => (double)v).ToArray();
                        node.Values.Clear();
                        node.Values.Add(array);
                    }
                    continue;
                }
                var m = property.Match(line);
                if (m.Success)
                {
                    last = new Node { Name = m.Groups[1].Value };
                    open.Peek().Children.Add(last);
                }
                foreach (Match w in words.Matches(m.Success ? m.Groups[2].Value : line))
                {
                    last!.Values.Add(
                        w.Groups[1].Success ? w.Groups[1].Value
                        : double.TryParse(w.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d
                        : w.Value);
                }
                if (m.Success && line[^1] == '{') open.Push(last!);
            }
            return open.Peek().Children;
        }

        static List<Node> ParseBinary(byte[] file)
        {
            var r = new BinaryReader(new MemoryStream(file));
            var stream = r.BaseStream;
            stream.Position = 23;
            bool wide = r.ReadUInt32() >= 7500;

            long Size() => wide ? r.ReadInt64() : r.ReadUInt32();

            static double Number(BinaryReader r, char type) => type switch
            {
                'C' or 'B' => r.ReadByte(),
                'Y' => r.ReadInt16(),
                'I' => r.ReadInt32(),
                'F' => r.ReadSingle(),
                'D' => r.ReadDouble(),
                'L' => r.ReadInt64(),
                _ => throw new Exception($"gvrm: an .fbx value of type {type}"),
            };

            object Value()
            {
                char type = (char)r.ReadByte();
                if (type is 'S' or 'R')
                {
                    var b = r.ReadBytes(r.ReadInt32());
                    return type == 'S' ? Encoding.UTF8.GetString(b) : "";
                }
                if (char.IsUpper(type)) return Number(r, type);
                int n = r.ReadInt32();
                bool packed = r.ReadInt32() != 0;
                var raw = r.ReadBytes(r.ReadInt32());
                Stream data = packed
                    ? new DeflateStream(new MemoryStream(raw, 2, raw.Length - 2), CompressionMode.Decompress)
                    : new MemoryStream(raw);
                var a = new BinaryReader(new BufferedStream(data));
                var o = new double[n];
                for (int i = 0; i < n; i++) o[i] = Number(a, char.ToUpperInvariant(type));
                return o;
            }

            List<Node> Nodes(long end)
            {
                var o = new List<Node>();
                while (stream.Position < end)
                {
                    long stop = Size(), count = Size();
                    Size();
                    int n = r.ReadByte();
                    if (stop == 0) break;
                    var node = new Node { Name = Encoding.ASCII.GetString(r.ReadBytes(n)) };
                    for (long i = 0; i < count; i++) node.Values.Add(Value());
                    node.Children = Nodes(stop);
                    stream.Position = stop;
                    o.Add(node);
                }
                return o;
            }

            return Nodes(file.Length);
        }

        static Dictionary<string, string> BuildBoneMap()
        {
            var o = new Dictionary<string, string>
            {
                ["Hips"] = "hips",
                ["Spine"] = "spine",
                ["Spine1"] = "chest",
                ["Spine2"] = "upperChest",
                ["Neck"] = "neck",
                ["Head"] = "head",
            };
            foreach (var (a, b) in new[] { ("Left", "left"), ("Right", "right") })
            {
                foreach (var (k, v) in new[]
                {
                    ("Shoulder", "Shoulder"), ("Arm", "UpperArm"), ("ForeArm", "LowerArm"),
                    ("Hand", "Hand"), ("UpLeg", "UpperLeg"), ("Leg", "LowerLeg"),
                    ("Foot", "Foot"), ("ToeBase", "Toes"),
                })
                    o[a + k] = b + v;

                foreach (var (finger, name) in new[]
                {
                    ("Thumb", "Thumb"), ("Index", "Index"), ("Middle", "Middle"),
                    ("Ring", "Ring"), ("Pinky", "Little"),
                })
                {
                    var parts = finger == "Thumb"
                        ? new[] { "Metacarpal", "Proximal", "Distal" }
                        : new[] { "Proximal", "Intermediate", "Distal" };
                    for (int i = 0; i < 3; i++)
                        o[$"{a}Hand{finger}{i + 1}"] = b + name + parts[i];
                }
            }
            return o;
        }

        /// <summary>Euler degrees about X, then Y, then Z → quaternion.</summary>
        static Quaternion Euler(double[] e)
        {
            var qx = Quaternion.CreateFromAxisAngle(Vector3.UnitX, (float)(e[0] * Math.PI / 180.0));
            var qy = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)(e[1] * Math.PI / 180.0));
            var qz = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)(e[2] * Math.PI / 180.0));
            return qz * qy * qx;
        }

        public static Result Read(byte[] file)
        {
            string start = Encoding.ASCII.GetString(file, 0, Math.Min(file.Length, 11));
            if (start != "Kaydara FBX" && !start.StartsWith("; FBX"))
                throw new Exception("gvrm: neither a .vrma nor an .fbx");

            var top = start[0] == ';' ? ParseText(Encoding.UTF8.GetString(file)) : ParseBinary(file);

            var objects = new Dictionary<long, Node>();
            foreach (var n in top.Find(n => n.Name == "Objects")!.Children)
                objects[n.Id(0)] = n;

            var links = top.Find(n => n.Name == "Connections")!.Children
                .Select(n => (from: n.Id(1), to: n.Id(2), what: n.Text(3)))
                .ToList();

            static string Title(Node n) =>
                Regex.Replace(n.Text(1)!.Split('\0')[0], @"^\w+::", "");

            static double[] Property(Node n, string name)
            {
                var p = n.Child("Properties70")?.Children.Find(c => c.Text(0) == name);
                return p == null
                    ? new double[3]
                    : new[] { (double)p.Values[4], (double)p.Values[5], (double)p.Values[6] };
            }

            var stacks = objects.Where(o => o.Value.Name == "AnimationStack").ToList();
            if (stacks.Count == 0) throw new Exception("gvrm: the .fbx has no animation");
            long stack = stacks.Where(o => Title(o.Value) == "mixamo.com")
                .Concat(stacks).First().Key;

            var layers = links.Where(l => l.to == stack).Select(l => l.from).ToHashSet();
            var moving = links.Where(l => layers.Contains(l.to)).Select(l => l.from).ToHashSet();

            var joints = objects
                .Where(o => o.Value.Name == "Model" && o.Value.Text(2) == "LimbNode")
                .ToDictionary(o => o.Key, o => o.Value);

            var parents = new Dictionary<long, long>();
            foreach (var l in links)
                if (l.what == null && joints.ContainsKey(l.from) && joints.ContainsKey(l.to))
                    parents[l.from] = l.to;

            Quaternion Before(long id) => Euler(Property(joints[id], "PreRotation"));

            Quaternion Rest(long id) => Above(id) * Before(id) * Euler(Property(joints[id], "Lcl Rotation"));

            Quaternion Above(long id) =>
                parents.TryGetValue(id, out long p) ? Rest(p) : Quaternion.Identity;

            (float[] times, double[][] keys)? Curves(long id, string what)
            {
                long node = links
                    .Where(l => l.to == id && l.what == what && moving.Contains(l.from))
                    .Select(l => l.from)
                    .FirstOrDefault();
                if (node == 0) return null;

                var still = Property(joints[id], what);
                var axes = new (double[] times, double[] values)?[3];

                foreach (var l in links)
                {
                    if (l.to == node && objects.TryGetValue(l.from, out var c))
                    {
                        int axis = l.what![^1] - 'X';
                        axes[axis] = (
                            (double[])c.Child("KeyTime")!.Values[0],
                            (double[])c.Child("KeyValueFloat")!.Values[0]);
                    }
                }

                var times = axes.Where(a => a != null)
                    .Select(a => a!.Value.times)
                    .OrderByDescending(t => t.Length)
                    .FirstOrDefault();
                if (times == null) return null;

                double At(int k, double t)
                {
                    if (axes[k] is not { } c) return still[k];
                    int i = Array.BinarySearch(c.times, (float)t);
                    if (i >= 0) return c.values[i];
                    i = ~i;
                    if (i == 0 || i == c.times.Length) return c.values[Math.Min(i, c.times.Length - 1)];
                    return c.values[i - 1] + (c.values[i] - c.values[i - 1])
                        * (t - c.times[i - 1]) / (c.times[i] - c.times[i - 1]);
                }

                return (
                    times.Select(t => (float)(t / 46186158000.0)).ToArray(),
                    times.Select(t => new[] { At(0, t), At(1, t), At(2, t) }).ToArray()
                );
            }

            var bones = BuildBoneMap();
            var result = new Result();

            foreach (var (id, n) in joints)
            {
                string cleanName = Regex.Replace(Title(n), @"^mixamorig\d*:?", "");
                if (!bones.TryGetValue(cleanName, out string? bone)) continue;

                Quaternion before = Before(id);

                if (Curves(id, "Lcl Rotation") is { } turns)
                {
                    var track = new JointTrack
                    {
                        Bone = bone,
                        Times = turns.times,
                        ParentRest = Above(id),
                        InverseRest = Quaternion.Inverse(Rest(id)),
                        Values = turns.keys.SelectMany(e =>
                        {
                            Quaternion q = before * Euler(e);
                            return new[] { q.X, q.Y, q.Z, q.W };
                        }).ToArray(),
                    };
                    result.Rotations.Add(track);
                }

                if (bone == "hips" && Curves(id, "Lcl Translation") is { } moves)
                {
                    result.Hips = new HipsTrack
                    {
                        Times = moves.times,
                        Values = moves.keys.SelectMany(p => p.Select(v => (float)v)).ToArray(),
                        Height = Property(n, "Lcl Translation")[1],
                    };
                }
            }

            if (result.Rotations.Count == 0)
                throw new Exception("gvrm: the .fbx has no joints by Mixamo's names");

            return result;
        }
    }
}


