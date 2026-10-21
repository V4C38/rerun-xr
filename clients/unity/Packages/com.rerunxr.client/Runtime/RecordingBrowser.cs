#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client
{
    public sealed class RecordingChoice
    {
        public string StoreId {get;} public string Name {get;} public string Source {get;} public string State {get;} public string? Reason {get;}
        public bool Available=>State=="ready";
        internal RecordingChoice(JObject value){StoreId=Text(value["store_id"],2048);Name=Text(value["name"],512);Source=Text(value["source"],32);State=Text(value["state"],32);Reason=value["reason"]==null||value["reason"]!.Type==JTokenType.Null?null:Text(value["reason"],2048);}
        static string Text(JToken? value,int limit){if(value?.Type!=JTokenType.String)throw new InvalidDataException("Invalid recording catalog text");var text=(string)value!;if(string.IsNullOrWhiteSpace(text)||text.Length>limit||text.Any(char.IsControl))throw new InvalidDataException("Invalid recording catalog text");return text;}
    }
    /// <summary>Owner-context, bounded catalog and presentation transaction. A recording header,
    /// followed by its scene, must match the desired source before any new presentation is admitted.</summary>
    public sealed class RecordingBrowser
    {
        public const int MaximumRecordings=1024;
        public IReadOnlyList<RecordingChoice> Choices {get;private set;}=Array.Empty<RecordingChoice>();
        public string? CurrentStore {get;private set;} public string? DesiredStore {get;private set;} public string? ObservedStore {get;private set;}
        public bool Pending {get;private set;} public bool AwaitingHeader {get;private set;} public bool Suppressed {get;private set;}
        public string? ExpectedTimeline {get;private set;} public long? ExpectedCursor {get;private set;}
        public long Revision {get;private set;} public string? Diagnostic {get;private set;}
        public bool HasCatalog {get;private set;}
        public void ApplyCatalog(JArray values)
        {
            if(values.Count>MaximumRecordings)throw new InvalidDataException("Recording catalog exceeds1024 entries");
            var next=values.Select(value=>new RecordingChoice(value as JObject??throw new InvalidDataException("Invalid recording entry"))).ToArray();
            if(next.Select(value=>value.StoreId).Distinct(StringComparer.Ordinal).Count()!=next.Length)throw new InvalidDataException("Duplicate recording source identity");
            Choices=next;HasCatalog=true;Revision++;
        }
        public long Begin(string store)
        {
            if(!Choices.Any(value=>value.StoreId==store&&value.Available))throw new ArgumentException("Recording is not available",nameof(store));
            ExpectedTimeline=null;ExpectedCursor=null;DesiredStore=store;Pending=true;AwaitingHeader=true;Suppressed=true;Diagnostic=null;return ++Revision;
        }
        /// <returns>Previous presented source to request again, or null for the unselected catalog.</returns>
        public string? Cancel()
        {
            DesiredStore=CurrentStore;Pending=CurrentStore!=null;AwaitingHeader=Pending;Suppressed=true;Diagnostic=null;Revision++;return CurrentStore;
        }
        public void AwaitCursor(string timeline,long cursor){if(!Pending||string.IsNullOrEmpty(timeline))throw new InvalidOperationException("No pending source restoration");ExpectedTimeline=timeline;ExpectedCursor=cursor;Revision++;}
        public void ObserveRecording(string store)
        {
            if(string.IsNullOrWhiteSpace(store)||store.Length>2048||store.Any(char.IsControl))throw new InvalidDataException("Invalid opened recording identity");
            ObservedStore=store;
            if(Pending&&store==DesiredStore)AwaitingHeader=false;
            else if(!Suppressed&&!Pending){DesiredStore=store;AwaitingHeader=false;}
            Revision++;
        }
        public bool ObserveScene(string? timeline=null,long? cursor=null)
        {
            if(ExpectedTimeline!=null&&(ExpectedTimeline!=timeline||ExpectedCursor!=cursor))return false;
            if(ObservedStore==null||AwaitingHeader||ObservedStore!=DesiredStore||Suppressed&&!Pending)return false;
            if(Presentable)return true;
            CurrentStore=ObservedStore;ExpectedTimeline=null;ExpectedCursor=null;Pending=false;Suppressed=false;Diagnostic=null;Revision++;return true;
        }
        public bool Presentable=>!Suppressed&&!Pending&&CurrentStore!=null&&CurrentStore==ObservedStore;
        public void Fail(string reason){Diagnostic=reason.Length>512?reason.Substring(0,512):reason;Revision++;}
        public void Reset(){ExpectedTimeline=null;ExpectedCursor=null;Choices=Array.Empty<RecordingChoice>();HasCatalog=false;CurrentStore=DesiredStore=ObservedStore=null;Pending=AwaitingHeader=Suppressed=false;Diagnostic=null;Revision++;}
    }
}
