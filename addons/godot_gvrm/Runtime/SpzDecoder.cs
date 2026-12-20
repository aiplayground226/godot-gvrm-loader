using System;
using System.IO;
using System.IO.Compression;

namespace GodotGvrm;

public sealed class SplatData
{
    public int Count;
    public int ShDegree;
    public bool Antialiased;
    public float[] Positions = [];
    public float[] Scales = [];
    public float[] Rotations = [];
    public float[] Colors = [];
    public byte[] ShBytes = [];
}

public static class SpzDecoder
{
    public static SplatData Decode(byte[] spzGzip)
    {
        byte[] d;
        using (var gz = new GZipStream(new MemoryStream(spzGzip), CompressionMode.Decompress))
        using (var ms = new MemoryStream())
        {
            gz.CopyTo(ms);
            d = ms.ToArray();
        }

        uint magic = BitConverter.ToUInt32(d, 0);
        if (magic != 0x5053474E)
            throw new InvalidDataException($"Invalid SPZ magic: 0x{magic:X8}");

        uint version = BitConverter.ToUInt32(d, 4);
        uint n = BitConverter.ToUInt32(d, 8);
        byte shDegree = d[12];
        byte fractionalBits = d[13];
        byte flags = d[14];
        float step = 1f / (1 << fractionalBits);
        int count = (int)n;

        var result = new SplatData
        {
            Count = count,
            ShDegree = shDegree,
            Antialiased = (flags & 1) != 0,
            Positions = new float[count * 3],
            Scales = new float[count * 3],
            Rotations = new float[count * 4],
            Colors = new float[count * 4],
        };

        // Positions: signed 24-bit LE fixed-point at offset 16
        int posAt = 16;
        for (int i = 0; i < count * 3; i++)
        {
            int o = posAt + i * 3;
            int raw = (d[o] << 8) | (d[o + 1] << 16) | (d[o + 2] << 24);
            result.Positions[i] = (raw >> 8) * step;
        }

        // Alpha at 16 + n*9
        int alphaAt = 16 + count * 9;
        for (int i = 0; i < count; i++)
            result.Colors[i * 4 + 3] = d[alphaAt + i] / 255f;

        // Color (SH0 DC) at alphaAt + n
        const float SH0 = 0.28209479177387814f;
        int colorAt = alphaAt + count;
        for (int i = 0; i < count; i++)
        {
            for (int k = 0; k < 3; k++)
                result.Colors[i * 4 + k] = 0.5f + SH0 * (d[colorAt + i * 3 + k] / 255f - 0.5f) / 0.15f;
        }

        // Scales at colorAt + n*3
        int scaleAt = colorAt + count * 3;
        for (int i = 0; i < count; i++)
        {
            for (int k = 0; k < 3; k++)
                result.Scales[i * 3 + k] = MathF.Exp(d[scaleAt + i * 3 + k] / 16f - 10f);
        }

        // Rotations at scaleAt + n*3
        int rotAt = scaleAt + count * 3;
        int rotBytes = version == 3 ? 4 : 3;
        for (int i = 0; i < count; i++)
        {
            float[] q = new float[4];
            float sum = 0f;
            if (version == 3)
            {
                uint bits = BitConverter.ToUInt32(d, rotAt + i * 4);
                int left = (int)(bits >> 30);
                for (int k = 3; k >= 0; k--)
                {
                    if (k != left)
                    {
                        q[k] = ((bits & 512) != 0 ? -1f : 1f) * 0.7071067811865476f * (float)(bits & 511) / 511f;
                        bits >>= 10;
                        sum += q[k] * q[k];
                    }
                }
                q[left] = MathF.Sqrt(MathF.Max(0f, 1f - sum));
            }
            else
            {
                for (int k = 0; k < 3; k++)
                {
                    q[k] = d[rotAt + i * 3 + k] / 127.5f - 1f;
                    sum += q[k] * q[k];
                }
                q[3] = MathF.Sqrt(MathF.Max(0f, 1f - sum));
            }
            result.Rotations[i * 4 + 0] = q[0];
            result.Rotations[i * 4 + 1] = q[1];
            result.Rotations[i * 4 + 2] = q[2];
            result.Rotations[i * 4 + 3] = q[3];
        }

        // SH coefficients at rotAt + n*rotBytes
        int shAt = rotAt + count * rotBytes;
        int shCoeffs = (shDegree + 1) * (shDegree + 1) - 1;
        int shLen = count * shCoeffs * 3;
        result.ShBytes = new byte[shLen];
        Array.Copy(d, shAt, result.ShBytes, 0, shLen);

        return result;
    }
}
