#nullable enable
using System;
using System.IO;

namespace RerunXR.Client
{
    /// <summary>Top-down sRGB image. Format 4 is straight-alpha RGBA8. Formats 1 and 2 are JPEG and PNG containers.</summary>
    public sealed class ImageTile
    {
        public const int Jpeg = 1, Png = 2, Rgba8 = 4;
        public BinaryHeader Header { get; }
        public byte[] Frame { get; private set; }
        public void ReleaseEncodedInput() { if (Format != Rgba8) Frame = Array.Empty<byte>(); }
        public int Width { get; }
        public int Height { get; }
        public int Format { get; }
        public int Pixels => Width * Height;
        public const int PixelsOffset = BinaryHeader.Size + 8;
        public ImageTile(byte[] frame)
        {
            Header = BinaryHeader.Read(frame); Frame = frame;
            if (Header.FourCC != "IMG " || Header.PayloadLength < 8) throw new InvalidDataException("Expected IMG tile");
            using var reader = new BinaryReader(new MemoryStream(frame, false)); reader.BaseStream.Position = BinaryHeader.Size;
            Width = reader.ReadUInt16(); Height = reader.ReadUInt16(); Format = reader.ReadByte();
            var colorspace = reader.ReadByte(); var reserved = reader.ReadUInt16();
            var body = Header.PayloadLength - 8;
            if (Width == 0 || Height == 0 || Width > 4096 || Height > 4096 || Pixels > (Header.Minor == 1 ? 16777216 : 921600) || colorspace != 1 || reserved != 0)
                throw new InvalidDataException("Invalid IMG dimensions, format, colorspace or layout");
            if (Format == Rgba8)
            {
                if (body != Pixels * 4) throw new InvalidDataException("Invalid IMG dimensions, format, colorspace or layout");
            }
            else if (Format == Jpeg)
            {
                if (body > 4 * 1024 * 1024 || !JpegSize(frame, PixelsOffset, body, out var width, out var height) || width != Width || height != Height)
                    throw new InvalidDataException("Invalid JPEG IMG");
            }
            else if (Format == Png)
            {
                if (body > 4 * 1024 * 1024 || !PngSize(frame, PixelsOffset, body, out var width, out var height) || width != Width || height != Height)
                    throw new InvalidDataException("Invalid PNG IMG");
            }
            else throw new InvalidDataException("Invalid IMG dimensions, format, colorspace or layout");
        }
        static bool JpegSize(byte[] frame, int start, int length, out int width, out int height)
        {
            width = height = 0;
            if (length < 4 || frame[start] != 0xFF || frame[start + 1] != 0xD8) return false;
            var index = start + 2; var end = start + length;
            while (index + 1 < end)
            {
                if (frame[index] != 0xFF) return false;
                while (index < end && frame[index] == 0xFF) index++;
                if (index >= end) return false;
                var marker = frame[index++];
                if (marker == 0xD8 || marker == 0xD9 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) continue;
                if (marker == 0xDA) return false;
                if (index + 1 >= end) return false;
                var segment = (frame[index] << 8) | frame[index + 1];
                if (segment < 2 || index + segment > end) return false;
                if (marker == 0xC0 || marker == 0xC1 || marker == 0xC2 || marker == 0xC3 || marker == 0xC5 || marker == 0xC6 || marker == 0xC7 || marker == 0xC9 || marker == 0xCA || marker == 0xCB || marker == 0xCD || marker == 0xCE || marker == 0xCF)
                {
                    if (segment < 7) return false;
                    height = (frame[index + 3] << 8) | frame[index + 4];
                    width = (frame[index + 5] << 8) | frame[index + 6];
                    return width > 0 && height > 0;
                }
                index += segment;
            }
            return false;
        }
        static bool PngSize(byte[] frame, int start, int length, out int width, out int height)
        {
            width = height = 0;
            if (length < 24 || frame[start] != 0x89 || frame[start + 1] != 0x50 || frame[start + 2] != 0x4E || frame[start + 3] != 0x47 || frame[start + 4] != 0x0D || frame[start + 5] != 0x0A || frame[start + 6] != 0x1A || frame[start + 7] != 0x0A)
                return false;
            if (frame[start + 12] != (byte)'I' || frame[start + 13] != (byte)'H' || frame[start + 14] != (byte)'D' || frame[start + 15] != (byte)'R') return false;
            width = (frame[start + 16] << 24) | (frame[start + 17] << 16) | (frame[start + 18] << 8) | frame[start + 19];
            height = (frame[start + 20] << 24) | (frame[start + 21] << 16) | (frame[start + 22] << 8) | frame[start + 23];
            return width > 0 && height <= 65535 && height > 0 && width <= 65535;
        }
    }
}
