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
        internal PrimitiveInstance(BinaryReader reader) { Pose = new Pose(reader); Rgba = reader.ReadBytes(4); }
    }
    public sealed class InstanceTile
    {
        public BinaryHeader Header { get; }
        public Primitive Primitive { get; }
        public PrimitiveInstance[] Instances { get; }
        public const int RecordsOffset = BinaryHeader.Size + 8;
        public const int RecordSize = 44;
        public InstanceTile(byte[] frame)
        {
            using var reader = PayloadReader.Open(frame, "INST", 8, out var header); Header = header;
            var primitive = reader.ReadByte();
            if (primitive > 4 || reader.ReadByte() != 0 || reader.ReadByte() != 0 || reader.ReadByte() != 0)
                throw new InvalidDataException("Invalid INST primitive or padding");
            Primitive = (Primitive)primitive;
            var count = reader.ReadUInt32();
            if (8L + count * 44L != Header.PayloadLength) throw new InvalidDataException("Invalid INST count");
            Instances = new PrimitiveInstance[(int)count];
            for (var i = 0; i < Instances.Length; i++) Instances[i] = new PrimitiveInstance(reader);
        }
    }
    public sealed class PoseTile
    {
        public BinaryHeader Header { get; }
        public Pose[] Poses { get; }
        public const int RecordsOffset = BinaryHeader.Size + 4;
        public const int RecordSize = 40;
        public PoseTile(byte[] frame)
        {
            using var reader = PayloadReader.Open(frame, "POSE", 4, out var header); Header = header;
            var count = reader.ReadUInt32();
            if (4L + count * 40L != Header.PayloadLength) throw new InvalidDataException("Invalid POSE count");
            Poses = new Pose[(int)count];
            for (var i = 0; i < Poses.Length; i++) Poses[i] = new Pose(reader);
        }
    }
    public sealed class SeriesData
    {
        public uint SeriesIndex { get; internal set; }
        public long[] Times { get; internal set; } = Array.Empty<long>();
        public float[] Min { get; internal set; } = Array.Empty<float>();
        public float[] Max { get; internal set; } = Array.Empty<float>();
        public float[]? BandLow { get; internal set; }
        public float[]? BandHigh { get; internal set; }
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
                if (flags > 1 || !ids.Add(id) || n * (flags == 1 ? 24L : 16L) > reader.BaseStream.Length - reader.BaseStream.Position)
                    throw new InvalidDataException("Invalid SERS flags, id or sample count");
                var s = new SeriesData { SeriesIndex = id, Times = new long[(int)n] };
                for (var j = 0; j < s.Times.Length; j++)
                {
                    s.Times[j] = reader.ReadInt64();
                    if (j > 0 && s.Times[j] < s.Times[j-1]) throw new InvalidDataException("Unordered SERS times");
                }
                s.Min = PayloadReader.Floats(reader, (int)n); s.Max = PayloadReader.Floats(reader, (int)n); Bounds(s.Min, s.Max);
                if (flags == 1)
                {
                    s.BandLow = PayloadReader.Floats(reader, (int)n); s.BandHigh = PayloadReader.Floats(reader, (int)n); Bounds(s.BandLow, s.BandHigh);
                }
                Series[i] = s;
            }
            if (reader.BaseStream.Position != reader.BaseStream.Length) throw new InvalidDataException("Trailing SERS bytes");
        }
    }
    public enum VideoCodec : byte { H264 = 0, H265 = 1, Av1 = 2 }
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
            if (codec > 2 || keyframe > 1 || reader.ReadUInt16() != 0) throw new InvalidDataException("Invalid VSMP codec, flags or padding");
            Codec = (VideoCodec)codec; Keyframe = keyframe == 1; Pts = reader.ReadInt64();
            Data = reader.ReadBytes(Header.PayloadLength - 16);
        }
    }
}
