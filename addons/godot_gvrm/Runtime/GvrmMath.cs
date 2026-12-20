using System;
using System.Numerics;

namespace GodotGvrm;

public static class GvrmMath
{
    public static float[] Identity() => new float[]
    {
        1, 0, 0, 0,
        0, 1, 0, 0,
        0, 0, 1, 0,
        0, 0, 0, 1
    };

    public static float[] Mul(float[] a, float[] b)
    {
        var r = new float[16];
        for (int c = 0; c < 4; c++)
            for (int row = 0; row < 4; row++)
            {
                float sum = 0;
                for (int k = 0; k < 4; k++)
                    sum += a[k * 4 + row] * b[c * 4 + k];
                r[c * 4 + row] = sum;
            }
        return r;
    }

    public static float[] Compose(Vector3 t, Quaternion r, Vector3 s)
    {
        var m = new float[16];
        r.ToRotationMatrix().CopyMemoryTo(m);
        m[0] *= s.X; m[1] *= s.X; m[2] *= s.X;
        m[4] *= s.Y; m[5] *= s.Y; m[6] *= s.Y;
        m[8] *= s.Z; m[9] *= s.Z; m[10] *= s.Z;
        m[12] = t.X; m[13] = t.Y; m[14] = t.Z;
        m[15] = 1f;
        return m;
    }

    public static float[] ComposeRigid(Vector3 t, Quaternion r)
    {
        var m = new float[16];
        r.ToRotationMatrix().CopyMemoryTo(m);
        m[12] = t.X; m[13] = t.Y; m[14] = t.Z;
        m[15] = 1f;
        return m;
    }

    public static float[] Invert(float[] m)
    {
        var inv = new float[4, 8];
        for (int r = 0; r < 4; r++)
        {
            for (int c = 0; c < 4; c++)
                inv[r, c] = m[c * 4 + r];
            inv[r, r + 4] = 1f;
        }

        for (int c = 0; c < 4; c++)
        {
            int maxRow = c;
            for (int r = c + 1; r < 4; r++)
                if (MathF.Abs(inv[r, c]) > MathF.Abs(inv[maxRow, c]))
                    maxRow = r;

            if (maxRow != c)
                for (int j = 0; j < 8; j++)
                    (inv[c, j], inv[maxRow, j]) = (inv[maxRow, j], inv[c, j]);

            float pivot = inv[c, c];
            if (MathF.Abs(pivot) < 1e-20f) pivot = 1e-20f;
            for (int j = 0; j < 8; j++)
                inv[c, j] /= pivot;

            for (int r = 0; r < 4; r++)
            {
                if (r == c) continue;
                float factor = inv[r, c];
                for (int j = 0; j < 8; j++)
                    inv[r, j] -= factor * inv[c, j];
            }
        }

        var result = new float[16];
        for (int c = 0; c < 4; c++)
            for (int r = 0; r < 4; r++)
                result[c * 4 + r] = inv[r, c + 4];
        return result;
    }

    public static Vector3 TranslationOf(float[] m) => new(m[12], m[13], m[14]);

    public static Quaternion RotationOf(float[] m)
    {
        float sx = MathF.Sqrt(m[0] * m[0] + m[1] * m[1] + m[2] * m[2]);
        float sy = MathF.Sqrt(m[4] * m[4] + m[5] * m[5] + m[6] * m[6]);
        float sz = MathF.Sqrt(m[8] * m[8] + m[9] * m[9] + m[10] * m[10]);
        if (sx < 1e-12f) sx = 1f;
        if (sy < 1e-12f) sy = 1f;
        if (sz < 1e-12f) sz = 1f;

        // System.Numerics Matrix4x4 is row-vector (transpose of column-vector glTF matrix),
        // so placing glTF columns into Matrix4x4 rows gives the exact right-handed quaternion.
        var rot = Matrix4x4.Identity;
        rot.M11 = m[0] / sx; rot.M12 = m[1] / sx; rot.M13 = m[2] / sx;
        rot.M21 = m[4] / sy; rot.M22 = m[5] / sy; rot.M23 = m[6] / sy;
        rot.M31 = m[8] / sz; rot.M32 = m[9] / sz; rot.M33 = m[10] / sz;
        return QNorm(Quaternion.CreateFromRotationMatrix(rot));
    }

    public static Vector3 ScaleOf(float[] m) =>
        new(MathF.Sqrt(m[0] * m[0] + m[1] * m[1] + m[2] * m[2]),
            MathF.Sqrt(m[4] * m[4] + m[5] * m[5] + m[6] * m[6]),
            MathF.Sqrt(m[8] * m[8] + m[9] * m[9] + m[10] * m[10]));

