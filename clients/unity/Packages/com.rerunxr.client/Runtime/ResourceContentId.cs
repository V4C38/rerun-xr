#nullable enable
using System;
using System.Buffers.Binary;
using System.Threading;
namespace RerunXR.Client
{
    /// <summary>Canonical wire identity: first little-endian u64 of BLAKE3(FourCC || payload).
    /// Header ownership and minor are deliberately outside the immutable content identity.</summary>
    public static class ResourceContentId
    {
        static readonly uint[] Iv={0x6A09E667,0xBB67AE85,0x3C6EF372,0xA54FF53A,0x510E527F,0x9B05688C,0x1F83D9AB,0x5BE0CD19};
        static readonly int[] Permutation={2,6,3,10,7,0,4,13,1,11,12,5,9,14,15,8};
        const uint Start=1,End=2,Parent=4,Root=8;
        public static bool Matches(byte[] frame)=>BinaryHeader.Read(frame).BlobId==Compute(frame);
        public static ulong Compute(byte[] frame,CancellationToken cancellation=default)
        {
            cancellation.ThrowIfCancellationRequested();var header=BinaryHeader.Read(frame);
            var total=checked(header.PayloadLength+4);var chunks=(total+1023)/1024;
            Span<uint> stack=stackalloc uint[54*8];int height=0;
            Span<uint> cv=stackalloc uint[8];Span<uint> words=stackalloc uint[16];Span<uint> compressed=stackalloc uint[16];
            for(int chunk=0;chunk<chunks-1;chunk++)
            {
                cancellation.ThrowIfCancellationRequested();ChunkOutput(frame,chunk*1024,1024,(ulong)chunk,cv,words,out var size,out var flags);
                Compress(cv,words,(ulong)chunk,size,flags,compressed);compressed.Slice(0,8).CopyTo(cv);
                var count=chunk+1;
                while((count&1)==0)
                {
                    stack.Slice((--height)*8,8).CopyTo(words);cv.CopyTo(words.Slice(8,8));
                    Compress(Iv,words,0,64,Parent,compressed);compressed.Slice(0,8).CopyTo(cv);count>>=1;
                }
                cv.CopyTo(stack.Slice(height++*8,8));
            }
            cancellation.ThrowIfCancellationRequested();var last=chunks-1;ChunkOutput(frame,last*1024,total-last*1024,(ulong)last,cv,words,out var blockLength,out var outputFlags);
            var counter=(ulong)last;
            while(height>0)
            {
                Compress(cv,words,counter,blockLength,outputFlags,compressed);
                stack.Slice((--height)*8,8).CopyTo(words);compressed.Slice(0,8).CopyTo(words.Slice(8,8));
                Iv.AsSpan().CopyTo(cv);counter=0;blockLength=64;outputFlags=Parent;
            }
            Compress(cv,words,0,blockLength,outputFlags|Root,compressed);
            return compressed[0]|((ulong)compressed[1]<<32);
        }
        static void ChunkOutput(byte[] frame,int start,int length,ulong counter,Span<uint> cv,Span<uint> words,out uint finalLength,out uint flags)
        {
            Iv.AsSpan().CopyTo(cv);Span<uint> compressed=stackalloc uint[16];var before=(length-1)/64;
            for(int block=0;block<before;block++)
            {
                ReadBlock(frame,start+block*64,64,words);Compress(cv,words,counter,64,block==0?Start:0,compressed);compressed.Slice(0,8).CopyTo(cv);
            }
            var remaining=length-before*64;ReadBlock(frame,start+before*64,remaining,words);finalLength=(uint)remaining;flags=End|(before==0?Start:0);
        }
        static void ReadBlock(byte[] frame,int start,int length,Span<uint> words)
        {
            words.Clear();
            // Only the first block crosses the header/payload gap. The rest is
            // contiguous payload, so assemble complete words with bounded reads
            // rather than branching and shifting for every payload byte.
            int word=0,offset=BinaryHeader.Size+start-4;
            if(start==0){words[word++]=BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(0,4));offset=BinaryHeader.Size;length-=4;}
            while(length>=4){words[word++]=BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(offset,4));offset+=4;length-=4;}
            for(int tail=0;tail<length;tail++)words[word]|=(uint)frame[offset+tail]<<(tail*8);
        }
        static uint Rotate(uint value,int bits)=>(value>>bits)|(value<<(32-bits));
        static void G(Span<uint> v,int a,int b,int c,int d,uint x,uint y)
        {
            unchecked {v[a]+=v[b]+x;v[d]=Rotate(v[d]^v[a],16);v[c]+=v[d];v[b]=Rotate(v[b]^v[c],12);v[a]+=v[b]+y;v[d]=Rotate(v[d]^v[a],8);v[c]+=v[d];v[b]=Rotate(v[b]^v[c],7);}
        }
        static void Compress(ReadOnlySpan<uint> cv,ReadOnlySpan<uint> block,ulong counter,uint length,uint flags,Span<uint> output)
        {
            Span<uint> v=stackalloc uint[16];Span<uint> m=stackalloc uint[16];Span<uint> next=stackalloc uint[16];cv.CopyTo(v);Iv.AsSpan(0,4).CopyTo(v.Slice(8));v[12]=(uint)counter;v[13]=(uint)(counter>>32);v[14]=length;v[15]=flags;block.CopyTo(m);
            for(int round=0;round<7;round++)
            {
                G(v,0,4,8,12,m[0],m[1]);G(v,1,5,9,13,m[2],m[3]);G(v,2,6,10,14,m[4],m[5]);G(v,3,7,11,15,m[6],m[7]);
                G(v,0,5,10,15,m[8],m[9]);G(v,1,6,11,12,m[10],m[11]);G(v,2,7,8,13,m[12],m[13]);G(v,3,4,9,14,m[14],m[15]);
                if(round!=6){for(int i=0;i<16;i++)next[i]=m[Permutation[i]];next.CopyTo(m);}
            }
            for(int i=0;i<8;i++){output[i]=v[i]^v[i+8];output[i+8]=v[i+8]^cv[i];}
        }
    }
}
