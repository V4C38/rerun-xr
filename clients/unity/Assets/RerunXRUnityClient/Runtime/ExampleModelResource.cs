using System;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Presentation
{
    public static class ExampleModelResource
    {
        public static Mesh LoadMesh(string resource)
        {
            var asset = Resources.Load<TextAsset>("RerunXR/Brand/" + resource);
            if (asset == null) throw new InvalidDataException("Missing example model: " + resource);
            return Decode(asset.bytes);
        }

        public static Mesh Decode(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 16) throw new InvalidDataException("Truncated example model");
            using (var reader = new BinaryReader(new MemoryStream(bytes, false)))
            {
                uint magic = reader.ReadUInt32(), version = reader.ReadUInt32();
                bool legacy = magic == 0x31525854 && version == 1;
                if (!legacy && !(magic == 0x32525854 && version == 2)) throw new InvalidDataException("Invalid example model version");
                int n = reader.ReadInt32(), count = reader.ReadInt32();
                if (n < 1 || n > 600000 || count < 3 || count > 1800000 || count % 3 != 0 || (legacy && count != n))
                    throw new InvalidDataException("Unbounded example model");
                long expected = 16L + n * (legacy ? 16L : 28L) + count * 4L;
                if (bytes.LongLength != expected) throw new InvalidDataException("Invalid example model length");
                var vertices = new Vector3[n]; var normals = legacy ? null : new Vector3[n];
                var colors = new Color32[n]; var indices = new int[count];
                for (int i = 0; i < n; i++) vertices[i] = ReadVector(reader);
                if (!legacy)
                    for (int i = 0; i < n; i++)
                    {
                        var normal = ReadVector(reader);
                        if (Mathf.Abs(normal.sqrMagnitude - 1) > .001f) throw new InvalidDataException("Invalid example model normal");
                        normals[i] = normal;
                    }
                for (int i = 0; i < n; i++) colors[i] = new Color32(reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), reader.ReadByte());
                for (int i = 0; i < count; i++)
                {
                    indices[i] = reader.ReadInt32();
                    if (indices[i] < 0 || indices[i] >= n) throw new InvalidDataException("Invalid example model index");
                }
                var mesh = new Mesh { indexFormat = IndexFormat.UInt32, vertices = vertices, colors32 = colors, triangles = indices };
                if (legacy) mesh.RecalculateNormals(); else mesh.normals = normals;
                mesh.RecalculateBounds(); return mesh;
            }
        }

        static Vector3 ReadVector(BinaryReader reader)
        {
            float x = reader.ReadSingle(), y = reader.ReadSingle(), z = reader.ReadSingle();
            if (float.IsNaN(x) || float.IsInfinity(x) || float.IsNaN(y) || float.IsInfinity(y) || float.IsNaN(z) || float.IsInfinity(z))
                throw new InvalidDataException("Non-finite example model vertex");
            return new Vector3(x, y, z);
        }
    }
}