    public static Vector3 TransformPoint(float[] m, Vector3 p) =>
        new(m[0] * p.X + m[4] * p.Y + m[8] * p.Z + m[12],
            m[1] * p.X + m[5] * p.Y + m[9] * p.Z + m[13],
            m[2] * p.X + m[6] * p.Y + m[10] * p.Z + m[14]);

    public static Vector3 QRot(Quaternion q, Vector3 v)
    {
        var qv = new Vector3(q.X, q.Y, q.Z);
        var t = Vector3.Cross(qv, Vector3.Cross(qv, v) + q.W * v);
        return v + 2f * t;
    }

    public static Quaternion QInv(Quaternion q) => new(-q.X, -q.Y, -q.Z, q.W);

    public static Quaternion QMul(Quaternion a, Quaternion b) =>
        new(
            a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y,
            a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X,
            a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W,
            a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z);

    public static Quaternion QNorm(Quaternion q)
    {
        float len = MathF.Sqrt(q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W);
        if (len < 1e-12f) return Quaternion.Identity;
        return new Quaternion(q.X / len, q.Y / len, q.Z / len, q.W / len);
    }

    public static Vector3 ToRotationVector(Quaternion q)
    {
        if (q.W < 0f) q = new Quaternion(-q.X, -q.Y, -q.Z, -q.W);
        float sinHalf = MathF.Sqrt(q.X * q.X + q.Y * q.Y + q.Z * q.Z);
        if (sinHalf < 1e-7f) return Vector3.Zero;
        float angle = 2f * MathF.Atan2(sinHalf, q.W);
        return new Vector3(q.X / sinHalf, q.Y / sinHalf, q.Z / sinHalf) * angle;
    }

    public static Quaternion FromRotationVector(Vector3 v)
    {
        float angle = v.Length();
        if (angle < 1e-7f) return Quaternion.Identity;
        var axis = v / angle;
        float half = angle * 0.5f;
        float s = MathF.Sin(half);
        return new Quaternion(axis.X * s, axis.Y * s, axis.Z * s, MathF.Cos(half));
    }

    public static float[] BuildCovariance3D(Vector3 scale, Quaternion rot)
    {
        var r = rot.ToRotationMatrix();
        // M column i = R_col_i * scale_i
        // Cov = M * M^T, upper triangle: xx, xy, xz, yy, yz, zz
        float m00 = r.M11 * scale.X, m01 = r.M12 * scale.Y, m02 = r.M13 * scale.Z;
        float m10 = r.M21 * scale.X, m11 = r.M22 * scale.Y, m12 = r.M23 * scale.Z;
        float m20 = r.M31 * scale.X, m21 = r.M32 * scale.Y, m22 = r.M33 * scale.Z;

        return
        [
            m00 * m00 + m01 * m01 + m02 * m02, // xx
            m00 * m10 + m01 * m11 + m02 * m12, // xy
            m00 * m20 + m01 * m21 + m02 * m22, // xz
            m10 * m10 + m11 * m11 + m12 * m12, // yy
            m10 * m20 + m11 * m21 + m12 * m22, // yz
            m20 * m20 + m21 * m21 + m22 * m22  // zz
        ];
    }
}

internal struct Matrix3x3
{
    public float M11, M12, M13, M21, M22, M23, M31, M32, M33;
}

internal static class MatrixExtensions
{
    public static Matrix3x3 ToRotationMatrix(this Quaternion q)
    {
        float x = q.X, y = q.Y, z = q.Z, w = q.W;
        float xx = x * x, yy = y * y, zz = z * z;
        float xy = x * y, xz = x * z, yz = y * z;
        float wx = w * x, wy = w * y, wz = w * z;
        return new Matrix3x3
        {
            M11 = 1f - 2f * (yy + zz), M12 = 2f * (xy - wz),      M13 = 2f * (xz + wy),
            M21 = 2f * (xy + wz),      M22 = 1f - 2f * (xx + zz), M23 = 2f * (yz - wx),
            M31 = 2f * (xz - wy),      M32 = 2f * (yz + wx),      M33 = 1f - 2f * (xx + yy),
        };
    }

    public static void CopyMemoryTo(this Matrix3x3 m, float[] dest)
    {
        dest[0] = m.M11; dest[1] = m.M21; dest[2] = m.M31; dest[3] = 0;
        dest[4] = m.M12; dest[5] = m.M22; dest[6] = m.M32; dest[7] = 0;
        dest[8] = m.M13; dest[9] = m.M23; dest[10] = m.M33; dest[11] = 0;
        dest[12] = 0; dest[13] = 0; dest[14] = 0; dest[15] = 1;
    }
}
