#nullable enable
using System;
using System.IO;
namespace RerunXR.Client
{
    /// <summary>Immutable SPLT prefix and compact source records. GPU offsets exclude
    /// the 24-byte transport header; SH RGB half triples have one final padding.</summary>
    public sealed class SplatTile
    {
        public const int PrefixSize=56,RecordSize=24,MaximumSplats=65536;
        public BinaryHeader Header{get;}
        public byte[] Frame{get;private set;}
        public float[] Minimum{get;}public float[] Maximum{get;}public float[] Quantization{get;}
        public float MaximumScale{get;private set;}
        public int Count{get;}public int Degree{get;}public int Coefficients{get;}
        public int RecordsOffset=>PrefixSize;
        public int ShOffset=>PrefixSize+Count*RecordSize;
        // Mono can keep arithmetic temporaries wider than a serialized f32.
        static float F32(float value)=>BitConverter.ToSingle(BitConverter.GetBytes(value),0);
        static bool Finite(float x)=>!float.IsNaN(x)&&!float.IsInfinity(x);
        public SplatTile(byte[] frame)
        {
            Header=BinaryHeader.Read(frame);Frame=frame;
            if(Header.FourCC!="SPLT"||Header.PayloadLength<PrefixSize)throw new InvalidDataException("Expected SPLT");
            using var r=new BinaryReader(new MemoryStream(frame,false));r.BaseStream.Position=BinaryHeader.Size;
            Minimum=new[]{r.ReadSingle(),r.ReadSingle(),r.ReadSingle()};Maximum=new[]{r.ReadSingle(),r.ReadSingle(),r.ReadSingle()};Quantization=new[]{r.ReadSingle(),r.ReadSingle(),r.ReadSingle()};
            var count=r.ReadUInt32();var flags=r.ReadUInt32();var radius=r.ReadSingle();var degree=r.ReadUInt32();var reserved=r.ReadUInt32();
            if(count==0||count>MaximumSplats||degree>3||reserved!=0||radius!=0||flags!=(degree>0?8u:0u))throw new InvalidDataException("Invalid SPLT prefix");
            Count=(int)count;Degree=(int)degree;Coefficients=(Degree+1)*(Degree+1)-1;
            for(var i=0;i<3;i++){var expected=F32(F32(Maximum[i]-Minimum[i])/65535f);if(!Finite(Minimum[i])||!Finite(Maximum[i])||Maximum[i]<Minimum[i]||!Finite(Quantization[i])||Quantization[i]<0||Quantization[i]!=expected)throw new InvalidDataException($"Invalid SPLT bounds axis{i}: min={Minimum[i]:R} max={Maximum[i]:R} quantization={Quantization[i]:R} expected={expected:R}");}
            var end=checked(BinaryHeader.Size+ShOffset+Count*Coefficients*6);if(frame.Length!=((end+3)&~3))throw new InvalidDataException("SPLT length mismatch");
            for(var i=0;i<Count;i++){
                var o=BinaryHeader.Size+PrefixSize+i*RecordSize;
                if(U16(o+6)!=0||U16(o+14)!=0)throw new InvalidDataException("Nonzero SPLT record padding");
                var packed=(uint)(frame[o+16]|frame[o+17]<<8|frame[o+18]<<16|frame[o+19]<<24);var squared=0f;var maxComponent=0f;for(var lane=0;lane<3;lane++){var value=(((packed>>(lane*10))&1023)/1023f*2-1)/1.4142135623730951f;squared+=value*value;maxComponent=Math.Max(maxComponent,Math.Abs(value));}if(squared>1.005f||maxComponent>Math.Sqrt(Math.Max(0,1-squared))+.005)throw new InvalidDataException("Invalid smallest-three quaternion");
                for(var axis=0;axis<3;axis++){var scale=VolumeTile.Half(U16(o+8+axis*2));if(!Finite(scale)||scale<0)throw new InvalidDataException("Invalid SPLT standard deviation");MaximumScale=Math.Max(MaximumScale,scale);}
            }
            for(var o=BinaryHeader.Size+ShOffset;o<end;o+=2)if(!Finite(VolumeTile.Half(U16(o))))throw new InvalidDataException("Invalid SPLT spherical harmonics");
            for(var o=end;o<frame.Length;o++)if(frame[o]!=0)throw new InvalidDataException("Nonzero SPLT trailing padding");
        }
        ushort U16(int o)=>(ushort)(Frame[o]|Frame[o+1]<<8);
        public float[] Center(int index){if((uint)index>=(uint)Count)throw new ArgumentOutOfRangeException(nameof(index));var o=BinaryHeader.Size+PrefixSize+index*RecordSize;return new[]{Minimum[0]+U16(o)*Quantization[0],Minimum[1]+U16(o+2)*Quantization[1],Minimum[2]+U16(o+4)*Quantization[2]};}
        public static float[] Quaternion(uint bits){var largest=(int)(bits>>30);var q=new float[4];var lane=0;var sum=0f;for(var i=0;i<4;i++)if(i!=largest){q[i]=(((bits>>(lane*10))&1023)/1023f*2-1)/1.4142135623730951f;sum+=q[i]*q[i];lane++;}q[largest]=(float)Math.Sqrt(Math.Max(0,1-sum));return q;}
        public void ReleaseEncodedInput()=>Frame=Array.Empty<byte>();
    }
}
