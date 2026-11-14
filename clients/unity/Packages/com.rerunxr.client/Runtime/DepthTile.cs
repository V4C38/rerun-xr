#nullable enable
using System;
using System.IO;

namespace RerunXR.Client
{
    /// <summary>Immutable DPTH bytes: legacy U16 or negotiated minor-1 original scalar samples.</summary>
    public sealed class DepthTile
    {
        public const int MaximumLegacyPixels = 76_800;
        // Larger original rasters are admitted only by the negotiated minor-1
        // scalar layout. Live/default budgets and legacy wire bounds stay small.
        public const int MaximumTypedPixels = 230_400;
        public BinaryHeader Header { get; }
        public byte[] Frame { get; }
        public int Width { get; }
        public int Height { get; }
        public int Pixels => Width * Height;
        public double Meter { get; }
        public int Format { get; }
        public int DataType { get; }
        public int ValuesOffset { get; }
        public int IndicesOffset { get; } = -1;
        public bool HasSourceIndices => IndicesOffset >= 0;
        public int BytesPerSample { get; }
        public DepthTile(byte[] frame)
        {
            Header = BinaryHeader.Read(frame); Frame = frame;
            if (Header.FourCC != "DPTH" || Header.PayloadLength < 12) throw new InvalidDataException("Expected DPTH tile");
            using var reader = new BinaryReader(new MemoryStream(frame, false)); reader.BaseStream.Position = BinaryHeader.Size;
            Width = reader.ReadUInt16(); Height = reader.ReadUInt16(); Format = reader.ReadByte();
            var maximumPixels = Format == 2 && Header.Minor == 1 ? MaximumTypedPixels : MaximumLegacyPixels;
            if (Width == 0 || Height == 0 || Width > 4096 || Height > 4096 || Pixels > maximumPixels) throw new InvalidDataException("Invalid DPTH dimensions");
            if (Format == 1)
            {
                if (reader.ReadByte()!=0 || reader.ReadUInt16()!=0) throw new InvalidDataException("Invalid legacy DPTH reserved bytes");
                Meter = reader.ReadSingle(); DataType=8; BytesPerSample=2; ValuesOffset=12;
                if (double.IsNaN(Meter) || double.IsInfinity(Meter) || Meter<=0 || float.IsInfinity(65535f/(float)Meter)) throw new InvalidDataException("Invalid legacy DPTH meter");
            }
            else if (Format == 2)
            {
                if (Header.Minor!=1 || Header.PayloadLength<16) throw new InvalidDataException("Typed DPTH requires minor 1");
                DataType=reader.ReadByte(); BytesPerSample=ByteWidth(DataType);var flags=reader.ReadUInt16();
                if ((flags&~1)!=0)throw new InvalidDataException("Unknown typed DPTH flags");
                Meter=reader.ReadDouble();ValuesOffset=16;
                if(double.IsNaN(Meter)||double.IsInfinity(Meter)||Meter<=0)throw new InvalidDataException("Invalid typed DPTH meter");
                if((flags&1)!=0)IndicesOffset=Align4(ValuesOffset+Pixels*BytesPerSample);
            }
            else throw new InvalidDataException("Unsupported DPTH format");
            var sampleEnd=ValuesOffset+Pixels*BytesPerSample;var padded=Align4(sampleEnd);
            if(Header.PayloadLength!=padded+(HasSourceIndices?Pixels*4:0))throw new InvalidDataException("Invalid DPTH length");
            for(var at=sampleEnd;at<padded;at++)if(frame[BinaryHeader.Size+at]!=0)throw new InvalidDataException("Nonzero DPTH padding");
        }
        static int Align4(int count)=>(count+3)/4*4;
        static int ByteWidth(int type) => type==6||type==7?1:type==8||type==9||type==33?2:type==10||type==11||type==34?4:type==12||type==13||type==35?8:throw new InvalidDataException("Unknown scalar depth datatype");
        int At(int pixel) {if(pixel<0||pixel>=Pixels)throw new ArgumentOutOfRangeException(nameof(pixel));return BinaryHeader.Size+ValuesOffset+pixel*BytesPerSample;}
        ulong Bits(int pixel) {var at=At(pixel);ulong value=0;for(var b=0;b<BytesPerSample;b++)value|=(ulong)Frame[at+b]<<(8*b);return value;}
        public ulong UnsignedValue(int pixel) {if(DataType!=6&&DataType!=8&&DataType!=10&&DataType!=12)throw new InvalidOperationException("Depth sample is not unsigned integer");return Bits(pixel);}
        public long SignedValue(int pixel)
        {
            var value=Bits(pixel);return DataType==7?unchecked((sbyte)value):DataType==9?unchecked((short)value):DataType==11?unchecked((int)value):DataType==13?unchecked((long)value):throw new InvalidOperationException("Depth sample is not signed integer");
        }
        public double Scalar(int pixel)
        {
            if(DataType==6||DataType==8||DataType==10||DataType==12)return UnsignedValue(pixel);
            if(DataType==7||DataType==9||DataType==11||DataType==13)return SignedValue(pixel);
            var bits=Bits(pixel);
            if(DataType==34)return BitConverter.Int32BitsToSingle(unchecked((int)bits));
            if(DataType==35)return BitConverter.Int64BitsToDouble(unchecked((long)bits));
            // IEEE binary16, including signed zero, subnormal, infinities and NaN. Unity needs no System.Half.
            var sign=(bits&0x8000)==0?1.0:-1.0;var exponent=(int)((bits>>10)&31);var mantissa=(int)(bits&1023);
            return exponent==31?(mantissa==0?sign*double.PositiveInfinity:double.NaN):exponent==0?sign*(mantissa/1024.0)*Math.Pow(2,-14):sign*(1+mantissa/1024.0)*Math.Pow(2,exponent-15);
        }
        public ushort Value(int pixel) {if(DataType!=8)throw new InvalidOperationException("Depth sample is not U16");return (ushort)UnsignedValue(pixel);}
        /// <summary>
        /// Row-ordered tile-pixel addresses whose rendered float depth is positive
        /// and finite. These are NOT original SourceIndex values. Float conversion
        /// occurs before division, matching scalar GPU rendering; an unrenderable
        /// float meter yields no draws. Original values and source rays stay intact.
        /// The framed input must remain immutable, as for all DepthTile readers.
        /// </summary>
        public uint[] PositivePixelIndices()
        {
            var meter=(float)Meter;
            if(!(meter>0)||float.IsNaN(meter)||float.IsInfinity(meter))return Array.Empty<uint>();
            bool Positive(int pixel)
            {
                var depth=(float)Scalar(pixel)/meter;
                return depth>0&&!float.IsNaN(depth)&&!float.IsInfinity(depth);
            }
            var count=0;
            for(var pixel=0;pixel<Pixels;pixel++)if(Positive(pixel))count++;
            if(count==0)return Array.Empty<uint>();
            // Two passes allocate exactly the retained addresses, avoiding a full
            // raw-raster temporary allocation when most sensor pixels are invalid.
            var result=new uint[count];var next=0;
            for(var pixel=0;pixel<Pixels;pixel++)if(Positive(pixel))result[next++]=(uint)pixel;
            return result;
        }
        public uint SourceIndex(int pixel)
        {
            _=At(pixel);if(!HasSourceIndices)throw new InvalidOperationException("Depth tile has no source indices");
            var at=BinaryHeader.Size+IndicesOffset+pixel*4;return (uint)(Frame[at]|Frame[at+1]<<8|Frame[at+2]<<16|Frame[at+3]<<24);
        }
    }
}
