#nullable enable
using System;
using System.IO;

namespace RerunXR.Client
{
    /// <summary>Immutable, aligned POSE view. Affine minor1 keeps shear and singular transforms.</summary>
    public sealed class PoseWire
    {
        public const int MaximumCount=32768;
        public byte[] Frame {get;}
        public BinaryHeader Header {get;}
        public int Count {get;}
        public bool IsAffine {get;}
        public int Stride => IsAffine?48:40;
        public int ValuesOffset => BinaryHeader.Size+(IsAffine?8:4);
        public PoseWire(byte[] frame)
        {
            Frame=frame;Header=BinaryHeader.Read(frame);
            if(Header.FourCC!="POSE"||Header.PayloadLength<4)throw new InvalidDataException("Expected POSE payload");
            var tagged=BitConverter.ToUInt32(frame,BinaryHeader.Size);IsAffine=(tagged&0x80000000U)!=0;
            var count=tagged&0x7fffffffU;
            if(count>MaximumCount)throw new InvalidDataException("Pose count exceeds admission");
            if(IsAffine&&(Header.Minor!=1||Header.PayloadLength<8||BitConverter.ToUInt32(frame,BinaryHeader.Size+4)!=1))throw new InvalidDataException("Unsupported affine POSE layout");
            if((IsAffine?8L:4L)+count*Stride!=Header.PayloadLength)throw new InvalidDataException("Invalid POSE length");
            Count=(int)count;
            for(var i=0;i<Count;i++)
            {
                double norm=0;
                for(var f=0;f<(IsAffine?12:10);f++)
                {
                    var value=Float(i,f);
                    if(float.IsNaN(value)||float.IsInfinity(value))throw new InvalidDataException("Nonfinite POSE value");
                    if(!IsAffine&&f>=3&&f<7)norm+=(double)value*value;
                }
                if(!IsAffine&&Math.Abs(norm-1)>.001)throw new InvalidDataException("Pose quaternion must be normalized");
            }
        }
        public float Float(int index,int field)
        {
            if((uint)index>=(uint)Count||(uint)field>=(IsAffine?12U:10U))throw new ArgumentOutOfRangeException();
            return BitConverter.ToSingle(Frame,ValuesOffset+index*Stride+field*4);
        }
        /// <summary>Column-major 3x4, with no inverse or TRS decomposition. Reuse the destination.</summary>
        public void Affine(int index,double[] destination)
        {
            if(destination==null||destination.Length<12)throw new ArgumentException("Affine destination needs12 fields");
            if(IsAffine){for(var f=0;f<12;f++)destination[f]=Float(index,f);return;}
            double x=Float(index,3),y=Float(index,4),z=Float(index,5),w=Float(index,6);
            var norm=Math.Sqrt(x*x+y*y+z*z+w*w);x/=norm;y/=norm;z/=norm;w/=norm;
            double sx=Float(index,7),sy=Float(index,8),sz=Float(index,9);
            destination[0]=(1-2*(y*y+z*z))*sx;destination[1]=2*(x*y+z*w)*sx;destination[2]=2*(x*z-y*w)*sx;
            destination[3]=2*(x*y-z*w)*sy;destination[4]=(1-2*(x*x+z*z))*sy;destination[5]=2*(y*z+x*w)*sy;
            destination[6]=2*(x*z+y*w)*sz;destination[7]=2*(y*z-x*w)*sz;destination[8]=(1-2*(x*x+y*y))*sz;
            destination[9]=Float(index,0);destination[10]=Float(index,1);destination[11]=Float(index,2);
        }
    }
}
