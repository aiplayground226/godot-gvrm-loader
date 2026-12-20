using System;
using System.Collections.Generic;
using System.Numerics;

namespace GodotGvrm
{
    public sealed class GvrmSkeleton
    {
        public GvrmNode[] Nodes { get; }
        public int[] Order { get; }
        public Dictionary<string, int> Humanoid { get; }
        public Vector3 HipsRest { get; }

        private readonly Vector3[] _localT;
        private readonly Quaternion[] _localR;
        private readonly Quaternion[] _parentRest;
        private readonly float[] _hipsParentInverse;
        private readonly int _hips;

        private readonly Dictionary<string, Quaternion> _rotations = new();
        private Vector3? _hipsPos;

        public GvrmSkeleton(GvrmNode[] nodes, int[] order, Dictionary<string, int> humanoid)
        {
            Nodes = nodes;
            Order = order;
            Humanoid = humanoid;

            int n = nodes.Length;
            _localT = new Vector3[n];
            _localR = new Quaternion[n];
            _parentRest = new Quaternion[n];

            for (int i = 0; i < n; i++)
            {
                _localT[i] = nodes[i].Translation;
                _localR[i] = nodes[i].Rotation;
            }

            var rest = WorldMatrices();
            for (int i = 0; i < n; i++)
                _parentRest[i] = nodes[i].Parent < 0 ? Quaternion.Identity : GvrmMath.RotationOf(rest[nodes[i].Parent]);

            if (!humanoid.TryGetValue("hips", out _hips))
                throw new InvalidOperationException("gvrm: missing humanoid hips bone");
            HipsRest = GvrmMath.TranslationOf(rest[_hips]);
            _hipsParentInverse = nodes[_hips].Parent < 0
                ? GvrmMath.Identity()
                : GvrmMath.Invert(rest[nodes[_hips].Parent]);
        }

        public void SetNormalizedRotation(string bone, Quaternion q) => _rotations[bone] = q;
        public void SetNormalizedHipsPosition(Vector3? p) => _hipsPos = p;

        public void ResetNormalizedPose()
        {
            _rotations.Clear();
            _hipsPos = null;
        }

        public void Apply()
        {
            foreach (var (bone, i) in Humanoid)
            {
                Quaternion p = _parentRest[i];
                Quaternion q = _rotations.TryGetValue(bone, out var rq) ? rq : Quaternion.Identity;
                _localR[i] = GvrmMath.QMul(GvrmMath.QMul(GvrmMath.QMul(GvrmMath.QInv(p), q), p), Nodes[i].Rotation);
            }

            _localT[_hips] = GvrmMath.TransformPoint(_hipsParentInverse, _hipsPos ?? HipsRest);
        }

        public float[][] WorldMatrices()
        {
            int n = Nodes.Length;
            var world = new float[n][];
            foreach (int i in Order)
            {
                var local = GvrmMath.Compose(_localT[i], _localR[i], Nodes[i].Scale);
                world[i] = Nodes[i].Parent < 0 ? local : GvrmMath.Mul(world[Nodes[i].Parent], local);
            }
            return world;
        }
    }
}
