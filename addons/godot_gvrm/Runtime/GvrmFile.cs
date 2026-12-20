using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace GodotGvrm;

public sealed class GvrmNode
{
    public string Name = "";
    public int Parent = -1;
    public Vector3 Translation;
    public Quaternion Rotation = Quaternion.Identity;
    public Vector3 Scale = Vector3.One;
}

public sealed class GvrmJoint
{
    public string Name = "";
    public int Node = -1;
    public float[] InverseBind = new float[16];
}

public sealed class GvrmHelperTerm
{
    public int Source;
    public Vector3 TwistAxis;
    public Vector3? SwingAxis;
    public float Weight;
}

public sealed class GvrmHelper
{
    public int Joint;
    public int Parent;
    public Vector3 Pivot;
    public List<GvrmHelperTerm> Terms = new();
}

public sealed class GvrmFileData
{
    public GvrmNode[] Nodes = [];
    public int[] NodeOrder = [];
    public Dictionary<string, int> Humanoid = new();
    public float[] RootMatrix = GvrmMath.Identity();
    public GvrmJoint[] Joints = [];
    public GvrmHelper[] Helpers = [];
    public SplatData Splats = null!;
    public Quaternion PlaceRotation = new(0, 1, 0, 0);
    public Vector3 PlaceTranslation = Vector3.Zero;
    public ushort[] SkinJoints = [];
    public byte[] SkinWeights = [];
    public float Floor;
}

public static class GvrmFile
{
    public static GvrmFileData Load(string path) => Load(File.ReadAllBytes(path));

