#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client
{
    public readonly struct AudioWaveBucket
    {
        public readonly long First,End;public readonly float Min,Max;
        public AudioWaveBucket(long first,long end,float min,float max){First=first;End=end;Min=min;Max=max;}
    }
    public readonly struct AudioChunkDescriptor
    {
        public readonly ulong BlobId;public readonly int Index,Frames;
        public AudioChunkDescriptor(ulong blob,int index,int frames){BlobId=blob;Index=index;Frames=frames;}
    }
    /// <summary>Atomic source metadata; original row time is separate from derived clip extent.</summary>
    public sealed class RecordedAudio
    {
        public PresentationKey Key{get;}public ulong Epoch{get;}public string Identity{get;}public string SourceRowId{get;}
        public long StartNs{get;}public long EndNs{get;}public long SourceFrames{get;}public int SourceRate{get;}public int SourceChannels{get;}public int OutputFrames{get;}
        public ulong NonfiniteSamples{get;}public ulong SkippedPackets{get;}
        public float Volume{get;}public string Codec{get;}public string MediaType{get;}public long WindowFirst{get;}public long WindowEnd{get;}
        public ulong WaveformBlobId{get;}public int WaveformCount{get;}public AudioWaveBucket[] Waveform{get;private set;}=Array.Empty<AudioWaveBucket>();public AudioChunkDescriptor[] Chunks{get;}
        internal static long Long(JToken? token){if(token?.Type!=JTokenType.Integer||!long.TryParse(token.ToString(),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var n))throw new InvalidDataException("Expected exact audio i64");return n;}
        internal static float Number(JToken? token){if(token==null||(token.Type!=JTokenType.Integer&&token.Type!=JTokenType.Float)||!double.TryParse(Convert.ToString(((JValue)token).Value,CultureInfo.InvariantCulture),NumberStyles.Float,CultureInfo.InvariantCulture,out var n)||double.IsNaN(n)||double.IsInfinity(n)||Math.Abs(n)>float.MaxValue)throw new InvalidDataException("Expected finite audio number");return(float)n;}
        static string Text(JToken? token,int bound){if(token?.Type!=JTokenType.String)throw new InvalidDataException("Expected audio text");var s=token.Value<string>()??throw new InvalidDataException("Missing audio text");if(Encoding.UTF8.GetByteCount(s)>bound)throw new InvalidDataException("Audio text bound exceeded");return s;}
        public RecordedAudio(uint view,uint entity,JObject value)
        {
            Key=new PresentationKey(view,entity);Epoch=StrictJson.Unsigned64(value["epoch"]);if(Epoch==0||Long(value["version"])!=1)throw new InvalidDataException("Invalid audio epoch/version");
            Identity=Text(value["source_identity"],8192);SourceRowId=Text(value["source_row_id"],64);Codec=Text(value["codec"],128);MediaType=Text(value["media_type"],128);
            StartNs=Long(value["source_start"]);EndNs=Long(value["source_end"]);SourceFrames=Long(value["source_frames"]);long rate=Long(value["source_rate"]),channels=Long(value["source_channels"]),frames=Long(value["output_frames"]);
            if(rate<1||rate>384000||channels<1||channels>32||SourceFrames<1||SourceFrames>rate*3600||frames<1||frames>PcmVoiceProgram.MaximumFrames||StartNs==long.MinValue)throw new InvalidDataException("Audio source/output bounds exceeded");
            NonfiniteSamples=value["nonfinite_samples"]==null?0:StrictJson.Unsigned64(value["nonfinite_samples"]);SkippedPackets=value["skipped_packets"]==null?0:StrictJson.Unsigned64(value["skipped_packets"]);if(SkippedPackets>4096||NonfiniteSamples>(ulong)SourceFrames*((ulong)channels+2))throw new InvalidDataException("Audio sanitation counts exceed source bounds");
            SourceRate=(int)rate;SourceChannels=(int)channels;OutputFrames=(int)frames;
            long duration=(SourceFrames*1000000000+rate-1)/rate;
            if(StartNs>long.MaxValue-duration||EndNs!=StartNs+duration||frames!=(SourceFrames*48000+rate-1)/rate)throw new InvalidDataException("Audio derived extent differs from source frames");
            Volume=Number(value["volume"]);if(Volume<0||Volume>1)throw new InvalidDataException("Audio volume must be0..1");
            if(!(value["window"] is JArray window)||window.Count!=2)throw new InvalidDataException("Invalid waveform window");WindowFirst=Long(window[0]);WindowEnd=Long(window[1]);
            long bucketCount=Long(value["waveform_count"]);WaveformBlobId=StrictJson.Unsigned64(value["waveform_blob_id"]);
            if(WindowFirst<0||WindowFirst>=WindowEnd||WindowEnd>SourceFrames||bucketCount<1||bucketCount>640||bucketCount>WindowEnd-WindowFirst||WaveformBlobId==0||(string?)value["waveform_time_basis"]!="original_source_sample_frames")throw new InvalidDataException("Invalid waveform resource/window");WaveformCount=(int)bucketCount;
            if(!(value["chunks"] is JArray chunks)||chunks.Count<1||chunks.Count>3)throw new InvalidDataException("Audio chunk bound exceeded");Chunks=new AudioChunkDescriptor[chunks.Count];int previous=-1;var blobs=new HashSet<ulong>();
            for(int i=0;i<chunks.Count;i++){var c=chunks[i];long index=Long(c["index"]),n=Long(c["frames"]);ulong blob=StrictJson.Unsigned64(c["blob_id"]);if(blob==0||blob==WaveformBlobId||!blobs.Add(blob)||i>0&&index!=previous+1||index<0||index>=3600||index<=previous||index*48000>=frames||n!=Math.Min(48000,frames-index*48000))throw new InvalidDataException("Invalid audio chunk descriptor");Chunks[i]=new AudioChunkDescriptor(blob,(int)index,(int)n);previous=(int)index;}
        }
        public void ValidateWaveform(SeriesTile tile)
        {
            if(tile.Header.Minor!=1||tile.Header.BlobId!=WaveformBlobId||tile.ViewId!=Key.ViewId||tile.Series.Length!=1)throw new InvalidDataException("Waveform resource differs from view/source");var s=tile.Series[0];
            if(s.SeriesIndex!=Key.EntityIndex||s.Times.Length!=WaveformCount||s.Values!=null||s.BandLow!=null||s.Breaks!=null||s.Times[0]!=WindowFirst||s.Times[^1]>=WindowEnd)throw new InvalidDataException("Invalid original-frame waveform");
            for(int i=0;i<s.Times.Length;i++){long end=i+1<s.Times.Length?s.Times[i+1]:WindowEnd;if(s.Times[i]<WindowFirst||s.Times[i]>=end||end>WindowEnd)throw new InvalidDataException("Invalid waveform frame coverage");}
        }
        public RecordedAudio WithWaveform(SeriesTile tile,RecordedAudio? previous=null)
        {
            ValidateWaveform(tile);var result=(RecordedAudio)MemberwiseClone();
            if(previous!=null&&previous.Key.Equals(Key)&&previous.WaveformBlobId==WaveformBlobId&&previous.WindowFirst==WindowFirst&&previous.WindowEnd==WindowEnd&&previous.Waveform.Length==WaveformCount){result.Waveform=previous.Waveform;return result;}
            var s=tile.Series[0];var buckets=new AudioWaveBucket[WaveformCount];for(int i=0;i<buckets.Length;i++)buckets[i]=new AudioWaveBucket(s.Times[i],i+1<buckets.Length?s.Times[i+1]:WindowEnd,s.Min[i],s.Max[i]);result.Waveform=buckets;return result;
        }
        public int FrameAt(long time){if(time<=StartNs)return 0;if(time>=EndNs)return OutputFrames;return(int)Math.Min(OutputFrames,(time-StartNs)*48000/1000000000);}
    }
    public sealed class AudioTarget
    {
        public PresentationKey Key{get;}public ulong Epoch{get;}public ulong Sequence{get;}public long Time{get;}public bool PlayingOneX{get;}
        public AudioTarget(JObject value)
        {
            ulong view=StrictJson.Unsigned64(value["view_id"]),source=StrictJson.Unsigned64(value["entity_idx"]);if(view>uint.MaxValue||source>uint.MaxValue)throw new InvalidDataException("Audio target identity overflow");Key=new PresentationKey((uint)view,(uint)source);
            Epoch=StrictJson.Unsigned64(value["epoch"]);Sequence=StrictJson.Unsigned64(value["seq"]);Time=RecordedAudio.Long(value["t"]);float speed=RecordedAudio.Number(value["speed"]);
            if(Epoch==0||Sequence==0||Time==long.MinValue||value["playing"]?.Type!=JTokenType.Boolean||speed<0||speed>64)throw new InvalidDataException("Invalid audio target");PlayingOneX=value["playing"]!.Value<bool>()&&speed==1;
        }
    }
    /// Decoded duration extends UI playback only; native clock inventory and RowIds stay untouched.
    public sealed class AudioExtent
    {
        public string Timeline{get;}public long Start{get;}public long End{get;}public long NativeStart{get;}public long NativeEnd{get;}
        public AudioExtent(JObject value)
        {
            if(value["timeline"]?.Type!=JTokenType.String||((string)value["timeline"]!).Length>256||(string?)value["source"]!="derived_audio")throw new InvalidDataException("Invalid derived audio extent provenance");Timeline=(string)value["timeline"]!;
            if(!(value["range"] is JArray range)||range.Count!=2||!(value["native_range"] is JArray native)||native.Count!=2)throw new InvalidDataException("Invalid audio navigation range");
            Start=RecordedAudio.Long(range[0]);End=RecordedAudio.Long(range[1]);NativeStart=RecordedAudio.Long(native[0]);NativeEnd=RecordedAudio.Long(native[1]);
            if(Start==long.MinValue||Start!=NativeStart||NativeStart>NativeEnd||End<NativeEnd||End-NativeEnd<0||End-NativeEnd>3600000000000L)throw new InvalidDataException("Invalid derived audio duration");
        }
    }
    /// Source epochs and target sequences publish only a completely validated immutable program.
    public sealed class AudioVoiceController
    {
        public PcmPlaybackVoice Voice{get;}=new PcmPlaybackVoice();public RecordedAudio? Source{get;private set;}
        AudioTarget? target;ulong sequence,awaitEpoch;long targetAnchorTicks;PcmChunk[]? chunks;float userVolume=1;bool muted;
        public bool Ready=>Source!=null&&chunks!=null;
        public void Apply(RecordedAudio source,Func<ulong,PcmTile?> resolve)
        {
            var next=new PcmChunk[source.Chunks.Length];for(int i=0;i<next.Length;i++){var descriptor=source.Chunks[i];var tile=resolve(descriptor.BlobId);if(tile==null){if(Source==null||Source.Epoch!=source.Epoch||!Source.Key.Equals(source.Key))Clear();return;}if(tile.FrameCount!=descriptor.Frames)throw new InvalidDataException("PCM resource frame count differs from descriptor");next[i]=new PcmChunk(descriptor.Index,source.StartNs,tile);}
            if(Source==null||Source.Epoch!=source.Epoch||!Source.Key.Equals(source.Key)){Voice.Publish(null);target=null;sequence=0;awaitEpoch=0;}
            Source=source;chunks=next;
        }
        public bool ApplyTarget(AudioTarget next,long nowTicks)
        {
            if(next.Epoch==awaitEpoch||Source==null||next.Epoch!=Source.Epoch||!next.Key.Equals(Source.Key)||next.Sequence<=sequence)return false;
            // Repeated source cursors must not replay the first100ms or renew a frozen clock.
            // A changed cursor or explicit playback transition establishes the next real anchor.
            bool sameAnchor=target!=null&&target.Time==next.Time&&target.PlayingOneX==next.PlayingOneX;
            target=next;sequence=next.Sequence;if(!sameAnchor)targetAnchorTicks=nowTicks;Publish(targetAnchorTicks);return true;
        }
        public void SetGain(float volume,bool mute,long nowTicks){if(float.IsNaN(volume)||float.IsInfinity(volume)||volume<0||volume>1)throw new ArgumentException("Audio gain must be0..1");userVolume=volume;muted=mute;Publish(targetAnchorTicks);}
        void Publish(long nowTicks)
        {
            if(Source==null||chunks==null||target==null){Voice.Publish(null);return;}
            Voice.Publish(new PcmVoiceProgram(Source.Epoch,Source.OutputFrames,Source.FrameAt(target.Time),target.PlayingOneX&&target.Time>=Source.StartNs&&target.Time<Source.EndNs,muted?0:Source.Volume*userVolume,nowTicks,chunks));
        }
        public void MuteImmediately(){Voice.Publish(null);target=null;}
        public void SuspendForSeek(){awaitEpoch=Source?.Epoch??0;MuteImmediately();}
        public void Clear(){MuteImmediately();Source=null;chunks=null;awaitEpoch=sequence=0;}
    }
}
