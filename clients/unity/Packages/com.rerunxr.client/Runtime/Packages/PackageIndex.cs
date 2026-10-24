#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;

namespace RerunXR.Client.Packages
{
    public enum PackageIndexKind : ushort { Blobs = 1, Transitions = 2, Checkpoints = 3, Steps = 4, Scalars = 5, ComponentRows = 6 }

    public static class PackageIndex
    {
        public const int HeaderBytes = 32, MaximumPageBytes = 1024 * 1024;
        public static int Stride(PackageIndexKind kind)
        {
            switch (kind)
            {
                case PackageIndexKind.Blobs: return 64;
                case PackageIndexKind.Transitions:
                case PackageIndexKind.Checkpoints: return 32;
                case PackageIndexKind.Steps: return 8;
                case PackageIndexKind.Scalars: return 24;
                case PackageIndexKind.ComponentRows: return 40;
                default: throw new InvalidDataException("Unknown package index kind");
            }
        }

        public static int Validate(byte[] bytes, PackageIndexKind expected)
        {
            if (bytes.Length < HeaderBytes || bytes.Length > HeaderBytes + MaximumPageBytes) throw new InvalidDataException("Invalid package index size");
            var b = bytes.AsSpan();
            if (b[0] != 'R' || b[1] != 'X' || b[2] != 'P' || b[3] != 'K' || BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(4)) != 1 ||
                BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(6)) != (ushort)expected || BinaryPrimitives.ReadUInt32LittleEndian(b.Slice(8)) != HeaderBytes ||
                BinaryPrimitives.ReadUInt32LittleEndian(b.Slice(12)) != Stride(expected) || BinaryPrimitives.ReadUInt64LittleEndian(b.Slice(24)) != 0)
                throw new InvalidDataException("Invalid package index header");
            ulong count = BinaryPrimitives.ReadUInt64LittleEndian(b.Slice(16));
            if (count > (ulong)(MaximumPageBytes / Stride(expected)) || HeaderBytes + count * (ulong)Stride(expected) != (ulong)bytes.Length)
                throw new InvalidDataException("Package index count differs from length");
            return checked((int)count);
        }
    }

    public readonly struct PackageStateRecord
    {
        public long Time { get; }
        public ulong Ordinal { get; }
        public uint FileId { get; }
        public int Length { get; }
        public ulong Offset { get; }
        public PackageStateRecord(ReadOnlySpan<byte> b)
        {
            if (b.Length != 32) throw new InvalidDataException("Invalid state index record");
            Time = BinaryPrimitives.ReadInt64LittleEndian(b);
            Ordinal = BinaryPrimitives.ReadUInt64LittleEndian(b.Slice(8));
            FileId = BinaryPrimitives.ReadUInt32LittleEndian(b.Slice(16));
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(b.Slice(20));
            if (length > PackageManifest.MaximumJsonBytes) throw new InvalidDataException("State record exceeds4MiB");
            Length = (int)length;
            Offset = BinaryPrimitives.ReadUInt64LittleEndian(b.Slice(24));
        }
    }

    public readonly struct PackageBlobRecord
    {
        public ulong Id { get; }
        public uint FileId { get; }
        public int Length { get; }
        public ulong Offset { get; }
        public string FourCC { get; }
        public ushort Minor { get; }
        public byte[] Sha256 { get; }
        public PackageBlobRecord(ReadOnlySpan<byte> b)
        {
            if (b.Length != 64 || BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(30)) != 0) throw new InvalidDataException("Invalid blob index record");
            Id = BinaryPrimitives.ReadUInt64LittleEndian(b);
            FileId = BinaryPrimitives.ReadUInt32LittleEndian(b.Slice(8));
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(b.Slice(12));
            if (length < 24 || length > (b[24]==86&&b[25]==79&&b[26]==76&&b[27]==77&&BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(28))==1?PackageManifest.MaximumLargeVolumeFrameBytes:PackageManifest.MaximumFrameBytes)) throw new InvalidDataException("Invalid framed blob length");
            Length = (int)length;
            Offset = BinaryPrimitives.ReadUInt64LittleEndian(b.Slice(16));
            FourCC = System.Text.Encoding.ASCII.GetString(b.Slice(24, 4).ToArray());
            Minor = BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(28));
            if (Minor > 1) throw new InvalidDataException("Unsupported blob minor");
            Sha256 = b.Slice(32, 32).ToArray();
        }
    }
}
