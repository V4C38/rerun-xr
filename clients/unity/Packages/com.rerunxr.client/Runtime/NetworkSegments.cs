#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
namespace RerunXR.Client
{
    public readonly struct NetworkFrame
    {
        public readonly bool Text;public readonly byte[] Bytes;
        internal NetworkFrame(bool text,byte[] bytes){Text=text;Bytes=bytes;}
    }
    /// <summary>Negotiated transport only. Typed readers see exactly one complete original frame.
    /// One binary64MiB+24 and one text4MiB buffer; contiguous fixed-size fragments forbid sparse growth.</summary>
    public sealed class NetworkSegments
    {
        public const int ChunkBytes=16384-24-8;
        public const int MaxBinaryBytes=64*1024*1024+24,MaxTextBytes=4*1024*1024;
        sealed class Transfer{public ulong Id;public byte[] Bytes=Array.Empty<byte>();public int Offset,Count;}
        readonly Transfer?[] active=new Transfer?[2];readonly ulong[] latest=new ulong[2];
        public long BufferedBytes{get;private set;}public long PeakBytes{get;private set;}
        public ulong LatestKnownTransferId=>Math.Max(latest[0],latest[1]);
        public int ActiveCount=>(active[0]==null?0:1)+(active[1]==null?0:1);
        public static bool IsSegment(byte[] bytes)=>bytes.Length>=4&&bytes[0]=='N'&&bytes[1]=='S'&&bytes[2]=='E'&&bytes[3]=='G';
        public NetworkFrame? Accept(byte[] frame,bool negotiated)
        {
            if(!negotiated)throw new InvalidDataException("Network segmentation was not negotiated");
            if(frame.Length<33||frame.Length>16384||!IsSegment(frame))throw new InvalidDataException("Invalid network segment size/signature");
            var span=frame.AsSpan();ushort minor=BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(4,2));ushort flags=BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(6,2));
            ulong id=BinaryPrimitives.ReadUInt64LittleEndian(span.Slice(8,8));uint kind=BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(16,4));uint length=BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(20,4));
            uint total=BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(24,4));uint offset=BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(28,4));int bytes=frame.Length-32;
            if(minor!=1||flags!=0||id==0||kind>1||length!=frame.Length-24||total>(kind==1?MaxTextBytes:MaxBinaryBytes)||total<(kind==1?1:24)||offset>total||bytes>total-offset||bytes<1||bytes!=ChunkBytes&&offset+bytes!=total)throw new InvalidDataException("Invalid network segment header/range");
            int slot=(int)kind;var transfer=active[slot];
            if(transfer==null)
            {
                if(offset!=0||id<=latest[slot])throw new InvalidDataException("Replayed/missing initial network segment");
                // All bounds and replay checks precede allocation.
                transfer=new Transfer{Id=id,Bytes=new byte[total]};active[slot]=transfer;latest[slot]=id;BufferedBytes+=total;PeakBytes=Math.Max(PeakBytes,BufferedBytes);
            }
            if(transfer.Id!=id||transfer.Bytes.Length!=total||transfer.Offset!=offset)throw new InvalidDataException("Conflicting/out-of-order/duplicate network segment");
            if(++transfer.Count>(transfer.Bytes.Length+ChunkBytes-1)/ChunkBytes)throw new InvalidDataException("Network segment count exceeds bound");
            Buffer.BlockCopy(frame,32,transfer.Bytes,transfer.Offset,bytes);transfer.Offset+=bytes;
            if(transfer.Offset!=transfer.Bytes.Length)return null;
            active[slot]=null;BufferedBytes-=transfer.Bytes.Length;return new NetworkFrame(kind==1,transfer.Bytes);
        }
        public void Cancel(ulong id)
        {
            if(id==0)throw new InvalidDataException("Invalid cancelled transfer identity");
            bool known=false;for(int i=0;i<2;i++){if(active[i]?.Id==id){BufferedBytes-=active[i]!.Bytes.Length;active[i]=null;known=true;}if(id<=latest[i])known=true;}
            if(!known)throw new InvalidDataException("Unknown cancelled network transfer");
        }
        public void Clear(){active[0]=active[1]=null;BufferedBytes=0;}
    }
}
