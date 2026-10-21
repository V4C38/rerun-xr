#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
namespace RerunXR.Client
{
    /// Exact brief PCM layout. Frame shape is validated before sample allocation.
    public sealed class PcmTile
    {
        public const int SampleRate=48000, MaximumFrames=48000;
        public BinaryHeader Header {get;}
        public ushort Channels {get;}
        public long StartNs {get;}
        public int FrameCount {get;}
        private readonly byte[] frame;
        public long ResidentBytes => frame.LongLength+256;
        public PcmTile(byte[] frame)
        {
            using var reader=PayloadReader.Open(frame,"PCM ",18,out var header);Header=header;
            if(header.Minor!=1 || header.PayloadLength>16+MaximumFrames*4)throw new InvalidDataException("PCM requires negotiated minor1 and at most one second");
            if(reader.ReadUInt32()!=SampleRate)throw new InvalidDataException("PCM sample rate must be48000");
            Channels=reader.ReadUInt16();if(Channels<1||Channels>2||reader.ReadUInt16()!=0)throw new InvalidDataException("Invalid PCM channels or reserved bytes");
            StartNs=reader.ReadInt64();long bytes=(long)header.PayloadLength-16;
            if(bytes%(2*Channels)!=0)throw new InvalidDataException("Incomplete interleaved PCM frame");
            FrameCount=(int)(bytes/(2*Channels));
            long duration=((long)FrameCount*1000000000+SampleRate-1)/SampleRate;
            if(FrameCount<1||FrameCount>MaximumFrames||StartNs==long.MinValue||StartNs>long.MaxValue-duration)throw new InvalidDataException("Invalid PCM frame count or temporal range");
            this.frame=frame; // Shared immutable resource bytes; no decoded sample-array copy.
        }
        public float Sample(int frame,int stereoChannel)
        {
            if(frame<0||frame>=FrameCount||stereoChannel<0||stereoChannel>1)return 0;
            int offset=BinaryHeader.Size+16+2*(frame*Channels+(Channels==1?0:stereoChannel));
            return unchecked((short)(this.frame[offset]|this.frame[offset+1]<<8))/32768f;
        }
    }
    public readonly struct PcmChunk
    {
        public readonly int FirstFrame;
        public readonly PcmTile Tile;
        public PcmChunk(int chunkIndex,long sourceOrigin,PcmTile tile)
        {
            if(chunkIndex<0||chunkIndex>=3600)throw new InvalidDataException("Audio chunk index exceeds one-hour bound");
            long delta=(long)chunkIndex*1000000000;
            if(sourceOrigin==long.MinValue||sourceOrigin>long.MaxValue-delta||tile.StartNs!=sourceOrigin+delta)throw new InvalidDataException("PCM chunk origin differs from source");
            FirstFrame=checked(chunkIndex*PcmTile.SampleRate);Tile=tile;
        }
    }
    /// Immutable main-thread publication; audio callbacks only read its bounded references.
    public sealed class PcmVoiceProgram
    {
        public const int MaximumFrames=PcmTile.SampleRate*3600;
        public readonly ulong Epoch;
        public readonly int TotalFrames,TargetFrame;
        public readonly bool PlayingOneX;
        public readonly float Volume;
        public readonly long AnchorTicks;
        internal readonly PcmChunk[] Chunks;
        public int ChunkCount=>Chunks.Length;
        public PcmVoiceProgram(ulong epoch,int totalFrames,int targetFrame,bool playingOneX,float volume,long anchorTicks,PcmChunk[] chunks)
        {
            if(epoch==0||totalFrames<1||totalFrames>MaximumFrames||targetFrame<0||targetFrame>totalFrames||float.IsNaN(volume)||float.IsInfinity(volume)||volume<0||volume>1||chunks==null||chunks.Length>3)throw new InvalidDataException("Invalid bounded audio program");
            Chunks=new PcmChunk[chunks.Length];
            for(int i=0;i<chunks.Length;i++)
            {
                var chunk=chunks[i];if(chunk.Tile==null||chunk.FirstFrame>=totalFrames||chunk.FirstFrame+chunk.Tile.FrameCount>totalFrames||i>0&&chunks[i-1].FirstFrame+chunks[i-1].Tile.FrameCount>chunk.FirstFrame)throw new InvalidDataException("Unordered or oversized PCM chunks");
                Chunks[i]=chunk;
            }
            Epoch=epoch;TotalFrames=totalFrames;TargetFrame=targetFrame;PlayingOneX=playingOneX;Volume=volume;AnchorTicks=anchorTicks;
        }
    }
    /// Lock-free streaming voice. Fill/FillAt allocate nothing and never call a Unity API.
    public sealed class PcmPlaybackVoice
    {
        private PcmVoiceProgram? program;
        private ulong epoch;
        private long cursor,underrunFrames,writtenFrames,resetSerial,seenReset;
        private float gain;
        private bool wasAudible;
        public long CursorFrame=>Interlocked.Read(ref cursor);
        public long UnderrunFrames=>Interlocked.Read(ref underrunFrames);
        public long WrittenFrames=>Interlocked.Read(ref writtenFrames);
        public void ResetOnNextFill()=>Interlocked.Increment(ref resetSerial);
        public void Publish(PcmVoiceProgram? next)=>Interlocked.Exchange(ref program,next);
        public void Fill(float[] output)=>FillAt(output,Stopwatch.GetTimestamp());
        public void FillAt(float[] output,long nowTicks)
        {
            var state=Volatile.Read(ref program);double elapsed=state==null?0:Math.Max(0,(nowTicks-state.AnchorTicks)/(double)Stopwatch.Frequency);
            if(state==null||!state.PlayingOneX||elapsed>.5||output.Length%2!=0)
            {Array.Clear(output,0,output.Length);gain=0;wasAudible=false;return;}
            long expected=Math.Min(state.TotalFrames,state.TargetFrame+(long)(elapsed*PcmTile.SampleRate));long frame=Interlocked.Read(ref cursor);
            long reset=Volatile.Read(ref resetSerial);
            if(!wasAudible||reset!=seenReset||epoch!=state.Epoch||Math.Abs(frame-expected)>4800){frame=expected;gain=0;epoch=state.Epoch;}
            seenReset=reset;wasAudible=true;long missing=0;
            for(int i=0;i<output.Length;i+=2)
            {
                gain=gain<state.Volume?Math.Min(state.Volume,gain+1f/240):Math.Max(state.Volume,gain-1f/240);
                float left=0,right=0;bool found=false;
                if(frame<state.TotalFrames)
                    for(int j=0;j<state.Chunks.Length;j++)
                    {var chunk=state.Chunks[j];long local=frame-chunk.FirstFrame;if(local>=0&&local<chunk.Tile.FrameCount){left=chunk.Tile.Sample((int)local,0);right=chunk.Tile.Sample((int)local,1);found=true;break;}}
                if(!found){gain=0;if(frame<state.TotalFrames)missing++;}
                output[i]=gain*left;output[i+1]=gain*right;frame++;
            }
            Interlocked.Exchange(ref cursor,frame);Interlocked.Add(ref underrunFrames,missing);Interlocked.Add(ref writtenFrames,output.Length/2);
        }
    }
}
