#nullable enable
using System;
using System.Diagnostics;

namespace RerunXR.Client
{
    public enum ReplayStage { Input, PointerHit, WireFrame, InflateStart, InflateEnd, ReceiveStart, ReceiveEnd, ResourceRequest, ImageDemand, ImageReceived, Dispatch, CommandComplete, Cancelled, Failed, Scene, Blob, DecodeQueued, DecodeStart, DecodeEnd, DecodeDiscarded, Upload, UploadDeferred, Presented, FrameSubmitted, LocalPrepareStart, LocalPrepareEnd, Reconstruction, Validation, ResourceRead, GpuStage, Coalesced, Materialization, MetadataValidation }
    /// <summary>Bounded, opt-in stage observations. Numeric identities only; never payloads or credentials.</summary>
    public static class ReplayTrace
    {
        public const int Capacity = 8192;
        public readonly struct Event
        {
            public readonly long Sequence, Ticks, Source, Query, Request, Cursor;
            public readonly ulong Resource;
            public readonly ReplayStage Stage;
            public readonly long Value;
            public Event(long sequence, ReplayStage stage, long source, long query, long request, long cursor, ulong resource, long value)
            { Sequence=sequence;Ticks=Stopwatch.GetTimestamp();Stage=stage;Source=source;Query=query;Request=request;Cursor=cursor;Resource=resource;Value=value; }
        }
        public readonly struct Scope : IDisposable
        {
            readonly long started;
            readonly ReplayStage stage;
            readonly long source,query,request;
            public Scope(ReplayStage stage,long source,long query,long request=0){this.stage=stage;this.source=source;this.query=query;this.request=request;started=Enabled?Stopwatch.GetTimestamp():0;}
            public void Dispose(){if(started!=0)Record(stage,source,query,request,value:Stopwatch.GetTimestamp()-started);}
        }
        static readonly object gate = new object();
        static Event[]? events;
        static long sequence;
        public static bool Enabled { get; private set; }
        public static long Frequency => Stopwatch.Frequency;
        public static long Dropped { get { lock(gate) return Math.Max(0, sequence-Capacity); } }
        public static void Enable(bool enabled)
        { lock(gate) { Enabled=enabled;events=enabled?new Event[Capacity]:null;sequence=0; } }
        public static void Record(ReplayStage stage, long source=0, long query=0, long request=0, long cursor=0, ulong resource=0, long value=0)
        {
            if(!Enabled)return;
            lock(gate) { if(events==null)return;long id=sequence++;events[id%Capacity]=new Event(id,stage,source,query,request,cursor,resource,value); }
        }
        public static Event[] Snapshot()
        {
            lock(gate) {
                if(events==null)return Array.Empty<Event>();
                int count=(int)Math.Min(sequence,Capacity);var result=new Event[count];long start=sequence-count;
                for(int i=0;i<count;i++)result[i]=events[(start+i)%Capacity];return result;
            }
        }
    }
}
