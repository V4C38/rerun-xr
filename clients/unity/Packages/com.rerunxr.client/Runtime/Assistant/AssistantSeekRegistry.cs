#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Assistant
{
    public sealed class AssistantSeekReference
    {
        public string Id {get;}
        public AssistantRecordingFacts Recording {get;}
        public long Time {get;}
        public string Origin {get;}
        internal AssistantSeekReference(AssistantRecordingFacts recording,long time,string origin)
        {Id="seek-"+Guid.NewGuid().ToString("N");Recording=recording;Time=time;Origin=origin;}
        public JObject ToJson()=>new JObject{["ref"]=Id,["timeline"]=Recording.Timeline,["time"]=Time.ToString(CultureInfo.InvariantCulture),["origin"]=Origin};
    }
    /// <summary>Only observed query clocks, frozen utterance frames and independently parsed user navigation create seek authority.</summary>
    public sealed class AssistantSeekRegistry
    {
        readonly Dictionary<string,AssistantSeekReference> references=new Dictionary<string,AssistantSeekReference>(StringComparer.Ordinal);
        readonly Queue<string> order=new Queue<string>();AssistantStamp? turn;AssistantSeekReference? explicitTime,utteranceTime;
        public void Clear(){references.Clear();order.Clear();turn=null;explicitTime=utteranceTime=null;}
        AssistantSeekReference Register(AssistantRecordingFacts recording,long time,string origin)
        {
            if(recording.SourceSha256==null||recording.PlaybackSha256==null)throw new NotSupportedException("Independent recording identity required");
            if(references.Count>=32768)references.Remove(order.Dequeue());var value=new AssistantSeekReference(recording,time,origin);references.Add(value.Id,value);order.Enqueue(value.Id);return value;
        }
        public bool TryResolve(string reference,AssistantRecordingFacts recording,out AssistantSeekReference? result)
        {
            if(references.TryGetValue(reference,out var value)&&value.Recording.SameRecording(recording)&&value.Recording.Timeline==recording.Timeline){result=value;return true;}result=null;return false;
        }
        public void BeginTurn(AssistantSnapshot state,string originalUtterance,TimelineDefinition definition)
        {
            turn=state.Stamp;explicitTime=utteranceTime=null;var recording=state.Recording;if(recording==null)return;
            if(state.Utterance is UtteranceReference reference&&reference.SourceGeneration==state.Stamp.SourceGeneration&&reference.Recording.SameRecording(recording))utteranceTime=Register(reference.Recording,reference.Recording.Cursor,"locked_utterance_frame");
            if(definition!=null&&definition.name==recording.Timeline&&AssistantExplicitTimeResolver.TryResolve(originalUtterance,definition,recording.Cursor,out long requested))explicitTime=Register(recording,requested,"explicit_user_navigation");
        }
        public JObject ReferenceTimes(AssistantStamp current)
        {
            bool active=turn.HasValue&&turn.Value.SourceGeneration==current.SourceGeneration&&turn.Value.IntentRevision==current.IntentRevision&&turn.Value.TurnId==current.TurnId;
            return new JObject{["explicit_user_time"]=active?explicitTime?.ToJson():null,["utterance_frame"]=active?utteranceTime?.ToJson():null,["guidance"]="Use these handles or query-returned seek_ref values. No raw model timestamp grants seek authority."};
        }
        public JToken CaptureQuery(string name,JToken result,AssistantRecordingFacts? recording)
        {
            if(recording==null||result is not JObject data||name!="xr_query_measurements"&&name!="xr_trajectory"&&name!="xr_trajectory_xy"&&name!="xr_threshold_intervals"&&name!="xr_scalar_statistics")return result.DeepClone();
            AssistantServiceClient.ValidateBinding(data,recording);string? timeline=(string?)data["timeline"];if(string.IsNullOrWhiteSpace(timeline))return data.DeepClone();
            var clock=new AssistantRecordingFacts(recording.StoreId,timeline,recording.Cursor,recording.SourceSha256,recording.PlaybackSha256,recording.SemanticSha256,recording.PresentedRevision);var copy=(JObject)data.DeepClone();
            string? Reference(JToken? time)
            {
                if(time?.Type!=JTokenType.String||!long.TryParse((string?)time,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long exact)||exact.ToString(CultureInfo.InvariantCulture)!=(string?)time)return null;
                return Register(clock,exact,"source_query:"+name).Id;
            }
            foreach(string array in new[]{"rows","vertices"})if(copy[array] is JArray rows)foreach(var row in rows.OfType<JObject>()){string? id=Reference(row["time"]);if(id!=null)row["seek_ref"]=id;}
            if(copy["intervals"] is JArray intervals)foreach(var interval in intervals.OfType<JObject>()){interval["start_seek_ref"]=Reference(interval["start"]);interval["end_seek_ref"]=Reference(interval["end"]);}
            if(copy["first_time"]!=null)copy["first_seek_ref"]=Reference(copy["first_time"]);if(copy["last_time"]!=null)copy["last_seek_ref"]=Reference(copy["last_time"]);return copy;
        }
    }
}
