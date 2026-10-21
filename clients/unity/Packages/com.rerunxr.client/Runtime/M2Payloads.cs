#nullable enable
using System;
using System.Collections.Generic;
using System.IO;

namespace RerunXR.Client
{
    // Validate lengths before allocating. All offsets refer to little-endian wire bytes.
    internal static class PayloadReader
    {
        public static BinaryReader Open(byte[] frame, string fourcc, int minimum, out BinaryHeader header)
        {
            header = BinaryHeader.Read(frame);
            if (header.FourCC != fourcc || header.PayloadLength < minimum)
                throw new InvalidDataException("Expected " + fourcc + " payload");
            var reader = new BinaryReader(new MemoryStream(frame, false));
            reader.BaseStream.Position = BinaryHeader.Size;
            return reader;
        }
        public static float Float(BinaryReader reader)
        {
            var value = reader.ReadSingle();
            if (float.IsNaN(value) || float.IsInfinity(value)) throw new InvalidDataException("Nonfinite payload value");
            return value;
        }
        public static float[] Floats(BinaryReader reader, int count)
        {
            var values = new float[count];
            for (var i = 0; i < count; i++) values[i] = Float(reader);
            return values;
        }
    }
    public enum Primitive : byte { Box = 0, Ellipsoid = 1, Capsule = 2, Cylinder = 3, Cone = 4 }
    public sealed class Pose
    {
        public float[] Position { get; }
        public float[] Quaternion { get; }
        public float[] Scale { get; }
        internal Pose(BinaryReader reader)
        {
            Position = PayloadReader.Floats(reader, 3);
            Quaternion = PayloadReader.Floats(reader, 4);
            Scale = PayloadReader.Floats(reader, 3);
            double norm = 0;
            foreach (var value in Quaternion) norm += (double)value * value;
            if (Math.Abs(norm - 1) > .001) throw new InvalidDataException("Pose quaternion must be normalized");
        }
    }
    public sealed class PrimitiveInstance
    {
        public Pose Pose { get; }
        public byte[] Rgba { get; }
        public float CapsuleRatio {get;}
        internal PrimitiveInstance(BinaryReader reader,bool capsuleDimensions=false) {
            Pose=new Pose(reader);Rgba=reader.ReadBytes(4);
            if(capsuleDimensions){CapsuleRatio=PayloadReader.Float(reader);if(CapsuleRatio<0)throw new InvalidDataException("Invalid capsule ratio");}
        }
    }
    public sealed class InstanceTile
    {
        public BinaryHeader Header { get; }
        public Primitive Primitive { get; }
        public bool ScreenSpace { get; }
        public bool WorldArrow { get; }
        public bool CapsuleDimensions {get;}
        public PrimitiveInstance[] Instances { get; }
        public const int RecordsOffset = BinaryHeader.Size + 8;
        public const int RecordSize = 44;
        public InstanceTile(byte[] frame)
        {
            using var reader = PayloadReader.Open(frame, "INST", 8, out var header); Header = header;
            var primitive = reader.ReadByte();
            var flags = reader.ReadByte();
            ScreenSpace = flags == 1;WorldArrow=flags==4;CapsuleDimensions=flags==2;
            if (primitive > 4 || (flags > 2 && flags != 4) || (Header.Minor == 0 && flags != 0) || reader.ReadByte() != 0 || reader.ReadByte() != 0)
                throw new InvalidDataException("Invalid INST primitive or padding");
            Primitive = (Primitive)primitive;
            if(CapsuleDimensions&&Primitive!=Primitive.Capsule)throw new InvalidDataException("Capsule dimensions require Capsule primitive");
            if ((ScreenSpace||WorldArrow) && Primitive != Primitive.Cylinder && Primitive != Primitive.Cone) throw new InvalidDataException("Invalid screen-arrow primitive");
            var count = reader.ReadUInt32();
            if (8L + count * (CapsuleDimensions?48L:44L) != Header.PayloadLength) throw new InvalidDataException("Invalid INST count");
            // The typed convenience reader owns objects/arrays per record. Reject oversized
            // materialization before allocating; render/network paths use InstanceWire.
            if (8L + count * (44L + 512L) > 32L * 1024 * 1024) throw new InvalidDataException("INST typed materialization exceeds 32 MiB");
            Instances = new PrimitiveInstance[(int)count];
            for (var i = 0; i < Instances.Length; i++)
            {
                Instances[i] = new PrimitiveInstance(reader,CapsuleDimensions);
                var scale=Instances[i].Pose.Scale;
                if((ScreenSpace||WorldArrow) && (scale[0]<=0 || scale[0]!=scale[1] || scale[2]<0)) throw new InvalidDataException("Invalid screen-arrow dimensions");
            }
        }
    }
    public sealed class PoseTile
    {
        public BinaryHeader Header { get; }
        public Pose[] Poses { get; }
        public const int RecordsOffset = BinaryHeader.Size + 4;
        public const int RecordSize = 40;
        public PoseWire Wire {get;}
        public bool IsAffine => Wire.IsAffine;
        public int Count => Wire.Count;
        public PoseTile(byte[] frame)
        {
            Wire=new PoseWire(frame);Header=Wire.Header;
            Poses=IsAffine?Array.Empty<Pose>():new Pose[Count];
            if(!IsAffine){using var reader=new BinaryReader(new MemoryStream(frame,false));reader.BaseStream.Position=Wire.ValuesOffset;for(var i=0;i<Count;i++)Poses[i]=new Pose(reader);}
        }
    }
    public sealed class SeriesData
    {
        public uint SeriesIndex { get; internal set; }
        public long[] Times { get; internal set; } = Array.Empty<long>();
        public float[] Min { get; internal set; } = Array.Empty<float>();
        public float[] Max { get; internal set; } = Array.Empty<float>();
        public float[]? Values { get; internal set; }
        public float[]? BandLow { get; internal set; }
        public float[]? BandHigh { get; internal set; }
        public bool[]? Breaks { get; internal set; }
    }
    public sealed class SeriesTile
    {
        public BinaryHeader Header { get; }
        public uint ViewId { get; }
        public SeriesData[] Series { get; }
        static void Bounds(float[] lo, float[] hi)
        {
            for (var i = 0; i < lo.Length; i++) if (lo[i] > hi[i]) throw new InvalidDataException("Reversed SERS envelope");
        }
        public SeriesTile(byte[] frame)
        {
            using var reader = PayloadReader.Open(frame, "SERS", 8, out var header); Header = header;
            ViewId = reader.ReadUInt32(); var count = reader.ReadUInt32();
            if (count > (Header.PayloadLength - 8) / 12) throw new InvalidDataException("Invalid SERS series count");
            Series = new SeriesData[(int)count]; var ids = new HashSet<uint>();
            for (var i = 0; i < Series.Length; i++)
            {
                if (reader.BaseStream.Length - reader.BaseStream.Position < 12) throw new InvalidDataException("Truncated SERS series header");
                var id = reader.ReadUInt32(); var n = reader.ReadUInt32(); var flags = reader.ReadUInt32();
                if (flags > 7 || (header.Minor == 0 && (flags & 6) != 0) || !ids.Add(id) || n * (((flags & 1) != 0 ? 24L : 16L) + ((flags & 2) != 0 ? 1L : 0L) + ((flags & 4) != 0 ? 4L : 0L)) > reader.BaseStream.Length - reader.BaseStream.Position)
                    throw new InvalidDataException("Invalid SERS flags, id or sample count");
                var s = new SeriesData { SeriesIndex = id, Times = new long[(int)n] };
                for (var j = 0; j < s.Times.Length; j++)
                {
                    s.Times[j] = reader.ReadInt64();
                    if (j > 0 && s.Times[j] < s.Times[j-1]) throw new InvalidDataException("Unordered SERS times");
                }
                s.Min = PayloadReader.Floats(reader, (int)n); s.Max = PayloadReader.Floats(reader, (int)n); Bounds(s.Min, s.Max);
                if ((flags & 1) != 0)
                {
                    s.BandLow = PayloadReader.Floats(reader, (int)n); s.BandHigh = PayloadReader.Floats(reader, (int)n); Bounds(s.BandLow, s.BandHigh);
                }
                if ((flags & 4) != 0) s.Values = PayloadReader.Floats(reader, (int)n);
                if ((flags & 2) != 0) { s.Breaks = new bool[(int)n]; for (var j = 0; j < (int)n; j++) { var b = reader.ReadByte(); if (b > 1) throw new InvalidDataException("Invalid SERS break flag"); s.Breaks[j] = b != 0; } }
                Series[i] = s;
            }
            if (reader.BaseStream.Position != reader.BaseStream.Length) throw new InvalidDataException("Trailing SERS bytes");
        }
    }
    public enum VideoCodec : byte { H264 = 0, H265 = 1, Av1 = 2, Vp8 = 3, Vp9 = 4 }
    public sealed class VideoSample
    {
        public BinaryHeader Header { get; }
        public uint StreamId { get; }
        public VideoCodec Codec { get; }
        public bool Keyframe { get; }
        public long Pts { get; }
        public byte[] Data { get; }
        public VideoSample(byte[] frame)
        {
            using var reader = PayloadReader.Open(frame, "VSMP", 17, out var header); Header = header;
            StreamId = reader.ReadUInt32(); var codec = reader.ReadByte(); var keyframe = reader.ReadByte();
            if (codec > (header.Minor == 1 ? 4 : 2) || keyframe > 1 || reader.ReadUInt16() != 0) throw new InvalidDataException("Invalid VSMP codec, flags or padding");
            Codec = (VideoCodec)codec; Keyframe = keyframe == 1; Pts = reader.ReadInt64();
            Data = reader.ReadBytes(Header.PayloadLength - 16);
        }
    }
}
