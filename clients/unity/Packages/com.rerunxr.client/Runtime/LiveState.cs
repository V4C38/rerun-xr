#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client
{
    public enum LiveSourcePhase { Connecting, Streaming, Reconnecting, Closed, Failed, ResyncRequired }
    public sealed class LiveSourceFacts
    {
        public string SourceId { get; }
        public ulong Revision { get; }
        public LiveSourcePhase Phase { get; }
        public string? Reason { get; }
        public bool TransportReady { get; }
        public bool? UpstreamHistoryComplete { get; }
        LiveSourceFacts(string id, ulong revision, LiveSourcePhase phase, string? reason, bool ready, bool? complete)
        { SourceId=id; Revision=revision; Phase=phase; Reason=reason; TransportReady=ready; UpstreamHistoryComplete=complete; }
        public static LiveSourceFacts Read(JObject message)
        {
            var id=LiveWire.Text(message["source_id"],512); var revision=LiveWire.UInt(message["revision"]);
            var phase=(string?)message["state"] switch {
                "connecting"=>LiveSourcePhase.Connecting,"streaming"=>LiveSourcePhase.Streaming,
                "reconnecting"=>LiveSourcePhase.Reconnecting,"closed"=>LiveSourcePhase.Closed,
                "failed"=>LiveSourcePhase.Failed,"resync_required"=>LiveSourcePhase.ResyncRequired,
                _=>throw new InvalidDataException("Invalid live source phase") };
            var reason=message["reason"]?.Type==JTokenType.Null||message["reason"]==null?null:LiveWire.Text(message["reason"],2048);
            var ready=LiveWire.Bool(message["transport_ready"]);
            if(ready&&(phase==LiveSourcePhase.Closed||phase==LiveSourcePhase.Failed||phase==LiveSourcePhase.ResyncRequired))throw new InvalidDataException("Terminal source cannot have an active transport");
            return new LiveSourceFacts(id,revision,phase,reason,ready,LiveWire.NullableBool(message["upstream_history_complete"]));
        }
        internal bool Same(LiveSourceFacts other)=>SourceId==other.SourceId&&Revision==other.Revision&&Phase==other.Phase&&Reason==other.Reason&&TransportReady==other.TransportReady&&UpstreamHistoryComplete==other.UpstreamHistoryComplete;
    }
    public sealed class LiveSourceCatalog
    {
        readonly Dictionary<string,LiveSourceFacts> sources=new Dictionary<string,LiveSourceFacts>();
        public IReadOnlyDictionary<string,LiveSourceFacts> Sources=>sources;
        public bool Apply(JObject message)
        {
            var next=LiveSourceFacts.Read(message);
            if(sources.TryGetValue(next.SourceId,out var old)) {
                if(next.Revision<old.Revision)return false;
                if(next.Revision==old.Revision){if(!next.Same(old))throw new InvalidDataException("Conflicting live source revision");return false;}
            } else if(sources.Count>=16)throw new InvalidDataException("Live source catalog exceeds bound");
            sources[next.SourceId]=next;return true;
        }
        public static bool Negotiated(JObject? hello)=>hello?["extensions"] is JArray extensions&&extensions.Values<string>().Contains("live");
        public static JObject FollowRequest(JObject? hello,bool enabled)
        {
            if(!Negotiated(hello))throw new InvalidOperationException("Follow-live was not negotiated");
            return new JObject{{"type","time_request"},{"mode",enabled?"follow_live":"paused"}};
        }
    }
    /// <summary>Incremental live metadata, independent of recording activation and decoder/resource lifetime.</summary>
    public sealed class LiveRecordingDelta
    {
        public JObject Recording { get; }
        public TimelineDefinition[] Timelines { get; }
        public ulong Revision { get; }
        LiveRecordingDelta(JObject recording,TimelineDefinition[] timelines,ulong revision){Recording=recording;Timelines=timelines;Revision=revision;}
        public static LiveRecordingDelta Read(JObject current,JObject message)
        {
            var id=LiveWire.Text(message["store_id"],512);
            if((string?)current["store_id"]!=id)throw new InvalidDataException("Live update belongs to another recording");
            var revision=LiveWire.UInt(message["revision"]);
            foreach(var definition in (message["timelines"]as JArray)??throw new InvalidDataException("Missing live timelines"))TimelineDefinition.ValidateNavigationToken(definition);
            var timelines=message["timelines"]?.ToObject<TimelineDefinition[]>()??throw new InvalidDataException("Missing live timelines");
            if(timelines.Length==0||timelines.Length>32||timelines.Any(t=>t==null||string.IsNullOrEmpty(t.name)||Encoding.UTF8.GetByteCount(t.name)>512||t.time_type!="temporal"&&t.time_type!="sequence"||(double.IsNaN(t.playback_rate)||double.IsInfinity(t.playback_rate))||(t.IsNavigation?t.playback_rate!=0:t.playback_rate<=0))||timelines.Select(t=>t.name).Distinct().Count()!=timelines.Length)throw new InvalidDataException("Invalid live timeline catalog");
            if(timelines.Any(t=>t.IsNavigation)&&timelines.Length!=1)throw new InvalidDataException("Static navigation cannot masquerade as recorded source clocks");
            foreach(var timeline in timelines){_=timeline.Bounds;var prior=(current["timelines"] as JArray)?.FirstOrDefault(t=>(string?)t["name"]==timeline.name);if(prior!=null&&(string?)prior["time_type"]!=timeline.time_type)throw new InvalidDataException("Live timeline changed type");}
            var truncated=LiveWire.Bool(message["history_truncated"]);
            if((bool?)current["history_truncated"]==true&&!truncated)throw new InvalidDataException("Live truncation cannot be silently reset");
            var complete=LiveWire.NullableBool(message["upstream_history_complete"]);
            JArray? entities=null;
            if(message["entities"]!=null){
                entities=message["entities"] as JArray??throw new InvalidDataException("Invalid live entity catalog");
                if(entities.Count>65536)throw new InvalidDataException("Live entity catalog exceeds bound");
                var paths=new HashSet<string>();var indices=new HashSet<ulong>();
                var priorPaths=new Dictionary<string,ulong>();var priorIds=new Dictionary<ulong,string>();
                foreach(var prior in current["entities"] as JArray??new JArray()){var path=(string?)prior["path"];if(path==null)continue;var index=LiveWire.UInt(prior["entity_idx"]);priorPaths[path]=index;priorIds[index]=path;}
                foreach(var entity in entities){var path=LiveWire.Text(entity["path"],4096);var index=LiveWire.UInt(entity["entity_idx"]);if(index>uint.MaxValue||!paths.Add(path)||!indices.Add(index)||priorPaths.TryGetValue(path,out var oldIndex)&&oldIndex!=index||priorIds.TryGetValue(index,out var oldPath)&&oldPath!=path)throw new InvalidDataException("Live entity identity changed or duplicated");}
            }
            var next=(JObject)current.DeepClone();
            if(entities!=null)next["entities"]=entities.DeepClone();
            if(message["source_id"]!=null)next["source_id"]=LiveWire.Text(message["source_id"],512);
next["timelines"]=JArray.FromObject(timelines);next["source_revision"]=revision;next["history_truncated"]=truncated;next["upstream_history_complete"]=complete.HasValue?new JValue(complete.Value):JValue.CreateNull();
            return new LiveRecordingDelta(next,timelines,revision);
        }
    }
    internal static class LiveWire
    {
        internal static string Text(JToken? token,int limit){if(token?.Type!=JTokenType.String)throw new InvalidDataException("Expected live text");var text=token.Value<string>()!;if(text.Length==0||Encoding.UTF8.GetByteCount(text)>limit)throw new InvalidDataException("Live text exceeds bound");return text;}
        internal static ulong UInt(JToken? token)=>StrictJson.Unsigned64(token);
        internal static bool Bool(JToken? token){if(token?.Type!=JTokenType.Boolean)throw new InvalidDataException("Expected live boolean");return token.Value<bool>();}
        internal static bool? NullableBool(JToken? token){if(token==null)throw new InvalidDataException("Missing live history completeness");return token.Type==JTokenType.Null?null:Bool(token);}
    }
}
