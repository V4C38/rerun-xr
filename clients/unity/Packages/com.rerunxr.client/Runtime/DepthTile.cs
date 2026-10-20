#nullable enable
using System;
using System.IO;

namespace RerunXR.Client
{
    public sealed class DepthTile
    {
        public BinaryHeader Header { get; }
        public byte[] Frame { get; }
        public int Width { get; }
        public int Height { get; }
        public int Pixels => Width * Height;
        public float Meter { get; }
        public DepthTile(byte[] frame)
        {
            Header = BinaryHeader.Read(frame); Frame = frame;
            if (Header.FourCC != "DPTH" || Header.PayloadLength < 12) throw new InvalidDataException("Expected DPTH tile");
            using var reader = new BinaryReader(new MemoryStream(frame, false)); reader.BaseStream.Position = BinaryHeader.Size;
            Width = reader.ReadUInt16(); Height = reader.ReadUInt16(); var format = reader.ReadUInt32(); Meter = reader.ReadSingle();
            if (Width == 0 || Height == 0 || Width > 4096 || Height > 4096 || Pixels > 76800 || format != 1 || Header.PayloadLength != ((12 + Pixels * 2 + 3) / 4 * 4))
                throw new InvalidDataException("Invalid DPTH dimensions or layout");
            if (float.IsNaN(Meter) || float.IsInfinity(Meter) || Meter <= 0 || float.IsInfinity(65535f / Meter)) throw new InvalidDataException("Invalid DPTH meter");
            for (var i = BinaryHeader.Size + 12 + Pixels * 2; i < frame.Length; i++) if (frame[i] != 0) throw new InvalidDataException("Nonzero DPTH padding");
        }
        public ushort Value(int pixel)
        {
            if (pixel < 0 || pixel >= Pixels) throw new ArgumentOutOfRangeException(nameof(pixel));
            var at = BinaryHeader.Size + 12 + pixel * 2; return (ushort)(Frame[at] | Frame[at+1] << 8);
        }
    }
}
