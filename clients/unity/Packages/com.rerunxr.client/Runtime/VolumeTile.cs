#nullable enable
using System;
using System.IO;
namespace RerunXR.Client
{
    /// <summary>VOLM legacy normalizedR16 or negotiated rawF16, topological[z,y,x].
    /// RawF16 preserves signed/nonfinite bits; opacity handling belongs to shader.
    /// Every GPU upload chunk begins at the4-byte aligned ValuesOffset.</summary>
    public sealed class VolumeTile
    {
        public const int R16=1,F16=2,MaximumVoxels=16777216,PrefixSize=36;
        public const int MaximumF16Voxels=64*1024*1024;
        public const int ValuesOffset=BinaryHeader.Size+PrefixSize;
        public BinaryHeader Header{get;}
        public byte[] Frame{get;private set;}
        public int Width{get;}public int Height{get;}public int Depth{get;}
        public int Voxels{get;}public int Format{get;}public int Colormap{get;}
        public float[] VoxelSize{get;}public float[] ValueRange{get;}
        public float Gamma{get;}public float OpticalDensity{get;}
        static bool Finite(float value)=>!float.IsNaN(value)&&!float.IsInfinity(value);
        public VolumeTile(byte[] frame)
        {
            Header=BinaryHeader.Read(frame);Frame=frame;
            if(Header.FourCC!="VOLM"||Header.PayloadLength<PrefixSize)throw new InvalidDataException("ExpectedVOLM");
            using var reader=new BinaryReader(new MemoryStream(frame,false));reader.BaseStream.Position=BinaryHeader.Size;
            Width=reader.ReadUInt16();Height=reader.ReadUInt16();Depth=reader.ReadUInt16();Format=reader.ReadByte();Colormap=reader.ReadByte();
            var count=(long)Width*Height*Depth;if(Width==0||Height==0||Depth==0||count>(Format==F16&&Header.Minor==1?MaximumF16Voxels:MaximumVoxels))throw new InvalidDataException("InvalidVOLM dimensions");Voxels=(int)count;
            if(Format!=R16&&(Format!=F16||Header.Minor!=1))throw new InvalidDataException("RawF16VOLM requires minor1");
            VoxelSize=new[]{reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle()};ValueRange=new[]{reader.ReadSingle(),reader.ReadSingle()};Gamma=reader.ReadSingle();OpticalDensity=reader.ReadSingle();
            foreach(var value in VoxelSize)if(!Finite(value)||value<=0)throw new InvalidDataException("InvalidVOLM voxel size");
            if(!Finite(ValueRange[0])||!Finite(ValueRange[1])||(Format==R16&&ValueRange[0]>=ValueRange[1])||!Finite(Gamma)||Gamma<=0||!Finite(OpticalDensity)||OpticalDensity<0||Colormap<1||Colormap>12)throw new InvalidDataException("InvalidVOLM transfer metadata");
            var end=ValuesOffset+Voxels*2;var aligned=(end+3)&~3;if(frame.Length!=aligned)throw new InvalidDataException("InvalidVOLM texel length");for(var i=end;i<aligned;i++)if(frame[i]!=0)throw new InvalidDataException("InvalidVOLM padding");
        }
        public ushort Bits(int index){if((uint)index>=(uint)Voxels||Frame.Length==0)throw new ArgumentOutOfRangeException(nameof(index));var offset=ValuesOffset+index*2;return (ushort)(Frame[offset]|Frame[offset+1]<<8);}
        public float Scalar(int index){var bits=Bits(index);return Format==R16?bits/65535f:Half(bits);}
        public void ReleaseEncodedInput(){Frame=Array.Empty<byte>();}
        public static float Half(ushort bits)
        {
            uint sign=(uint)(bits&0x8000)<<16,exponent=(uint)(bits>>10)&31,fraction=(uint)bits&1023;
            if(exponent==0){if(fraction==0)return BitConverter.Int32BitsToSingle((int)sign);var shift=0;while((fraction&1024)==0){fraction<<=1;shift++;}fraction&=1023;return BitConverter.Int32BitsToSingle((int)(sign|((uint)(113-shift)<<23)|(fraction<<13)));}
            return BitConverter.Int32BitsToSingle((int)(sign|((exponent==31?255:exponent+112)<<23)|(fraction<<13)));
        }
    }
}
