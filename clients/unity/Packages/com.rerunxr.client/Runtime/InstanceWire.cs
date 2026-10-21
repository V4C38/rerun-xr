#nullable enable
using System;
using System.IO;
namespace RerunXR.Client
{
    /// <summary>Validated immutable INST wire view. Validation allocates no per-instance objects.</summary>
    public sealed class InstanceWire
    {
        public byte[] Frame { get; }
        public BinaryHeader Header { get; }
        public Primitive Primitive { get; }
        public bool ScreenSpace { get; }
        public bool WorldArrow { get; }
        public int Count { get; }
        public bool CapsuleDimensions {get;}
        public int Stride => CapsuleDimensions?48:RecordSize;
        public const int RecordSize=44, RecordsOffset=BinaryHeader.Size+8;
        public InstanceWire(byte[] frame)
        {
            Header=BinaryHeader.Read(frame); Frame=frame;
            if(Header.FourCC!="INST" || Header.PayloadLength<8)throw new InvalidDataException("Expected INST payload");
            var primitive=frame[24];var flags=frame[25];
            if(primitive>4 || (flags>2 && flags!=4) || (Header.Minor==0 && flags!=0) || frame[26]!=0 || frame[27]!=0)throw new InvalidDataException("Invalid INST primitive or flags");
            Primitive=(Primitive)primitive;ScreenSpace=flags==1;WorldArrow=flags==4;CapsuleDimensions=flags==2;
            if(CapsuleDimensions&&Primitive!=Primitive.Capsule)throw new InvalidDataException("Capsule dimensions require Capsule primitive");
            if((ScreenSpace||WorldArrow) && Primitive!=Primitive.Cylinder && Primitive!=Primitive.Cone)throw new InvalidDataException("Invalid screen-arrow primitive");
            var count=BitConverter.ToUInt32(frame,28);
            if(8L+count*Stride!=Header.PayloadLength)throw new InvalidDataException("Invalid INST count");
            if(count>32768)throw new InvalidDataException("Primitive count exceeds admission");
            Count=(int)count;
            for(var index=0;index<Count;index++)
            {
                double norm=0;
                for(var field=0;field<10;field++)
                {
                    var value=Float(index,field);
                    if(float.IsNaN(value)||float.IsInfinity(value))throw new InvalidDataException("Nonfinite INST value");
                    if(field>=3 && field<7)norm+=(double)value*value;
                }
                if(Math.Abs(norm-1)>.001)throw new InvalidDataException("Invalid INST quaternion");
                if(CapsuleDimensions){var ratio=CapsuleRatio(index);if(float.IsNaN(ratio)||float.IsInfinity(ratio)||ratio<0)throw new InvalidDataException("Invalid capsule ratio");}
                if((ScreenSpace||WorldArrow) && (Float(index,7)<=0 || Float(index,7)!=Float(index,8) || Float(index,9)<0))throw new InvalidDataException("Invalid screen-arrow dimensions");
            }
        }
        public float Float(int index,int field)
        {
            if((uint)index>=(uint)Count || (uint)field>=10)throw new ArgumentOutOfRangeException();
            return BitConverter.ToSingle(Frame,RecordsOffset+index*Stride+field*4);
        }
        public float CapsuleRatio(int index)
        {
            if((uint)index>=(uint)Count)throw new ArgumentOutOfRangeException(nameof(index));
            return CapsuleDimensions?BitConverter.ToSingle(Frame,RecordsOffset+index*Stride+44):0;
        }
        public uint Color(int index)
        {
            if((uint)index>=(uint)Count)throw new ArgumentOutOfRangeException(nameof(index));
            return BitConverter.ToUInt32(Frame,RecordsOffset+index*Stride+40);
        }
    }
}
