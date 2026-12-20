using System;
using System.Numerics;

namespace GodotGvrm
{
    public struct RigidTransform
    {
        public Quaternion Q;
        public Vector3 T;
    }

    public sealed class GvrmRig
    {
        public GvrmFileData File { get; }
        public GvrmSkeleton Skeleton { get; }
        public RigidTransform[] Motions { get; }
        public float[] DualQuaternions { get; }
        public int JointCount => File.Joints.Length;

        private readonly float[][] _splatMatrices;

        public GvrmRig(GvrmFileData file)
        {
            File = file;
            Skeleton = new GvrmSkeleton(file.Nodes, file.NodeOrder, file.Humanoid);
            Motions = new RigidTransform[JointCount];
            DualQuaternions = new float[JointCount * 8];
            _splatMatrices = new float[JointCount][];
            Update();
        }

        public void Update()
        {
            Skeleton.Apply();
            var world = Skeleton.WorldMatrices();

            for (int j = 0; j < JointCount; j++)
            {
                int node = File.Joints[j].Node;
                if (node < 0) continue;
                var m = GvrmMath.Mul(GvrmMath.Mul(File.RootMatrix, world[node]), File.Joints[j].InverseBind);
                Motions[j] = new RigidTransform
                {
                    Q = GvrmMath.RotationOf(m),
                    T = GvrmMath.TranslationOf(m)
                };
            }

            foreach (var helper in File.Helpers)
            {
                RigidTransform p = Motions[helper.Parent];
                Vector3 turn = Vector3.Zero;

                foreach (var term in helper.Terms)
                {
                    if (term.Source < 0) continue;
                    Quaternion q = GvrmMath.QMul(GvrmMath.QInv(p.Q), Motions[term.Source].Q);
                    Vector3 d = Vector3.Normalize(term.TwistAxis);
                    float along = Vector3.Dot(new Vector3(q.X, q.Y, q.Z), d);
                    Quaternion twist = GvrmMath.QNorm(new Quaternion(d.X * along, d.Y * along, d.Z * along, q.W));
                    Vector3 v = GvrmMath.ToRotationVector(GvrmMath.QMul(q, GvrmMath.QInv(twist)));

                    if (term.SwingAxis.HasValue)
                    {
                        Vector3 a = Vector3.Normalize(term.SwingAxis.Value);
                        turn += a * (Vector3.Dot(v, a) * term.Weight);
                    }
                    else
                    {
                        turn += v * term.Weight;
                    }
                }

                Quaternion qh = GvrmMath.QNorm(GvrmMath.QMul(p.Q, GvrmMath.FromRotationVector(turn)));
                Vector3 held = GvrmMath.QRot(p.Q, helper.Pivot);
                Vector3 moved = GvrmMath.QRot(qh, helper.Pivot);
                Motions[helper.Joint] = new RigidTransform { Q = qh, T = held + p.T - moved };
            }

            Quaternion placeQ = File.PlaceRotation;
            Vector3 placeT = File.PlaceTranslation;
            Quaternion back = GvrmMath.QInv(placeQ);

            for (int j = 0; j < JointCount; j++)
            {
                Quaternion q = Motions[j].Q;
                Vector3 t = Motions[j].T;

                Quaternion r = GvrmMath.QNorm(GvrmMath.QMul(GvrmMath.QMul(back, q), placeQ));
                Vector3 tv = GvrmMath.QRot(back, GvrmMath.QRot(q, placeT) + t - placeT);
                Quaternion d = GvrmMath.QMul(new Quaternion(tv.X * 0.5f, tv.Y * 0.5f, tv.Z * 0.5f, 0f), r);

                int o = j * 8;
                DualQuaternions[o    ] = r.X;
                DualQuaternions[o + 1] = r.Y;
                DualQuaternions[o + 2] = r.Z;
                DualQuaternions[o + 3] = r.W;
                DualQuaternions[o + 4] = d.X;
                DualQuaternions[o + 5] = d.Y;
                DualQuaternions[o + 6] = d.Z;
                DualQuaternions[o + 7] = d.W;

                _splatMatrices[j] = GvrmMath.ComposeRigid(tv, r);
            }
        }

        public Vector3 BonePosition(string bone)
        {
            var world = Skeleton.WorldMatrices();
            return GvrmMath.TransformPoint(GvrmMath.Mul(File.RootMatrix, world[File.Humanoid[bone]]), Vector3.Zero);
        }

        public void BlendCentres(float[] outXyz)
        {
            int n = File.Splats.Count;
            var pos = File.Splats.Positions;
            var sj = File.SkinJoints;
            var sw = File.SkinWeights;
            for (int i = 0; i < n; i++)
            {
                float x = pos[i * 3], y = pos[i * 3 + 1], z = pos[i * 3 + 2];
                float a = 0f, b = 0f, c = 0f;
                int baseK = i * 4;
                for (int k = 0; k < 4; k++)
                {
                    byte wb = sw[baseK + k];
                    if (wb == 0) continue;
                    float w = wb * (1f / 255f);
                    var m = _splatMatrices[sj[baseK + k]];
                    a += w * (m[0] * x + m[4] * y + m[8] * z + m[12]);
                    b += w * (m[1] * x + m[5] * y + m[9] * z + m[13]);
                    c += w * (m[2] * x + m[6] * y + m[10] * z + m[14]);
                }
                outXyz[i * 3] = a;
                outXyz[i * 3 + 1] = b;
                outXyz[i * 3 + 2] = c;
            }
        }
    }
}