    public static GvrmFileData Load(byte[] bytes)
    {
        var r = new BinaryReader(new MemoryStream(bytes, false));
        if (r.ReadUInt32() != 0x46546C67) throw new InvalidDataException("Not a GLB file");
        r.ReadUInt32(); // version
        r.ReadUInt32(); // total length
        var jsonLen = r.ReadUInt32();
        var jsonType = r.ReadUInt32();
        if (jsonType != 0x4E4F534A) throw new InvalidDataException("Missing JSON chunk");
        using var json = JsonDocument.Parse(r.ReadBytes((int)jsonLen));
        var root = json.RootElement;

        // Find BIN chunk
        long pos = 20 + jsonLen;
        byte[] bin = [];
        while (pos + 8 <= bytes.Length)
        {
            var chunkLen = BitConverter.ToUInt32(bytes, (int)pos);
            var chunkType = BitConverter.ToUInt32(bytes, (int)pos + 4);
            if (chunkType == 0x004E4942)
            {
                bin = new byte[chunkLen];
                Array.Copy(bytes, pos + 8, bin, 0, chunkLen);
                break;
            }
            pos += 8 + chunkLen;
        }

        var data = new GvrmFileData();
        var ext = root.GetProperty("extensions");
        var gvrm = ext.GetProperty("GVRM_avatar");
        var specVer = gvrm.GetProperty("specVersion").GetString()!;
        if (!specVer.StartsWith("3.")) throw new InvalidDataException($"Unsupported GVRM spec: {specVer}");

        var splatMesh = gvrm.GetProperty("splatMesh").GetInt32();
        data.Floor = gvrm.TryGetProperty("floor", out var fl) ? fl.GetSingle() : 0f;

        // --- Accessor helpers ---
        var accessors = root.GetProperty("accessors");
        var bufferViews = root.GetProperty("bufferViews");

        static int TypeComponents(string? type) => type switch
        {
            "SCALAR" => 1,
            "VEC2" => 2,
            "VEC3" => 3,
            "VEC4" => 4,
            "MAT2" => 4,
            "MAT3" => 9,
            "MAT4" => 16,
            _ => 1,
        };

        float[] ReadAccessorFloats(int idx)
        {
            var acc = accessors[idx];
            var bvIdx = acc.GetProperty("bufferView").GetInt32();
            var bv = bufferViews[bvIdx];
            int comp = TypeComponents(acc.GetProperty("type").GetString());
            int count = acc.GetProperty("count").GetInt32() * comp;
            int off = (bv.TryGetProperty("byteOffset", out var bo) ? bo.GetInt32() : 0)
                    + (acc.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0);
            var result = new float[count];
            Buffer.BlockCopy(bin, off, result, 0, count * 4);
            return result;
        }

        byte[] ReadAccessorBytes(int idx)
        {
            var acc = accessors[idx];
            var bvIdx = acc.GetProperty("bufferView").GetInt32();
            var bv = bufferViews[bvIdx];
            int comp = TypeComponents(acc.GetProperty("type").GetString());
            int count = acc.GetProperty("count").GetInt32() * comp;
            int off = (bv.TryGetProperty("byteOffset", out var bo) ? bo.GetInt32() : 0)
                    + (acc.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0);
            int ct = acc.GetProperty("componentType").GetInt32();
            var result = new byte[count];
            if (ct == 5121)
                Array.Copy(bin, off, result, 0, count);
            else if (ct == 5123)
                for (int i = 0; i < count; i++)
                    result[i] = (byte)Math.Min((int)BitConverter.ToUInt16(bin, off + i * 2), 255);
            else throw new InvalidDataException($"Unsupported componentType {ct} for byte accessor");
            return result;
        }

        ushort[] ReadAccessorUShorts(int idx)
        {
            var acc = accessors[idx];
            var bvIdx = acc.GetProperty("bufferView").GetInt32();
            var bv = bufferViews[bvIdx];
            int comp = TypeComponents(acc.GetProperty("type").GetString());
            int count = acc.GetProperty("count").GetInt32() * comp;
            int off = (bv.TryGetProperty("byteOffset", out var bo) ? bo.GetInt32() : 0)
                    + (acc.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0);
            int ct = acc.GetProperty("componentType").GetInt32();
            var result = new ushort[count];
            if (ct == 5123)
                for (int i = 0; i < count; i++)
                    result[i] = BitConverter.ToUInt16(bin, off + i * 2);
            else if (ct == 5121)
                for (int i = 0; i < count; i++)
                    result[i] = bin[off + i];
            else throw new InvalidDataException($"Unsupported componentType {ct} for ushort accessor");
            return result;
        }

        var nodesArr = root.GetProperty("nodes");
        int nodeCount = nodesArr.GetArrayLength();
        data.Nodes = new GvrmNode[nodeCount];
        var world = new float[nodeCount][];

        static float[] ReadJsonFloats(JsonElement el)
        {
            var arr = new float[el.GetArrayLength()];
            int idx = 0;
            foreach (var item in el.EnumerateArray()) arr[idx++] = item.GetSingle();
            return arr;
        }

        for (int i = 0; i < nodeCount; i++)
        {
            var n = nodesArr[i];
            var node = new GvrmNode();
            if (n.TryGetProperty("name", out var nm)) node.Name = nm.GetString() ?? "";
            if (n.TryGetProperty("matrix", out var mat))
            {
                var m = ReadJsonFloats(mat);
                node.Translation = GvrmMath.TranslationOf(m);
                node.Rotation = GvrmMath.RotationOf(m);
                node.Scale = GvrmMath.ScaleOf(m);
            }
            else
            {
                if (n.TryGetProperty("translation", out var tr))
                {
                    var t = ReadJsonFloats(tr);
                    node.Translation = new Vector3(t[0], t[1], t[2]);
                }
                if (n.TryGetProperty("rotation", out var rt))
                {
                    var rq = ReadJsonFloats(rt);
                    node.Rotation = GvrmMath.QNorm(new Quaternion(rq[0], rq[1], rq[2], rq[3]));
                }
                if (n.TryGetProperty("scale", out var sc))
                {
                    var v = ReadJsonFloats(sc);
                    node.Scale = new Vector3(v[0], v[1], v[2]);
                }
            }
            data.Nodes[i] = node;
        }

        for (int i = 0; i < nodeCount; i++)
        {
            if (nodesArr[i].TryGetProperty("children", out var ch))
                foreach (var c in ch.EnumerateArray())
                    data.Nodes[c.GetInt32()].Parent = i;
        }

        var order = new List<int>(nodeCount);
        var visited = new bool[nodeCount];
        void Visit(int idx)
        {
            if (visited[idx]) return;
            if (data.Nodes[idx].Parent >= 0) Visit(data.Nodes[idx].Parent);
            visited[idx] = true;
            order.Add(idx);
        }
        for (int i = 0; i < nodeCount; i++) Visit(i);

        data.NodeOrder = order.ToArray();
        foreach (int i in data.NodeOrder)
        {
            var n = data.Nodes[i];
            var local = GvrmMath.Compose(n.Translation, n.Rotation, n.Scale);
            world[i] = n.Parent >= 0 ? GvrmMath.Mul(world[n.Parent], local) : local;
        }

        // --- Humanoid ---
        var vrm = ext.GetProperty("VRMC_vrm");
        if (vrm.TryGetProperty("humanoid", out var humanoid) &&
            humanoid.TryGetProperty("humanBones", out var humanBones))
        {
            foreach (var bone in humanBones.EnumerateObject())
            {
                var nodeIdx = bone.Value.GetProperty("node").GetInt32();
                data.Humanoid[bone.Name] = nodeIdx;
            }
        }

        // --- Skins / Joints ---
        var skins = root.GetProperty("skins");
        var skin0 = skins[0];
        var jointsEl = skin0.GetProperty("joints");
        var skinJoints = new int[jointsEl.GetArrayLength()];
        for (int i = 0; i < skinJoints.Length; i++) skinJoints[i] = jointsEl[i].GetInt32();

        float[] ibmData = [];
        if (skin0.TryGetProperty("inverseBindMatrices", out var ibmAcc))
            ibmData = ReadAccessorFloats(ibmAcc.GetInt32());

        var jointCount = skinJoints.Length;
        data.Joints = new GvrmJoint[jointCount];

        // Reverse map: node index -> bone name
        var nodeToBone = new Dictionary<int, string>();
        foreach (var (bone, nodeIdx) in data.Humanoid)
            nodeToBone[nodeIdx] = bone;

        for (int j = 0; j < jointCount; j++)
        {
            var joint = new GvrmJoint();
            var nodeIdx = skinJoints[j];
            if (nodeToBone.TryGetValue(nodeIdx, out var boneName))
            {
                joint.Name = boneName;
                joint.Node = nodeIdx;
            }
            else
            {
                joint.Name = data.Nodes[nodeIdx].Name;
                joint.Node = -1;
            }

            if (ibmData.Length >= (j + 1) * 16)
                Array.Copy(ibmData, j * 16, joint.InverseBind, 0, 16);
            else
                joint.InverseBind = GvrmMath.Identity();

            data.Joints[j] = joint;
        }

        // --- Helpers ---
        var helpers = new List<GvrmHelper>();
        for (int j = 0; j < jointCount; j++)
        {
            var joint = data.Joints[j];
            if (joint.Node >= 0) continue;

            var nodeIdx = skinJoints[j];
            var node = data.Nodes[nodeIdx];
            var helper = new GvrmHelper();

            helper.Parent = node.Parent >= 0 ? Array.IndexOf(skinJoints, node.Parent) : -1;
            helper.Pivot = GvrmMath.TranslationOf(GvrmMath.Invert(joint.InverseBind));

            // Read constraints from node extensions
            if (nodesArr[nodeIdx].TryGetProperty("extensions", out var nodeExt) &&
                nodeExt.TryGetProperty("GVRM_node_constraint", out var constraint) &&
                constraint.TryGetProperty("constraints", out var constraints))
            {
                foreach (var c in constraints.EnumerateArray())
                {
                    var term = new GvrmHelperTerm();
                    var srcNode = c.GetProperty("source").GetInt32();
                    term.Source = Array.IndexOf(skinJoints, srcNode);

                    var ta = c.GetProperty("twistAxis");
                    term.TwistAxis = new Vector3(ta[0].GetSingle(), ta[1].GetSingle(), ta[2].GetSingle());

                    if (c.TryGetProperty("swingAxis", out var sa))
                        term.SwingAxis = new Vector3(sa[0].GetSingle(), sa[1].GetSingle(), sa[2].GetSingle());

                    term.Weight = c.TryGetProperty("weight", out var w) ? w.GetSingle() : 1f;
                    helper.Terms.Add(term);
                }
            }

            helper.Joint = j;
            helpers.Add(helper);
        }
        data.Helpers = helpers.ToArray();

        // --- Factor hips rest rotation ---
        if (data.Humanoid.TryGetValue("hips", out var hips))
        {
            var stand = GvrmMath.RotationOf(world[hips]);
            data.RootMatrix = GvrmMath.ComposeRigid(Vector3.Zero, stand);
            data.Nodes[hips].Parent = -1;
            data.Nodes[hips].Translation = GvrmMath.QRot(GvrmMath.QInv(stand), GvrmMath.TranslationOf(world[hips]));
            data.Nodes[hips].Rotation = Quaternion.Identity;
        }

        // --- SPZ splats ---
        var meshes = root.GetProperty("meshes");
        var prim = meshes[splatMesh].GetProperty("primitives")[0];
        var primExt = prim.GetProperty("extensions");
        var khrGvrm = primExt.GetProperty("KHR_gaussian_splatting");
        var spzExt = khrGvrm.GetProperty("extensions").GetProperty("KHR_gaussian_splatting_compression_spz_2");
        var bvIdx = spzExt.GetProperty("bufferView").GetInt32();
        var bv = bufferViews[bvIdx];
        var bvOff = bv.TryGetProperty("byteOffset", out var bvBo) ? bvBo.GetInt32() : 0;
        var bvLen = bv.GetProperty("byteLength").GetInt32();
        var spzBytes = new byte[bvLen];
        Array.Copy(bin, bvOff, spzBytes, 0, bvLen);
        data.Splats = SpzDecoder.Decode(spzBytes);

        // --- Skin weights ---
        var attrs = prim.GetProperty("attributes");
        var splatCount = data.Splats.Count;

        // JOINTS_0
        var joints0Acc = attrs.GetProperty("JOINTS_0").GetInt32();
        var joints0Raw = ReadAccessorUShorts(joints0Acc);
        data.SkinJoints = new ushort[splatCount * 4];
        Array.Copy(joints0Raw, data.SkinJoints, Math.Min(joints0Raw.Length, data.SkinJoints.Length));

        // WEIGHTS_0
        var weights0Acc = attrs.GetProperty("WEIGHTS_0").GetInt32();
        var weights0Raw = ReadAccessorBytes(weights0Acc);
        data.SkinWeights = new byte[splatCount * 4];
        Array.Copy(weights0Raw, data.SkinWeights, Math.Min(weights0Raw.Length, data.SkinWeights.Length));

        // Fix zero-weight splats
        for (int i = 0; i < splatCount; i++)
        {
            int base4 = i * 4;
            if (data.SkinWeights[base4] == 0 && data.SkinWeights[base4 + 1] == 0 &&
                data.SkinWeights[base4 + 2] == 0 && data.SkinWeights[base4 + 3] == 0)
            {
                data.SkinJoints[base4] = 0;
                data.SkinWeights[base4] = 255;
            }
        }

        return data;
    }

    private static int[] ReadAccessorInts(JsonElement accIdx)
    {
        // This is a simplified accessor read for int arrays (joints)
        // We need access to the full GLB context, so we inline it
        throw new NotSupportedException("Use inline version");
    }
}
