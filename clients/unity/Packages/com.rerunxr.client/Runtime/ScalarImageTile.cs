#nullable enable
using System;
using System.IO;
namespace RerunXR.Client
{
    /// <summary>Negotiated linear f32 scalar IMG. Sampling precedes colormapping.</summary>
    public sealed class ScalarImageTile
    {
        public const int Format = 5, ValuesOffset = BinaryHeader.Size + 8;
        public BinaryHeader Header {get;}
        public byte[] Frame {get;private set;}
        public int Width {get;}
        public int Height {get;}
        public int Pixels=>Width*Height;
        public ScalarImageTile(byte[] frame)
        {
            Header=BinaryHeader.Read(frame);Frame=frame;
            if(Header.FourCC!="IMG "||Header.Minor!=1||Header.PayloadLength<8)
                throw new InvalidDataException("Scalar IMG requires minor 1");
            using var reader=new BinaryReader(new MemoryStream(frame,false));reader.BaseStream.Position=BinaryHeader.Size;
            Width=reader.ReadUInt16();Height=reader.ReadUInt16();
            if(reader.ReadByte()!=Format||reader.ReadByte()!=0||reader.ReadUInt16()!=0||Width==0||Height==0||Width>4096||Height>4096||Pixels>921600||Header.PayloadLength!=8+4*Pixels)
                throw new InvalidDataException("Invalid scalar IMG dimensions or layout");
        }
        public float Scalar(int pixel)
        {
            if(pixel<0||pixel>=Pixels||Frame.Length==0)throw new ArgumentOutOfRangeException(nameof(pixel));
            return BitConverter.ToSingle(Frame,ValuesOffset+pixel*4);
        }
        public void ReleaseEncodedInput()=>Frame=Array.Empty<byte>();
    }
}
