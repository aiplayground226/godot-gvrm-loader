using Godot;

namespace GodotGvrm;

public static class GvrmSplatMesh
{
    public const int SplatsPerInstance = 128;

    public static ArrayMesh BuildBaseMesh()
    {
        int vertCount = SplatsPerInstance * 4;
        var verts = new Vector3[vertCount];
        var uvs = new Vector2[vertCount];
        var indices = new int[SplatsPerInstance * 6];

        for (int s = 0; s < SplatsPerInstance; s++)
        {
            int vb = s * 4;
            for (int c = 0; c < 4; c++)
            {
                verts[vb + c] = Vector3.Zero;
                uvs[vb + c] = new Vector2(s, c);
            }
            int ib = s * 6;
            indices[ib + 0] = vb + 0;
            indices[ib + 1] = vb + 1;
            indices[ib + 2] = vb + 2;
            indices[ib + 3] = vb + 0;
            indices[ib + 4] = vb + 2;
            indices[ib + 5] = vb + 3;
        }

        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts;
        arrays[(int)Mesh.ArrayType.TexUV] = uvs;
        arrays[(int)Mesh.ArrayType.Index] = indices;

        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        mesh.CustomAabb = new Aabb(new Vector3(-1e6f, -1e6f, -1e6f), new Vector3(2e6f, 2e6f, 2e6f));
        return mesh;
    }
}
