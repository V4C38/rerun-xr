#nullable enable
using System;
using System.Runtime.CompilerServices;
using System.IO;
using System.Text;

namespace RerunXR.Client
{
    public sealed class BinaryHeader
    {
        public const int Size = 24;
        public const int MaxPayload = 64 * 1024 * 1024;
        public const int MaxLargeF16Payload = 128 * 1024 * 1024 + 36;
        public string FourCC { get; private set; } = "";
        public ushort Minor { get; private set; }
        public ushort Flags { get; private set; }
        public ulong BlobId { get; private set; }
        public uint EntityIndex { get; private set; }
        public int PayloadLength { get; private set; }
        public static BinaryHeader Read(byte[] frame)
        {
            var header=ReadWire(frame);
            if(header.Flags!=0)throw new InvalidDataException("Expected canonical uncompressed resource");
            return header;
        }
        public static BinaryHeader ReadWire(byte[] frame)
        {
            if (frame.Length < Size) throw new InvalidDataException("Truncated binary header");
            using var reader = new BinaryReader(new MemoryStream(frame, false));
            var fourcc = Encoding.ASCII.GetString(reader.ReadBytes(4));
            var minor = reader.ReadUInt16();
            if (minor > 1) throw new InvalidDataException("Unsupported protocol minor");
            var flags=reader.ReadUInt16();
            if((flags & ~1)!=0)throw new InvalidDataException("Unsupported transport flags");
            var id = reader.ReadUInt64(); var entity = reader.ReadUInt32(); var length = reader.ReadUInt32();
            if ((long)length + Size != frame.Length || length > (fourcc=="VOLM"&&minor==1&&flags==0&&LargeF16Payload(frame)?MaxLargeF16Payload:MaxPayload)) throw new InvalidDataException("Binary payload length mismatch");
            return new BinaryHeader { FourCC = fourcc, Minor = minor, Flags=flags, BlobId = id, EntityIndex = entity, PayloadLength = (int)length };
        }
        static bool LargeF16Payload(byte[] frame)
        {
            if(frame.Length<Size+36||frame[Size+6]!=2)return false;
            int width=frame[Size]|frame[Size+1]<<8,height=frame[Size+2]|frame[Size+3]<<8,depth=frame[Size+4]|frame[Size+5]<<8;
            long count=(long)width*height*depth;return width>0&&height>0&&depth>0&&count<=VolumeTile.MaximumF16Voxels&&frame.LongLength==((Size+36+count*2+3)&~3L);
        }
    }

    public sealed class PointTile
    {
        static readonly ConditionalWeakTable<byte[],PointTile> validated = new ConditionalWeakTable<byte[],PointTile>();
        /// <summary>Reuse validated metadata while the immutable framed input remains owned.</summary>
        public static PointTile ReadImmutable(byte[] frame) => validated.GetValue(frame, bytes => new PointTile(bytes));
        public byte[] Frame { get; }
        public BinaryHeader Header { get; }
        public float[] Min { get; } = new float[3];
        public float[] Max { get; } = new float[3];
        public float[] Scale { get; } = new float[3];
        public int Count { get; }
        public float Radius { get; }
        public uint Flags { get; }
        public bool ScreenSpace => (Flags & 2) != 0;
        public bool PerPointRadii => (Flags & 4) != 0;
        public int RecordsOffset => BinaryHeader.Size + 48;
        public int ColoursOffset => RecordsOffset + Count * 8;
        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        public PointTile(byte[] frame)
        {
            Header = BinaryHeader.Read(frame);
            if (Header.FourCC != "PNTS" || Header.PayloadLength < 48) throw new InvalidDataException("Expected PNTS tile");
            using var reader = new BinaryReader(new MemoryStream(frame, false));
            reader.BaseStream.Position = BinaryHeader.Size;
            for (var axis = 0; axis < 3; axis++) Min[axis] = reader.ReadSingle();
            for (var axis = 0; axis < 3; axis++) Max[axis] = reader.ReadSingle();
            for (var axis = 0; axis < 3; axis++) Scale[axis] = reader.ReadSingle();
            var count = reader.ReadUInt32(); var flags = reader.ReadUInt32(); Radius = reader.ReadSingle();
            Flags = flags;
            if (count == 0 || count > 16384 || (flags != 1 && flags != 3 && flags != 5) || (Header.Minor == 0 && flags != 1) || Header.PayloadLength != 48 + count * ((flags & 4) != 0 ? 16 : 12))
                throw new InvalidDataException("Unsupported or malformed PNTS layout");
            if (!Finite(Radius) || Radius <= 0) throw new InvalidDataException("Invalid PNTS radius");
            for (var axis = 0; axis < 3; axis++)
                if (!Finite(Min[axis]) || !Finite(Max[axis]) || !Finite(Scale[axis]) || Min[axis] > Max[axis] || Scale[axis] < 0)
                    throw new InvalidDataException("Invalid PNTS bounds");
            Count = (int)count; Frame = frame;
            if (PerPointRadii) for (var index = 0; index < Count; index++)
            {
                var value = RadiusAt(index);
                if (!Finite(value) || value == 0) throw new InvalidDataException("Invalid per-point radius");
            }
        }
        /// <summary>Signed Rerun radius: positive world units, negative UI points.</summary>
        public float RadiusAt(int index)
        {
            if (index < 0 || index >= Count) throw new ArgumentOutOfRangeException(nameof(index));
            return PerPointRadii ? BitConverter.ToSingle(Frame, BinaryHeader.Size + 48 + Count * 12 + index * 4) : ScreenSpace ? -Radius : Radius;
        }
        public float Coordinate(int index, int axis)
        {
            if (index < 0 || index >= Count || axis < 0 || axis > 2) throw new ArgumentOutOfRangeException();
            var offset = RecordsOffset + index * 8 + axis * 2;
            return Min[axis] + (Frame[offset] | Frame[offset + 1] << 8) * Scale[axis];
        }
    }
}
