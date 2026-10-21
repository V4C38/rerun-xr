#nullable enable
using System;
using System.IO;

namespace RerunXR.Client
{
    public sealed class LineTile
    {
        public BinaryHeader Header { get; }
        public byte[] Frame { get; }
        public int Strips { get; }
        public int Points { get; }
        public int Segments => Points - Strips;
        public float Radius { get; }
        public bool ScreenSpace { get; }
        public uint Flags { get; }
        public bool VariableRadii => (Flags & 24u) != 0;
        public float MaxWorldRadius { get; private set; }
        public float MaxScreenRadius { get; private set; }
        public float RadiusAt(int strip,int point)
        {
            if(strip<0||strip>=Strips||point<0||point>=Points)throw new ArgumentOutOfRangeException();
            if(!VariableRadii)return ScreenSpace?-Radius:Radius;
            int index=(Flags&8u)!=0?strip:point;
            return BitConverter.ToSingle(Frame,BinaryHeader.Size+20+Strips*8+Points*12+index*4);
        }
        public float[] Min { get; } = new[] { float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity };
        public float[] Max { get; } = new[] { float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity };
        static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
        public LineTile(byte[] frame)
        {
            Header = BinaryHeader.Read(frame); Frame = frame;
            if (Header.FourCC != "LINE" || Header.PayloadLength < 20) throw new InvalidDataException("Expected LINE tile");
            using var reader = new BinaryReader(new MemoryStream(frame, false)); reader.BaseStream.Position = BinaryHeader.Size;
            var strips = reader.ReadUInt32(); var points = reader.ReadUInt32(); var flags = reader.ReadUInt32(); Flags=flags; Radius = reader.ReadSingle();
            if (strips == 0 || (ulong)points < (ulong)strips * 2 || !(flags==0||flags==4||(Header.Minor>=1&&(flags==8||flags==16))) || !Finite(Radius) || Radius <= 0 || ((flags==8||flags==16)&&Radius!=1) ||
                20L + (long)strips * 8 + (long)points * 12 + (flags==8?(long)strips*4:flags==16?(long)points*4:0) != Header.PayloadLength) throw new InvalidDataException("Invalid LINE header or length");
            Strips = checked((int)strips); Points = checked((int)points); ScreenSpace = flags == 4;
            var start = reader.ReadUInt32(); if (start != 0) throw new InvalidDataException("Invalid LINE first strip");
            for (var i = 0; i < Strips; i++)
            {
                var end = reader.ReadUInt32();
                if ((ulong)end < (ulong)start + 2 || end > points) throw new InvalidDataException("Invalid LINE strip range");
                start = end;
            }
            if (start != points) throw new InvalidDataException("Invalid LINE last strip");
            for (var i = 0; i < Points; i++) for (var axis = 0; axis < 3; axis++)
            {
                var value = reader.ReadSingle(); if (!Finite(value)) throw new InvalidDataException("Non-finite LINE position");
                Min[axis] = Math.Min(Min[axis], value); Max[axis] = Math.Max(Max[axis], value);
            }
            if(VariableRadii){
                reader.BaseStream.Position=BinaryHeader.Size+20L+Strips*8L+Points*12L;
                int count=flags==8?Strips:Points;
                for(int i=0;i<count;i++){
                    float radius=reader.ReadSingle();if(!Finite(radius))throw new InvalidDataException("Non-finite LINE radius");
                    if(BitConverter.SingleToInt32Bits(radius)<0)MaxScreenRadius=Math.Max(MaxScreenRadius,-radius);
                    else MaxWorldRadius=Math.Max(MaxWorldRadius,radius);
                }
            }else if(ScreenSpace)MaxScreenRadius=Radius;else MaxWorldRadius=Radius;

        }
    }
}
