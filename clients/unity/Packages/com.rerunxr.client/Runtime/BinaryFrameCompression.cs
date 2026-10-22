#nullable enable
using System;
using System.IO;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using ZstdSharp;
using ZstdSharp.Unsafe;
namespace RerunXR.Client
{
    /// <summary>Optional standard zstd transport. Every typed reader/cache sees canonical flag-zero bytes.</summary>
    public static class BinaryFrameCompression
    {
        public const ushort ZstdFlag=1;
        public const int MaximumWindow=BinaryHeader.MaxPayload;
        static readonly SemaphoreSlim Workers=new SemaphoreSlim(2,2);
        static int pending;
        public const long MaximumStagingBytes=256L*1024*1024;
        const ulong MaximumPooledWindow=1024*1024;
        static long stagingBytes,peakStagingBytes,decodedFrames,wireBytesDecoded,canonicalBytesDecoded,legacyLayoutsDecoded;
        public static long TotalDecodedFrames=>Interlocked.Read(ref decodedFrames);
        public static long WireBytesDecoded=>Interlocked.Read(ref wireBytesDecoded);
        public static long CanonicalBytesDecoded=>Interlocked.Read(ref canonicalBytesDecoded);
        public static long LegacyLayoutsDecoded=>Interlocked.Read(ref legacyLayoutsDecoded);
        public static long StagingBytes=>Interlocked.Read(ref stagingBytes);
        public static long PeakStagingBytes=>Interlocked.Read(ref peakStagingBytes);
        static void Reserve(long bytes)
        {
            while(true){long before=Interlocked.Read(ref stagingBytes);if(bytes>MaximumStagingBytes-before)throw new InvalidDataException("Zstd staging-byte admission exceeded");long after=before+bytes;if(Interlocked.CompareExchange(ref stagingBytes,after,before)!=before)continue;while(true){long peak=Interlocked.Read(ref peakStagingBytes);if(after<=peak||Interlocked.CompareExchange(ref peakStagingBytes,after,peak)==peak)break;}return;}
        }
        static readonly ConcurrentStack<Decompressor> Contexts=new ConcurrentStack<Decompressor>();
        public static int IdleContextCount=>Contexts.Count;
        public static void ClearIdleContexts(){while(Contexts.TryPop(out var context))context.Dispose();}
        public readonly struct FrameInfo
        {
            public readonly int DecodedBytes;
            public readonly ulong WindowBytes;
            public FrameInfo(int bytes,ulong window){DecodedBytes=bytes;WindowBytes=window;}
        }
        public static FrameInfo Inspect(byte[] frame,int offset,int length,CancellationToken cancellation=default)
        {
            if(offset<0||length<6||offset>frame.Length-length)throw new InvalidDataException("Truncated zstd frame");
            int end=offset+length,at=offset;
            if(frame[at++]!=0x28||frame[at++]!=0xb5||frame[at++]!=0x2f||frame[at++]!=0xfd)throw new InvalidDataException("Expected one standard zstd frame");
            int descriptor=frame[at++];bool single=(descriptor&0x20)!=0;int flag=descriptor>>6;
            if((descriptor&0x1b)!=0||(descriptor&4)==0)throw new InvalidDataException("Zstd requires checksum and no dictionary/reserved fields");
            ulong window=0;
            if(!single){if(at>=end)throw new InvalidDataException("Truncated zstd window");int value=frame[at++];ulong basis=1UL<<((value>>3)+10);window=basis+(basis>>3)*(ulong)(value&7);if(window>MaximumWindow)throw new InvalidDataException("Zstd window exceeds limit");}
            int count=flag==0?1:flag==1?2:flag==2?4:8;
            if((flag==0&&!single)||at>end-count)throw new InvalidDataException("Zstd content size is required");
            ulong decoded=0;for(int i=0;i<count;i++)decoded|=(ulong)frame[at++]<<(8*i);if(flag==1)decoded+=256;
            if(decoded>BinaryHeader.MaxPayload)throw new InvalidDataException("Zstd decoded payload exceeds limit");if(single)window=decoded;
            int blocks=0;
            while(true){if((blocks++&255)==0)cancellation.ThrowIfCancellationRequested();if(blocks>65536)throw new InvalidDataException("Zstd block count exceeds limit");if(at>end-3)throw new InvalidDataException("Truncated zstd block header");uint block=(uint)(frame[at]|frame[at+1]<<8|frame[at+2]<<16);at+=3;uint kind=(block>>1)&3,size=block>>3;if(kind==3||size>128*1024)throw new InvalidDataException("Invalid zstd block");int stored=kind==1?1:(int)size;if(at>end-stored)throw new InvalidDataException("Truncated zstd block");at+=stored;if((block&1)!=0)break;}
            if(at!=end-4)throw new InvalidDataException("Zstd checksum/trailing frame mismatch");
            return new FrameInfo((int)decoded,window);
        }
        /// <summary>At most two workers, eight pending frames and 256 MiB temporary staging process-wide. Only at most two <=1 MiB-window codec contexts are pooled. Cancellation never publishes decoded bytes.</summary>
        public static async Task<byte[]> DecodeAsync(byte[] frame,bool negotiated,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();var header=BinaryHeader.ReadWire(frame);
            if(header.Flags==0)return frame;
            if(!negotiated)throw new InvalidDataException("Zstd was not negotiated");
            if(header.FourCC=="NSEG")throw new InvalidDataException("Transport segments cannot themselves be compressed");
            if(Interlocked.Increment(ref pending)>8){Interlocked.Decrement(ref pending);throw new InvalidDataException("Zstd pending-frame admission exceeded");}
            bool entered=false;long reserved=0;
            try{Reserve(frame.LongLength);reserved=frame.LongLength;await Workers.WaitAsync(cancellation).ConfigureAwait(false);entered=true;return await Task.Run(()=>{var info=Inspect(frame,BinaryHeader.Size,header.PayloadLength,cancellation);long extra=BinaryHeader.Size+(long)info.DecodedBytes+(long)info.WindowBytes+512*1024;Reserve(extra);reserved+=extra;return Decode(frame,info,cancellation);},cancellation).ConfigureAwait(false);}
            finally{if(reserved!=0)Interlocked.Add(ref stagingBytes,-reserved);if(entered)Workers.Release();Interlocked.Decrement(ref pending);}
        }
        static byte[] Decode(byte[] frame,FrameInfo info,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();var output=new byte[BinaryHeader.Size+info.DecodedBytes];Buffer.BlockCopy(frame,0,output,0,BinaryHeader.Size);output[6]=output[7]=0;Buffer.BlockCopy(BitConverter.GetBytes(info.DecodedBytes),0,output,20,4);
            if(!Contexts.TryPop(out var decoder))decoder=new Decompressor();bool valid=false;
            try{decoder.SetParameter(ZSTD_dParameter.ZSTD_d_windowLogMax,26);int actual=decoder.Unwrap(frame,BinaryHeader.Size,frame.Length-BinaryHeader.Size,output,BinaryHeader.Size,info.DecodedBytes);if(actual!=info.DecodedBytes)throw new InvalidDataException("Zstd decoded length mismatch");valid=true;}
            catch(ZstdException error){throw new InvalidDataException("Corrupt zstd resource",error);}
            finally{if(valid&&info.WindowBytes<=MaximumPooledWindow)Contexts.Push(decoder);else decoder.Dispose();}
            cancellation.ThrowIfCancellationRequested();var header=BinaryHeader.Read(output);Interlocked.Increment(ref decodedFrames);Interlocked.Add(ref wireBytesDecoded,frame.Length);Interlocked.Add(ref canonicalBytesDecoded,output.Length);if(header.Minor==0)Interlocked.Increment(ref legacyLayoutsDecoded);return output;
        }
    }
}
