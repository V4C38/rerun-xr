#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Assistant
{
    public enum AssistantPhase { Idle, Listening, Thinking, Presenting, Speaking, Error, PreparingSpeech }
    public enum AssistantTargetKind { Entity, Region, ImageRegion, VoxelRegion, Signal, Interval, Ui, Idle }
    public enum AssistantPositionSpace { World, Source, ViewLocal }
    public enum NarrationSource { PurpleScreenLine, HighlightLabel, AgentResponse }
    public enum PresentationStatus { Accepted, Preparing, Presented, Failed, Canceled, Superseded, Applied }
    public enum AttentionModality { Gaze, Pointing, Selection, HeadDirection, AssistantUi }

    public readonly struct AssistantVector3 : IEquatable<AssistantVector3>
    {
        public double X { get; }
        public double Y { get; }
        public double Z { get; }
        public AssistantVector3(double x,double y,double z)
        {
            if(!AssistantValidation.Finite(x)||!AssistantValidation.Finite(y)||!AssistantValidation.Finite(z))throw new ArgumentException("Assistant position must be finite");
            X=x;Y=y;Z=z;
        }
        public bool Equals(AssistantVector3 other)=>X==other.X&&Y==other.Y&&Z==other.Z;
        public override bool Equals(object? value)=>value is AssistantVector3 other&&Equals(other);
        public override int GetHashCode()=>HashCode.Combine(X,Y,Z);
    }

    /// <summary>App-owned fence. Never copy revision fields from model tool arguments.</summary>
    public readonly struct AssistantStamp : IEquatable<AssistantStamp>
    {
        public long SourceGeneration { get; }
        public long IntentRevision { get; }
        public long TurnId { get; }
        public long FocusRevision { get; }
        public AssistantStamp(long sourceGeneration,long intentRevision,long turnId,long focusRevision)
        {
            if(sourceGeneration<0||intentRevision<0||turnId<0||focusRevision<0)throw new ArgumentOutOfRangeException(nameof(sourceGeneration));
            SourceGeneration=sourceGeneration;IntentRevision=intentRevision;TurnId=turnId;FocusRevision=focusRevision;
        }
        public bool Equals(AssistantStamp other)=>SourceGeneration==other.SourceGeneration&&IntentRevision==other.IntentRevision&&TurnId==other.TurnId&&FocusRevision==other.FocusRevision;
        public override bool Equals(object? value)=>value is AssistantStamp other&&Equals(other);
        public override int GetHashCode()=>HashCode.Combine(SourceGeneration,IntentRevision,TurnId,FocusRevision);
        public JObject ToJson()=>new JObject{["source_generation"]=SourceGeneration,["intent_revision"]=IntentRevision,["turn_id"]=TurnId,["focus_revision"]=FocusRevision};
    }

    /// <summary>Immutable recorded context. Null hashes denote unavailable evidence, never synthetic identities.</summary>
    public sealed class AssistantRecordingFacts
    {
        public string StoreId { get; }
        public string? SourceSha256 { get; }
        public string? PlaybackSha256 { get; }
        public string? SemanticSha256 { get; }
        public string Timeline { get; }
        public long Cursor { get; }
        public long PresentedRevision { get; }
        public bool SemanticReady=>SourceSha256!=null&&SemanticSha256!=null;
        public AssistantRecordingFacts(string storeId,string timeline,long cursor,string? sourceSha256=null,string? playbackSha256=null,string? semanticSha256=null,long presentedRevision=0)
        {
            StoreId=AssistantValidation.Text(storeId,2048,nameof(storeId));Timeline=AssistantValidation.Text(timeline,2048,nameof(timeline));Cursor=cursor;
            SourceSha256=AssistantValidation.OptionalHash(sourceSha256);PlaybackSha256=AssistantValidation.OptionalHash(playbackSha256);SemanticSha256=AssistantValidation.OptionalHash(semanticSha256);
            if(presentedRevision<0)throw new ArgumentOutOfRangeException(nameof(presentedRevision));PresentedRevision=presentedRevision;
        }
        public bool SameRecording(AssistantRecordingFacts other)=>StoreId==other.StoreId&&SourceSha256==other.SourceSha256&&PlaybackSha256==other.PlaybackSha256&&SemanticSha256==other.SemanticSha256;
        public void ValidateResultBinding(JToken result)
        {
            if(SourceSha256==null||PlaybackSha256==null)throw new InvalidDataException("Independent source and replay package binding required");
            if(result is not JObject data||data["binding"] is not JObject binding)throw new InvalidDataException("Missing assistant recording binding");
            bool Same(string key,string expected)=>binding[key]?.Type==JTokenType.String&&(string?)binding[key]==expected;
            if(!Same("source_sha256",SourceSha256)||!Same("replay_manifest_sha256",PlaybackSha256)||!Same("store_id",StoreId))throw new InvalidDataException("Assistant query recording binding mismatch");
            if(SemanticSha256!=null&&(data["semantic_revision"]?.Type!=JTokenType.String||(string?)data["semantic_revision"]!=SemanticSha256))throw new InvalidDataException("Assistant query semantic revision mismatch");
        }
        public JObject ToJson()=>new JObject{["store_id"]=StoreId,["source_sha256"]=SourceSha256,["playback_sha256"]=PlaybackSha256,["semantic_sha256"]=SemanticSha256,["timeline"]=Timeline,["cursor"]=Cursor.ToString(CultureInfo.InvariantCulture),["presented_revision"]=PresentedRevision,["semantic_ready"]=SemanticReady};
    }

    public sealed class AssistantFocus
    {
        public string Id { get; }
        public string Label { get; }
        public AssistantTargetKind Kind { get; }
        public AssistantVector3? Position { get; }
        public AssistantPositionSpace PositionSpace { get; }
        public string? EvidenceId { get; }
        public AssistantFocus(string id,string label,AssistantTargetKind kind,AssistantVector3? position=null,string? evidenceId=null,AssistantPositionSpace positionSpace=AssistantPositionSpace.World)
        {
            Id=AssistantValidation.Text(id,256,nameof(id));Label=AssistantValidation.Text(label,1024,nameof(label));
            if(!Enum.IsDefined(typeof(AssistantTargetKind),kind)||!Enum.IsDefined(typeof(AssistantPositionSpace),positionSpace))throw new ArgumentOutOfRangeException(nameof(kind));
            Kind=kind;Position=position;PositionSpace=positionSpace;EvidenceId=evidenceId==null?null:AssistantValidation.Text(evidenceId,256,nameof(evidenceId));
        }
        public JObject ToJson()
        {
            var value=new JObject{["id"]=Id,["label"]=Label,["kind"]=Kind.ToString(),["evidence_id"]=EvidenceId};
            if(Position.HasValue)value["position"]=new JObject{["space"]=PositionSpace.ToString(),["xyz"]=new JArray(Position.Value.X,Position.Value.Y,Position.Value.Z)};
            return value;
        }
    }

    public sealed class NarrationCue
    {
        public string Id { get; }
        public string Text { get; }
        public NarrationSource Source { get; }
        public string Language { get; }
        public string? FocusId { get; }
        public string? RequiredActionId { get; }
        public NarrationCue(string id,string text,NarrationSource source,string language="en",string? focusId=null,string? requiredActionId=null)
        {
            Id=AssistantValidation.Text(id,256,nameof(id));Text=AssistantValidation.Text(text,8192,nameof(text));
            if(!Enum.IsDefined(typeof(NarrationSource),source))throw new ArgumentOutOfRangeException(nameof(source));
            if(language!="en"&&language!="zh")throw new ArgumentException("Assistant speech supports en or zh",nameof(language));
            Source=source;Language=language;FocusId=focusId==null?null:AssistantValidation.Text(focusId,256,nameof(focusId));RequiredActionId=requiredActionId==null?null:AssistantValidation.Text(requiredActionId,256,nameof(requiredActionId));
        }
    }

    public sealed class PresentationReceipt
    {
        readonly JObject? evidence;
        public string ActionId { get; }
        public AssistantStamp Stamp { get; }
        public PresentationStatus Status { get; }
        public string? Reason { get; }
        public JObject? Evidence=>evidence==null?null:(JObject)evidence.DeepClone();
        public PresentationReceipt(string actionId,AssistantStamp stamp,PresentationStatus status,string? reason=null,JObject? evidence=null)
        {
            ActionId=AssistantValidation.Text(actionId,256,nameof(actionId));if(!Enum.IsDefined(typeof(PresentationStatus),status))throw new ArgumentOutOfRangeException(nameof(status));
            Stamp=stamp;Status=status;Reason=reason==null?null:AssistantValidation.Text(reason,2048,nameof(reason));
            if(evidence!=null&&evidence.ToString(Newtonsoft.Json.Formatting.None).Length>16384)throw new ArgumentException("Presentation evidence exceeds bound");this.evidence=evidence==null?null:(JObject)evidence.DeepClone();
        }
        public bool Terminal=>Status==PresentationStatus.Applied||Status==PresentationStatus.Presented||Status==PresentationStatus.Failed||Status==PresentationStatus.Canceled||Status==PresentationStatus.Superseded;
    }

    internal static class AssistantValidation
    {
        internal static bool Finite(double value)=>!double.IsNaN(value)&&!double.IsInfinity(value);
        internal static string Text(string value,int maximum,string name)
        {
            if(string.IsNullOrWhiteSpace(value)||value.Length>maximum||value.Any(c=>char.IsControl(c)&&c!='\n'&&c!='\r'&&c!='\t'))throw new ArgumentException("Invalid assistant "+name,name);
            return value;
        }
        internal static string? OptionalHash(string? value)
        {
            if(value==null)return null;
            if(value.Length!=64||value.Any(c=>!(c>='0'&&c<='9'||c>='a'&&c<='f')))throw new ArgumentException("Invalid assistant SHA256");
            return value;
        }
    }
}
