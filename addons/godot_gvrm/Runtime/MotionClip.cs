using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;

namespace GodotGvrm;

/// <summary>A motion clip for GvrmSkeleton: Mixamo .fbx or .vrma (VRMC_vrm_animation 1.0).</summary>
public sealed class MotionClip
{
    public double Duration { get; } = 1.0 / 30.0;

    private readonly List<(string bone, float[] times, float[] values, Quaternion parent, Quaternion inverse)> _rotations = new();
    private readonly (float[] times, float[] values, float[] parent, double height)? _hips;

    public MotionClip(byte[] file)
    {
        if (file.Length < 4) throw new InvalidOperationException("MotionClip: empty file");
        if (file[0] != (byte)'g')
        {
            var mixamo = MixamoParser.Read(file);
            foreach (var r in mixamo.Rotations)
            {
                _rotations.Add((r.Bone, r.Times, r.Values, r.ParentRest, r.InverseRest));
                if (r.Times.Length > 0) Duration = Math.Max(Duration, r.Times[^1]);
            }
            if (mixamo.Hips != null)
                _hips = (mixamo.Hips.Times, mixamo.Hips.Values, GvrmMath.Identity(), mixamo.Hips.Height);
            return;
        }

        // GLB (.vrma)
        int jsonLen = BitConverter.ToInt32(file, 12);
        using var doc = JsonDocument.Parse(file.AsMemory(20, jsonLen));
        var root = doc.RootElement;
        int binOff = 20 + jsonLen + 8;

        var nodesEl = root.GetProperty("nodes");
        int nodeCount = nodesEl.GetArrayLength();
        var nodes = new GvrmNode[nodeCount];
        for (int i = 0; i < nodeCount; i++)
        {
            var n = nodesEl[i];
            var gn = new GvrmNode();
            if (n.TryGetProperty("translation", out var tr))
                gn.Translation = new Vector3(tr[0].GetSingle(), tr[1].GetSingle(), tr[2].GetSingle());
            if (n.TryGetProperty("rotation", out var rt))
                gn.Rotation = GvrmMath.QNorm(new Quaternion(rt[0].GetSingle(), rt[1].GetSingle(), rt[2].GetSingle(), rt[3].GetSingle()));
            if (n.TryGetProperty("scale", out var sc))
                gn.Scale = new Vector3(sc[0].GetSingle(), sc[1].GetSingle(), sc[2].GetSingle());
            nodes[i] = gn;
        }
        for (int i = 0; i < nodeCount; i++)
            if (nodesEl[i].TryGetProperty("children", out var ch))
                foreach (var c in ch.EnumerateArray())
                    nodes[c.GetInt32()].Parent = i;

        var world = new float[nodeCount][];
        var visited = new bool[nodeCount];
        void Visit(int idx)
        {
            if (visited[idx]) return;
            if (nodes[idx].Parent >= 0) Visit(nodes[idx].Parent);
            visited[idx] = true;
            var local = GvrmMath.Compose(nodes[idx].Translation, nodes[idx].Rotation, nodes[idx].Scale);
            world[idx] = nodes[idx].Parent < 0 ? local : GvrmMath.Mul(world[nodes[idx].Parent], local);
        }
        for (int i = 0; i < nodeCount; i++) Visit(i);

        var bones = new Dictionary<int, string>();
        foreach (var p in root.GetProperty("extensions").GetProperty("VRMC_vrm_animation").GetProperty("humanoid").GetProperty("humanBones").EnumerateObject())
            bones[p.Value.GetProperty("node").GetInt32()] = p.Name;

        var accessors = root.GetProperty("accessors");
        var bufferViews = root.GetProperty("bufferViews");
        float[] ReadAcc(int accIdx)
        {
            var a = accessors[accIdx];
            var v = bufferViews[a.GetProperty("bufferView").GetInt32()];
            int stride = a.GetProperty("type").GetString() switch { "SCALAR" => 1, "VEC3" => 3, _ => 4 };
            int count = a.GetProperty("count").GetInt32() * stride;
            int off = binOff + (v.TryGetProperty("byteOffset", out var vo) ? vo.GetInt32() : 0) + (a.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0);
            var o = new float[count];
            Buffer.BlockCopy(file, off, o, 0, count * 4);
            return o;
        }

        var anim = root.GetProperty("animations")[0];
        var samplers = anim.GetProperty("samplers");
        foreach (var ch in anim.GetProperty("channels").EnumerateArray())
        {
            var tgt = ch.GetProperty("target");
            if (!tgt.TryGetProperty("node", out var niEl)) continue;
            int i = niEl.GetInt32();
            if (!bones.TryGetValue(i, out var bone)) continue;
            var smp = samplers[ch.GetProperty("sampler").GetInt32()];
            var times = ReadAcc(smp.GetProperty("input").GetInt32());
            var values = ReadAcc(smp.GetProperty("output").GetInt32());
            int p = nodes[i].Parent;
            if (times.Length > 0) Duration = Math.Max(Duration, times[^1]);
            string path = tgt.GetProperty("path").GetString() ?? "";
            if (path == "rotation")
                _rotations.Add((bone, times, values, p < 0 ? Quaternion.Identity : GvrmMath.RotationOf(world[p]), GvrmMath.QInv(GvrmMath.RotationOf(world[i]))));
            else if (bone == "hips" && path == "translation")
                _hips = (times, values, p < 0 ? GvrmMath.Identity() : world[p], GvrmMath.TranslationOf(world[i]).Y);
        }
    }

    public void Apply(GvrmSkeleton skeleton, double t)
    {
        foreach (var (bone, times, v, parent, inverse) in _rotations)
        {
            var (a, b, w) = At(times, t);
            var p = new Quaternion(v[a * 4], v[a * 4 + 1], v[a * 4 + 2], v[a * 4 + 3]);
            var q = new Quaternion(v[b * 4], v[b * 4 + 1], v[b * 4 + 2], v[b * 4 + 3]);
            var slerped = Quaternion.Slerp(p, q, (float)w);
            var n = GvrmMath.QMul(GvrmMath.QMul(parent, GvrmMath.QNorm(slerped)), inverse);
            skeleton.SetNormalizedRotation(bone, GvrmMath.QNorm(n));
        }
        if (_hips is { } h && h.height > 1e-6)
        {
            var (a, b, w) = At(h.times, t);
            var v = h.values;
            var pa = new Vector3(v[a * 3], v[a * 3 + 1], v[a * 3 + 2]);
            var pb = new Vector3(v[b * 3], v[b * 3 + 1], v[b * 3 + 2]);
            var p = GvrmMath.TransformPoint(h.parent, Vector3.Lerp(pa, pb, (float)w)) * (float)(skeleton.HipsRest.Y / h.height);
            skeleton.SetNormalizedHipsPosition(p);
        }
    }

    private static (int a, int b, double w) At(float[] times, double t)
    {
        int i = Array.BinarySearch(times, (float)t);
        if (i < 0) i = ~i;
        if (i == 0) return (0, 0, 0.0);
        if (i >= times.Length) return (times.Length - 1, times.Length - 1, 0.0);
        return (i - 1, i, (t - times[i - 1]) / (times[i] - times[i - 1]));
    }
}
