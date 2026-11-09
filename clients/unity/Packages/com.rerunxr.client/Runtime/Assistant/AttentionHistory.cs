#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Assistant
{
    public enum AttentionReferenceAlignment { SamplingWindow, ActivationLockedWithoutWordTimestamps, RecognizedWordTimestamp }
    public sealed class AttentionEvent
    {
        public double StartedAt { get; }
        public double EndedAt { get; }
        public long SourceGeneration { get; }
        public AssistantRecordingFacts Recording { get; }
        public AssistantFocus Target { get; }
        public AttentionModality Modality { get; }
        public double Duration=>EndedAt-StartedAt;
        internal AttentionEvent(double start,double end,long source,AssistantRecordingFacts recording,AssistantFocus target,AttentionModality modality)
        {StartedAt=start;EndedAt=end;SourceGeneration=source;Recording=recording;Target=target;Modality=modality;}
    }

    /// <summary>A frozen speech reference. Later gaze events cannot mutate its candidates or captured recording cursor.</summary>
    public sealed class UtteranceReference
    {
        public long SourceGeneration { get; }
        public AssistantRecordingFacts Recording { get; }
        public double ObservedAt { get; }
        public IReadOnlyList<AttentionEvent> Candidates { get; }
        public bool Ambiguous { get; }
        public AttentionReferenceAlignment Alignment { get; }
        public AssistantFocus? Primary=>Ambiguous||Candidates.Count==0?null:Candidates[0].Target;
        internal UtteranceReference(long source,AssistantRecordingFacts recording,double observedAt,IEnumerable<AttentionEvent> candidates,bool ambiguous,AttentionReferenceAlignment alignment=AttentionReferenceAlignment.SamplingWindow)
        {SourceGeneration=source;Recording=recording;ObservedAt=observedAt;Candidates=Array.AsReadOnly(candidates.Take(3).ToArray());Ambiguous=ambiguous;Alignment=alignment;}
        public UtteranceReference WithAlignment(AttentionReferenceAlignment alignment)
        {
            if(!Enum.IsDefined(typeof(AttentionReferenceAlignment),alignment))throw new ArgumentOutOfRangeException(nameof(alignment));
            return new UtteranceReference(SourceGeneration,Recording,ObservedAt,Candidates,Ambiguous,alignment);
        }
        public JObject ToJson()=>new JObject{["source_generation"]=SourceGeneration,["recording"]=Recording.ToJson(),["observed_at"]=ObservedAt,["ambiguous"]=Ambiguous,["alignment"]=Alignment.ToString(),
            ["primary_id"]=Primary?.Id,["candidates"]=new JArray(Candidates.Select(value=>new JObject{["target"]=value.Target.ToJson(),["modality"]=value.Modality.ToString(),["started_at"]=value.StartedAt,["ended_at"]=value.EndedAt,["recording"]=value.Recording.ToJson()}))};
    }

    /// <summary>Bounded local attention memory. Inputs share the microphone's monotonic clock, not recording clocks.
    /// The application supplies observed source hits; this class never recasts historical rays against a new scene.</summary>
    public sealed class AttentionHistory
    {
        readonly List<AttentionEvent> events=new List<AttentionEvent>();
        readonly int capacity;readonly double historySeconds,minimumFixationSeconds;
        double lastObservation=double.NegativeInfinity;
        readonly Dictionary<AttentionModality,HashSet<string>> canExtend=new Dictionary<AttentionModality,HashSet<string>>();
        readonly List<AttentionEvent> frames=new List<AttentionEvent>();
        public int Count=>events.Count;
        public AttentionHistory(int capacity=512,double historySeconds=5,double minimumFixationSeconds=.15)
        {
            if(capacity<3||capacity>4096||!AssistantValidation.Finite(historySeconds)||historySeconds<=0||historySeconds>30||!AssistantValidation.Finite(minimumFixationSeconds)||minimumFixationSeconds<0||minimumFixationSeconds>historySeconds)throw new ArgumentOutOfRangeException(nameof(capacity));
            this.capacity=capacity;this.historySeconds=historySeconds;this.minimumFixationSeconds=minimumFixationSeconds;
        }
        public void Clear(){events.Clear();frames.Clear();lastObservation=double.NegativeInfinity;canExtend.Clear();}
        public void Observe(double monotonicSeconds,long sourceGeneration,AssistantRecordingFacts recording,AssistantFocus? target,AttentionModality modality,bool valid=true)
            =>ObserveCandidates(monotonicSeconds,sourceGeneration,recording,valid&&target!=null?new[]{target}:Array.Empty<AssistantFocus>(),modality);
        /// <summary>Multiple actual intersected surfaces remain competing referents; their order never selects a winner.</summary>
        public void ObserveCandidates(double monotonicSeconds,long sourceGeneration,AssistantRecordingFacts recording,IEnumerable<AssistantFocus> targets,AttentionModality modality)
        {
            if(!AssistantValidation.Finite(monotonicSeconds)||monotonicSeconds<0||monotonicSeconds<lastObservation)throw new ArgumentException("Attention clock must be finite and monotonic");
            if(sourceGeneration<0||recording==null||!Enum.IsDefined(typeof(AttentionModality),modality))throw new ArgumentException("Invalid attention context");
            var owned=targets?.ToArray()??throw new ArgumentNullException(nameof(targets));
            if(owned.Length>6||owned.Any(value=>value==null)||owned.Select(value=>value.Id).Distinct(StringComparer.Ordinal).Count()!=owned.Length)throw new ArgumentException("Invalid attention candidates");
            lastObservation=monotonicSeconds;
            events.RemoveAll(value=>value.EndedAt<monotonicSeconds-historySeconds);frames.RemoveAll(value=>value.EndedAt<monotonicSeconds-historySeconds);
            if(modality==AttentionModality.AssistantUi){canExtend.Clear();return;}
            canExtend.TryGetValue(modality,out var previous);
            foreach(var target in owned)
            {
                int lastIndex=events.FindLastIndex(value=>value.Modality==modality&&value.Target.Id==target.Id);var last=lastIndex<0?null:events[lastIndex];
                if(previous?.Contains(target.Id)==true&&last!=null&&last.SourceGeneration==sourceGeneration&&last.Recording.SameRecording(recording)&&last.Recording.Timeline==recording.Timeline&&monotonicSeconds-last.EndedAt<=.12)
                    events[lastIndex]=new AttentionEvent(Math.Max(last.StartedAt,monotonicSeconds-historySeconds),monotonicSeconds,sourceGeneration,recording,target,modality);
                else
                {
                    if(events.Count>=capacity)events.RemoveAt(0);
                    events.Add(new AttentionEvent(monotonicSeconds,monotonicSeconds,sourceGeneration,recording,target,modality));
                }
                if(frames.Count>=capacity*8)frames.RemoveAt(0);
                frames.Add(new AttentionEvent(monotonicSeconds,monotonicSeconds,sourceGeneration,recording,target,modality));
            }
            canExtend[modality]=new HashSet<string>(owned.Select(value=>value.Id),StringComparer.Ordinal);
        }
        public UtteranceReference LockReference(double phraseTime,long sourceGeneration,AssistantRecordingFacts recording,AttentionModality? preferred=null,double maximumAgeSeconds=5)
        {
            if(!AssistantValidation.Finite(phraseTime)||phraseTime<0||recording==null||sourceGeneration<0)throw new ArgumentException("Invalid speech attention context");
            if(!AssistantValidation.Finite(maximumAgeSeconds)||maximumAgeSeconds<=0||maximumAgeSeconds>30)throw new ArgumentOutOfRangeException(nameof(maximumAgeSeconds));
            if(preferred.HasValue&&(!Enum.IsDefined(typeof(AttentionModality),preferred.Value)||preferred==AttentionModality.AssistantUi))throw new ArgumentException("Invalid reference modality");
            // A permissive preactivation window retains the referent while the user looks at the sphere.
            var eligible=events.Where(e=>e.SourceGeneration==sourceGeneration&&e.Recording.SameRecording(recording)&&e.Recording.Timeline==recording.Timeline&&e.EndedAt>=phraseTime-Math.Min(historySeconds,maximumAgeSeconds)&&e.StartedAt<=phraseTime+.1&&
                (e.Modality==AttentionModality.Selection||e.Modality==AttentionModality.Pointing||e.Duration>=minimumFixationSeconds)).ToArray();
            if(preferred.HasValue&&eligible.Any(e=>e.Modality==preferred.Value))eligible=eligible.Where(e=>e.Modality==preferred.Value).ToArray();
            double Score(AttentionEvent e)
            {
                double age=Math.Max(0,phraseTime-Math.Min(phraseTime,e.EndedAt));
                double bonus=e.Modality==AttentionModality.Selection?1.5:e.Modality==AttentionModality.Pointing?.8:e.Modality==AttentionModality.HeadDirection?-.5:0;
                return Math.Min(.75,Math.Max(0,Math.Min(e.EndedAt,phraseTime+.1)-e.StartedAt))+Math.Max(0,1-age/historySeconds)+bonus;
            }
            var ranked=eligible.GroupBy(e=>e.Target.Id,StringComparer.Ordinal).Select(group=>group.OrderByDescending(Score).First()).OrderByDescending(Score).ThenByDescending(e=>e.EndedAt).Take(3).ToArray();
            bool ambiguous=ranked.Length>1&&Score(ranked[0])-Score(ranked[1])<.25;
            // Head direction is a coarse fallback and is identified as such in the model facts.
            // Resolve the recording cursor at the spoken word, not at the eventual recognition callback.
            ranked=ranked.Select(value=>
            {
                var frame=frames.Where(sample=>sample.SourceGeneration==sourceGeneration&&sample.Target.Id==value.Target.Id&&sample.Modality==value.Modality&&sample.Recording.SameRecording(recording)&&sample.Recording.Timeline==recording.Timeline&&sample.StartedAt>=Math.Max(value.StartedAt,phraseTime-Math.Min(historySeconds,maximumAgeSeconds))&&sample.StartedAt<=phraseTime+.1).OrderBy(sample=>Math.Abs(sample.StartedAt-phraseTime)).FirstOrDefault();
                return frame==null?null:new AttentionEvent(value.StartedAt,Math.Min(value.EndedAt,phraseTime+.1),value.SourceGeneration,frame.Recording,value.Target,value.Modality);
            }).Where(value=>value!=null).Cast<AttentionEvent>().ToArray();
            ambiguous=ranked.Length>1&&Score(ranked[0])-Score(ranked[1])<.25;
            var captured=ranked.Length==0?recording:ranked[0].Recording;
            return new UtteranceReference(sourceGeneration,captured,phraseTime,ranked,ambiguous);
        }
        public IReadOnlyList<AttentionEvent> Snapshot()=>Array.AsReadOnly(events.ToArray());
    }
}
