#nullable enable
using System;
using System.Runtime.CompilerServices;
using System.IO;

namespace RerunXR.Client
{
    /// <summary>Unlit MESH subset: float3 positions, RGBA8 vertices, uint32 triangle indices.</summary>
    public sealed class MeshTile
    {
        static readonly ConditionalWeakTable<byte[], MeshTile> validated = new ConditionalWeakTable<byte[], MeshTile>();
        /// <summary>Reuse parsed metadata for an owned immutable frame; the weak cache adds no byte-array lease.</summary>
        public static MeshTile ReadImmutable(byte[] frame) => validated.GetValue(frame, bytes => new MeshTile(bytes));
        public BinaryHeader Header { get; }
        public byte[] Frame { get; }
        public int Vertices { get; }
        public int Indices { get; }
        public int ColoursOffset => 8 + Vertices * 12;
        public int IndicesOffset => 8 + Vertices * 16;
        public uint OptionalFlags { get; }
        public ulong TextureBlobId { get; }
        public byte[] AlbedoFactor { get; } = new byte[] {255,255,255,255};
        public int FaceMode { get; } = 1;
        public int TexcoordsOffset => 8 + Vertices * 16 + Indices * 4 + 20;
        public int NormalsOffset => TexcoordsOffset + ((OptionalFlags & 1) != 0 ? Vertices * 8 : 0);
        public float[] Min { get; } = new[] { float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity };
        public float[] Max { get; } = new[] { float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity };
        public MeshTile(byte[] frame)
        {
            Header = BinaryHeader.Read(frame); Frame = frame;
            if (Header.FourCC != "MESH" || Header.PayloadLength < 8) throw new InvalidDataException("Expected MESH tile");
            using var reader = new BinaryReader(new MemoryStream(frame, false)); reader.BaseStream.Position = BinaryHeader.Size;
            var vertices = reader.ReadUInt32(); var indices = reader.ReadUInt32();
            if (vertices == 0 || indices == 0 || indices % 3 != 0 || 8L + vertices * 16L + indices * 4L + (Header.Minor == 1 ? 20 : 0) > Header.PayloadLength)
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
            var baseLength = 8L + vertices * 16L + indices * 4L;
            if (Header.Minor == 0 && Header.PayloadLength != baseLength) throw new InvalidDataException("Invalid legacy MESH length");
            if (Header.Minor == 1)
            {
                OptionalFlags = reader.ReadUInt32(); TextureBlobId = reader.ReadUInt64();
                AlbedoFactor = reader.ReadBytes(4); FaceMode = reader.ReadByte();
                var reserved = reader.ReadBytes(3);
                if ((OptionalFlags & ~7u) != 0 || FaceMode < 1 || FaceMode > 3 || reserved[0] != 0 || reserved[1] != 0 || reserved[2] != 0 ||
                    ((OptionalFlags & 4) != 0) != (TextureBlobId != 0) || (TextureBlobId != 0 && (OptionalFlags & 1) == 0))
                    throw new InvalidDataException("Invalid MESH material flags");
                var scalars = vertices * (((OptionalFlags & 1) != 0 ? 2L : 0) + ((OptionalFlags & 2) != 0 ? 3L : 0));
                if (baseLength + 20 + scalars * 4 != Header.PayloadLength) throw new InvalidDataException("Invalid MESH attributes length");
                for (long i = 0; i < scalars; i++)
                {
                    var value = reader.ReadSingle();
                    if (float.IsNaN(value) || float.IsInfinity(value)) throw new InvalidDataException("Non-finite MESH attributes");
                }
            }
        }
    }
}
