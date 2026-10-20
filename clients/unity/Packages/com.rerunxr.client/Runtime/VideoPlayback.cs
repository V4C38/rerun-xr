#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client
{
    /// <summary>Decoder generation metadata. PTS values retain source ticks.</summary>
    public sealed class VideoStreamConfiguration
    {
        public uint StreamId { get; private set; }
        public uint EntityIdx { get; private set; }
        public uint ViewId { get; private set; }
        public VideoCodec Codec { get; private set; }
        public int Width { get; private set; }
        public int Height { get; private set; }
        public ulong Timescale { get; private set; }
        public long PtsOrigin { get; private set; }
        public long TargetPts { get; internal set; }
        public byte[] Csd0 { get; private set; } = Array.Empty<byte>();
        public byte[] Csd1 { get; private set; } = Array.Empty<byte>();
        public string ColorMatrix { get; private set; } = "unspecified";
        public bool? FullRange { get; private set; }
        public bool MetadataKnown => ColorMatrix != "unspecified" && FullRange.HasValue;
        public PresentationKey Key => new PresentationKey(ViewId, EntityIdx);
        internal static long Signed(JToken? token)
        {
            if(token?.Type!=JTokenType.Integer || !long.TryParse(token.ToString(Formatting.None),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var value)) throw new InvalidDataException("Invalid video signed integer");
            return value;
        }
        internal static uint UInt(JToken? token)
        {
            var value=StrictJson.Unsigned64(token);
            if(value>uint.MaxValue)throw new InvalidDataException("Invalid video uint32");
            return (uint)value;
        }
        static byte[] Bytes(JToken? token)
        {
            if(token==null)return Array.Empty<byte>();
            if(token.Type==JTokenType.String)
            {
                if(token.ToString().Length>1_333_336)throw new InvalidDataException("Video codec config exceeds limit");
                try{return Convert.FromBase64String(token.ToString());}catch(FormatException error){throw new InvalidDataException("Invalid video codec config",error);}
            }
            if(!(token is JArray array) || array.Count>1_000_000)throw new InvalidDataException("Invalid video codec config");
            var bytes=new byte[array.Count];
            for(var i=0;i<bytes.Length;i++){var value=UInt(array[i]);if(value>255)throw new InvalidDataException("Invalid codec config byte");bytes[i]=(byte)value;}
            return bytes;
        }
        public static VideoStreamConfiguration Read(JObject message)
        {
            if(message["codec"]?.Type!=JTokenType.String || (message["color_matrix"]!=null&&message["color_matrix"]!.Type!=JTokenType.String))throw new InvalidDataException("Invalid video codec/color metadata");
            var codec=(string?)message["codec"];
            var result=new VideoStreamConfiguration {
                StreamId=UInt(message["stream_id"]), EntityIdx=UInt(message["entity_idx"]), ViewId=UInt(message["view_id"]),
                Codec=codec=="h264"?VideoCodec.H264:codec=="h265"?VideoCodec.H265:codec=="av1"?VideoCodec.Av1:codec=="vp8"?VideoCodec.Vp8:codec=="vp9"?VideoCodec.Vp9:throw new InvalidDataException("Invalid video codec"),
                Timescale=StrictJson.Unsigned64(message["timescale"]), PtsOrigin=Signed(message["pts_origin"]),TargetPts=Signed(message["target_pts"]),
                Csd0=Bytes(message["csd0"]),Csd1=Bytes(message["csd1"]),ColorMatrix=(string?)message["color_matrix"]??"unspecified"
            };
            var width=UInt(message["width"]);var height=UInt(message["height"]);
            if(result.StreamId==0 || width==0 || height==0 || width>16384 || height>16384 || (ulong)width*height>16_777_216 || result.Csd0.Length+result.Csd1.Length>1_000_000)throw new InvalidDataException("Invalid video dimensions/configuration");
            if(result.ColorMatrix!="bt601"&&result.ColorMatrix!="bt709"&&result.ColorMatrix!="unspecified")throw new InvalidDataException("Invalid video color matrix");
            var range=message["full_range"];
            if(range!=null && range.Type!=JTokenType.Null){if(range.Type!=JTokenType.Boolean)throw new InvalidDataException("Invalid video color range");result.FullRange=(bool)range;}
            if(result.Timescale>1_000_000_000_000UL)throw new InvalidDataException("Video timescale exceeds limit");
            result.Width=(int)width;result.Height=(int)height;
            _=result.DecoderMicroseconds(result.TargetPts);
            return result;
        }
        /// <summary>Convert a relative source tick delta, without rounding the epoch to float.
        /// Sequence timelines use one decoder microsecond per tick without implying a frame rate.</summary>
        public long DecoderMicroseconds(long pts)
        {
            try{return checked((long)(((BigInteger)pts-PtsOrigin)*1_000_000/(Timescale==0?1_000_000:Timescale)));}
            catch(OverflowException error){throw new InvalidDataException("Video decoder timestamp overflow",error);}
        }
    }

    /// <summary>Bounded generation-aware input queues. A decoder releases credit only
    /// after it consumes an encoded sample, never merely on receipt or rendering.</summary>
    public sealed class VideoPlayback
    {
        public const int WindowBytes=8*1024*1024, WindowSamples=32;
        sealed class Stream
        {
            public readonly VideoStreamConfiguration Config;
            public readonly Queue<VideoSample> Pending=new Queue<VideoSample>();
            public readonly Dictionary<ulong,int> Outstanding=new Dictionary<ulong,int>();
            public readonly HashSet<ulong> Taken=new HashSet<ulong>();
            public int Bytes;
            public uint LastOrdinal;
            public bool First=true,Ended;
            public Stream(VideoStreamConfiguration config){Config=config;}
        }
        readonly Dictionary<uint,Stream> streams=new Dictionary<uint,Stream>();
        readonly HashSet<uint> used=new HashSet<uint>();
        public IEnumerable<VideoStreamConfiguration> Configurations => streams.Values.Select(s=>s.Config);
        public int Count=>streams.Count;
        public int InputBytes=>streams.Values.Sum(stream=>stream.Bytes);
        public int InputSamples=>streams.Values.Sum(stream=>stream.Outstanding.Count);
        public int PendingSamples=>streams.Values.Sum(stream=>stream.Pending.Count);
        public VideoStreamConfiguration? Get(uint id)=>streams.TryGetValue(id,out var stream)?stream.Config:null;
        public uint? Configure(VideoStreamConfiguration config,int maxStreams)
        {
            if(used.Contains(config.StreamId))throw new InvalidDataException("Video stream id reused");
            var previous=streams.Values.FirstOrDefault(s=>s.Config.EntityIdx==config.EntityIdx);
            if(previous==null&&streams.Count>=maxStreams)throw new InvalidDataException("Negotiated video stream limit exceeded");
            if(used.Count>=1_000_000)throw new InvalidDataException("Video generation limit exceeded");
            if(previous!=null)streams.Remove(previous.Config.StreamId);
            used.Add(config.StreamId);streams.Add(config.StreamId,new Stream(config));
            return previous?.Config.StreamId;
        }
        public bool Stop(uint id)=>streams.Remove(id);
        public void StopAll(){streams.Clear();}
        public bool Receive(VideoSample sample)
        {
            if(!streams.TryGetValue(sample.StreamId,out var stream)){if(used.Contains(sample.StreamId))return false;throw new InvalidDataException("Video sample arrived before stream configuration");}
            var size=40+sample.Data.Length;
            if(stream.Ended || sample.Codec!=stream.Config.Codec || sample.Header.EntityIndex!=stream.Config.EntityIdx || (stream.First&&!sample.Keyframe))throw new InvalidDataException("Invalid video generation/sample");
            if((sample.Header.BlobId>>32)!=sample.StreamId || (sample.Header.BlobId&uint.MaxValue)!=(ulong)stream.LastOrdinal+1 || stream.Outstanding.ContainsKey(sample.Header.BlobId))throw new InvalidDataException("Invalid video sample identity");
            if(stream.Outstanding.Count>=WindowSamples || size>WindowBytes-stream.Bytes)throw new InvalidDataException("Video input credit exceeded");
            stream.Pending.Enqueue(sample);stream.Outstanding.Add(sample.Header.BlobId,size);stream.Bytes+=size;stream.First=false;stream.LastOrdinal=(uint)(sample.Header.BlobId&uint.MaxValue);
            return true;
        }
        public bool TryPeek(uint id,out VideoSample? sample)
        {
            sample=null;if(!streams.TryGetValue(id,out var stream)||stream.Pending.Count==0)return false;
            sample=stream.Pending.Peek();return true;
        }
        public bool TryTake(uint id,out VideoSample? sample)
        {
            sample=null;if(!streams.TryGetValue(id,out var stream)||stream.Pending.Count==0)return false;
            sample=stream.Pending.Dequeue();stream.Taken.Add(sample.Header.BlobId);return true;
        }
        public bool Acknowledge(uint id,ulong sampleId)
        {
            if(!streams.TryGetValue(id,out var stream))return false;
            if(!stream.Taken.Remove(sampleId))return false;
            var size=stream.Outstanding[sampleId];stream.Outstanding.Remove(sampleId);stream.Bytes-=size;return true;
        }
        public bool End(uint id){if(!streams.TryGetValue(id,out var stream)||stream.Ended)return false;stream.Ended=true;return true;}
        public bool IsEnded(uint id)=>streams.TryGetValue(id,out var stream)&&stream.Ended;
        public bool IsDrained(uint id)=>!streams.TryGetValue(id,out var stream)||stream.Pending.Count==0;
        public void SetTarget(uint id,long target){if(streams.TryGetValue(id,out var stream)){_=stream.Config.DecoderMicroseconds(target);stream.Config.TargetPts=target;}}
    }
}
