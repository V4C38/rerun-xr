#nullable enable
using System;
using System.IO;

namespace RerunXR.Client
{
    /// <summary>Unlit MESH subset: float3 positions, RGBA8 vertices, uint32 triangle indices.</summary>
    public sealed class MeshTile
    {
        public BinaryHeader Header { get; }
        public byte[] Frame { get; }
        public int Vertices { get; }
        public int Indices { get; }
        public int ColoursOffset => 8 + Vertices * 12;
        public int IndicesOffset => 8 + Vertices * 16;
        public float[] Min { get; } = new[] { float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity };
        public float[] Max { get; } = new[] { float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity };
        public MeshTile(byte[] frame)
        {
            Header = BinaryHeader.Read(frame); Frame = frame;
            if (Header.FourCC != "MESH" || Header.PayloadLength < 8) throw new InvalidDataException("Expected MESH tile");
            using var reader = new BinaryReader(new MemoryStream(frame, false)); reader.BaseStream.Position = BinaryHeader.Size;
            var vertices = reader.ReadUInt32(); var indices = reader.ReadUInt32();
            if (vertices == 0 || indices == 0 || indices % 3 != 0 || 8L + vertices * 16L + indices * 4L != Header.PayloadLength)
                throw new InvalidDataException("Invalid MESH counts or length");
            Vertices = checked((int)vertices); Indices = checked((int)indices);
            for (var i = 0; i < Vertices; i++) for (var axis = 0; axis < 3; axis++)
            {
                var value = reader.ReadSingle();
                if (float.IsNaN(value) || float.IsInfinity(value)) throw new InvalidDataException("Non-finite MESH position");
                Min[axis] = Math.Min(Min[axis], value); Max[axis] = Math.Max(Max[axis], value);
            }
            reader.BaseStream.Position = BinaryHeader.Size + IndicesOffset;
            for (var i = 0; i < Indices; i++) if (reader.ReadUInt32() >= vertices) throw new InvalidDataException("MESH index outside vertex array");
        }
    }
}
