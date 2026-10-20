#nullable enable
using System;
using System.IO;

namespace RerunXR.Client
{
    /// <summary>Top-down, straight-alpha sRGB RGBA8. Encoded image formats are reserved.</summary>
    public sealed class ImageTile
    {
        public BinaryHeader Header { get; }
        public byte[] Frame { get; }
        public int Width { get; }
        public int Height { get; }
        public int Pixels => Width * Height;
        public const int PixelsOffset = BinaryHeader.Size + 8;
        public ImageTile(byte[] frame)
        {
            Header = BinaryHeader.Read(frame); Frame = frame;
            if (Header.FourCC != "IMG " || Header.PayloadLength < 8) throw new InvalidDataException("Expected IMG tile");
            using var reader = new BinaryReader(new MemoryStream(frame, false)); reader.BaseStream.Position = BinaryHeader.Size;
            Width = reader.ReadUInt16(); Height = reader.ReadUInt16();
            if (Width == 0 || Height == 0 || Width > 4096 || Height > 4096 || Pixels > 921600 || reader.ReadUInt32() != 260 || Header.PayloadLength != 8 + Pixels * 4)
                throw new InvalidDataException("Invalid IMG dimensions, format, colorspace or layout");
        }
    }
}
