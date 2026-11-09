#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Assistant
{
    /// <summary>Immutable fact snapshot; the reducer never performs I/O or modifies its input.</summary>
    public sealed class AssistantSnapshot
    {
        public AssistantStamp Stamp { get; }
        public AssistantRecordingFacts? Recording { get; }
        public bool Listening { get; }
        public bool ModelPending { get; }
        public bool SpeechPlaying { get; }
        public AssistantPhase Phase=>Listening?AssistantPhase.Listening:SpeechPlaying?AssistantPhase.Speaking:ActiveSpeech!=null?AssistantPhase.PreparingSpeech:
            LastError!=null?AssistantPhase.Error:Actions.Values.Any(action=>action.Stamp.Equals(Stamp)&&!action.Terminal)?AssistantPhase.Presenting:ModelPending?AssistantPhase.Thinking:AssistantPhase.Idle;
        public AssistantFocus? Focus { get; }
        public UtteranceReference? Utterance { get; }
        public UtteranceReference? CurrentAttention { get; }
        public NarrationCue? ActiveSpeech { get; }
        public string? LastError { get; }
        public IReadOnlyDictionary<string,PresentationReceipt> Actions { get; }
        public IReadOnlyList<string> SpokenCueIds { get; }
        public AssistantSnapshot():this(new AssistantStamp(0,0,0,0),null,AssistantPhase.Idle,null,null,null,null,null,null){}
        internal AssistantSnapshot(AssistantStamp stamp,AssistantRecordingFacts? recording,AssistantPhase phase,AssistantFocus? focus,UtteranceReference? utterance,NarrationCue? speech,string? error,
            IDictionary<string,PresentationReceipt>? actions,IEnumerable<string>? spoken,bool speechPlaying=false,UtteranceReference? currentAttention=null,bool? modelPending=null)
        {
            Stamp=stamp;Recording=recording;Listening=phase==AssistantPhase.Listening;ModelPending=modelPending??phase==AssistantPhase.Thinking;Focus=focus;Utterance=utterance;ActiveSpeech=speech;SpeechPlaying=speechPlaying&&speech!=null;LastError=error;
            CurrentAttention=currentAttention;
            Actions=new ReadOnlyDictionary<string,PresentationReceipt>(actions==null?new Dictionary<string,PresentationReceipt>(StringComparer.Ordinal):new Dictionary<string,PresentationReceipt>(actions,StringComparer.Ordinal));
            SpokenCueIds=Array.AsReadOnly(spoken?.TakeLast(32).ToArray()??Array.Empty<string>());
        }
    }

    public readonly struct AssistantReduction
    {
        public AssistantSnapshot State { get; }
        public bool Accepted { get; }
        internal AssistantReduction(AssistantSnapshot state,bool accepted){State=state;Accepted=accepted;}
    }

    public static class AssistantReducer
    {
        static IDictionary<string,PresentationReceipt> CopyActions(AssistantSnapshot state)=>state.Actions.ToDictionary(pair=>pair.Key,pair=>pair.Value,StringComparer.Ordinal);
        static AssistantReduction Reject(AssistantSnapshot state)=>new AssistantReduction(state,false);
        static AssistantStamp AdvanceIntent(AssistantSnapshot state,long? source=null,bool turn=false,bool focus=false)=>new AssistantStamp(source??state.Stamp.SourceGeneration,checked(state.Stamp.IntentRevision+1),checked(state.Stamp.TurnId+(turn?1:0)),checked(state.Stamp.FocusRevision+(focus?1:0)));
        static AssistantSnapshot Next(AssistantSnapshot state,AssistantPhase phase,AssistantFocus? focus,NarrationCue? speech,string? error=null,IDictionary<string,PresentationReceipt>? actions=null,IEnumerable<string>? spoken=null,AssistantStamp? stamp=null,bool speechPlaying=false,bool? modelPending=null)
            =>new AssistantSnapshot(stamp??state.Stamp,state.Recording,phase,focus,state.Utterance,speech,error,actions??CopyActions(state),spoken??state.SpokenCueIds,speechPlaying,state.CurrentAttention,modelPending??state.ModelPending);
        public static AssistantSnapshot OpenSource(AssistantSnapshot state,long sourceGeneration,AssistantRecordingFacts? recording)
            =>new AssistantSnapshot(AdvanceIntent(state,sourceGeneration,focus:true),recording,AssistantPhase.Idle,null,null,null,null,null,null);
        public static AssistantSnapshot UserInteraction(AssistantSnapshot state,AssistantFocus? focus=null)
            =>new AssistantSnapshot(AdvanceIntent(state,focus:focus!=null),state.Recording,AssistantPhase.Idle,focus??state.Focus,null,null,null,null,state.SpokenCueIds,currentAttention:state.CurrentAttention);
        public static AssistantSnapshot BeginListening(AssistantSnapshot state,UtteranceReference? reference=null)
        {
            if(reference!=null&&(reference.SourceGeneration!=state.Stamp.SourceGeneration||state.Recording!=null&&!reference.Recording.SameRecording(state.Recording)))throw new ArgumentException("Utterance reference belongs to a different source");
            var focus=reference?.Primary??state.Focus;
            return new AssistantSnapshot(AdvanceIntent(state,turn:true,focus:reference?.Primary!=null),state.Recording,AssistantPhase.Listening,focus,reference,null,null,null,state.SpokenCueIds,currentAttention:state.CurrentAttention);
        }
        public static AssistantReduction UpdateRecordingFacts(AssistantSnapshot state,AssistantStamp expected,AssistantRecordingFacts recording)
        {
            if(recording==null)throw new ArgumentNullException(nameof(recording));
            if(!state.Stamp.Equals(expected)||state.Recording==null||state.Recording.StoreId!=recording.StoreId)return Reject(state);
            bool Conflict(string? previous,string? next)=>previous!=null&&previous!=next;
            if(Conflict(state.Recording.SourceSha256,recording.SourceSha256)||Conflict(state.Recording.PlaybackSha256,recording.PlaybackSha256)||Conflict(state.Recording.SemanticSha256,recording.SemanticSha256))return Reject(state);
            bool bindingChanged=!state.Recording.SameRecording(recording)||state.Recording.Timeline!=recording.Timeline;
            // An identity upgrade revokes in-flight work; ordinary presented cursor refresh does not.
            var next=bindingChanged?new AssistantSnapshot(AdvanceIntent(state,focus:true),recording,AssistantPhase.Idle,null,null,null,null,null,null):
                new AssistantSnapshot(state.Stamp,recording,state.Listening?AssistantPhase.Listening:state.ModelPending?AssistantPhase.Thinking:AssistantPhase.Idle,state.Focus,state.Utterance,state.ActiveSpeech,state.LastError,CopyActions(state),state.SpokenCueIds,state.SpeechPlaying,state.CurrentAttention);
            return new AssistantReduction(next,true);
        }
        public static AssistantReduction UpdateAttention(AssistantSnapshot state,AssistantStamp expected,UtteranceReference reference)
        {
            if(reference==null)throw new ArgumentNullException(nameof(reference));
            if(!state.Stamp.Equals(expected)||reference.SourceGeneration!=expected.SourceGeneration||state.Recording==null||!state.Recording.SameRecording(reference.Recording)||state.Recording.Timeline!=reference.Recording.Timeline)return Reject(state);
            return new AssistantReduction(new AssistantSnapshot(state.Stamp,state.Recording,state.Listening?AssistantPhase.Listening:state.ModelPending?AssistantPhase.Thinking:AssistantPhase.Idle,state.Focus,state.Utterance,state.ActiveSpeech,state.LastError,CopyActions(state),state.SpokenCueIds,state.SpeechPlaying,reference),true);
        }
        public static AssistantReduction TranscriptReady(AssistantSnapshot state,AssistantStamp expected)
            =>!state.Stamp.Equals(expected)||state.Phase!=AssistantPhase.Listening?Reject(state):new AssistantReduction(Next(state,AssistantPhase.Thinking,state.Focus,null,modelPending:true),true);
        public static AssistantReduction ResolveUtterance(AssistantSnapshot state,AssistantStamp expected,UtteranceReference reference)
        {
            if(reference==null)throw new ArgumentNullException(nameof(reference));
            if(!state.Stamp.Equals(expected)||!state.ModelPending||state.Actions.Count!=0||state.ActiveSpeech!=null||reference.SourceGeneration!=expected.SourceGeneration||state.Recording==null||!state.Recording.SameRecording(reference.Recording)||state.Recording.Timeline!=reference.Recording.Timeline)return Reject(state);
            return new AssistantReduction(new AssistantSnapshot(state.Stamp,state.Recording,AssistantPhase.Thinking,state.Focus,reference,null,null,CopyActions(state),state.SpokenCueIds,currentAttention:state.CurrentAttention),true);
        }
        public static AssistantReduction SetFocus(AssistantSnapshot state,AssistantStamp expected,AssistantFocus focus)
        {
            if(focus==null)throw new ArgumentNullException(nameof(focus));
            if(!state.Stamp.Equals(expected)||state.Phase==AssistantPhase.Listening)return Reject(state);
            var stamp=new AssistantStamp(expected.SourceGeneration,expected.IntentRevision,expected.TurnId,checked(expected.FocusRevision+1));
            return new AssistantReduction(Next(state,state.Phase==AssistantPhase.Speaking?AssistantPhase.Idle:state.Phase,focus,null,stamp:stamp),true);
        }
        public static AssistantReduction SetPhase(AssistantSnapshot state,AssistantStamp expected,AssistantPhase phase,string? error=null)
        {
            if(!Enum.IsDefined(typeof(AssistantPhase),phase))throw new ArgumentOutOfRangeException(nameof(phase));
            if(!state.Stamp.Equals(expected)||state.Listening||state.ActiveSpeech!=null||phase==AssistantPhase.Listening||phase==AssistantPhase.Speaking||phase==AssistantPhase.PreparingSpeech)return Reject(state);
            // Presentation is established only by registered actions and renderer receipts.
            if(phase==AssistantPhase.Presenting&&!state.Actions.Values.Any(action=>action.Stamp.Equals(expected)&&!action.Terminal))return Reject(state);
            if(error!=null)AssistantValidation.Text(error,2048,nameof(error));
            return new AssistantReduction(Next(state,phase,state.Focus,null,error,modelPending:phase==AssistantPhase.Thinking||phase==AssistantPhase.Presenting&&state.ModelPending),true);
        }
        public static AssistantReduction Fail(AssistantSnapshot state,AssistantStamp expected,string reason)
        {
            AssistantValidation.Text(reason,2048,nameof(reason));
            return !state.Stamp.Equals(expected)?Reject(state):new AssistantReduction(Next(state,AssistantPhase.Error,state.Focus,null,reason,modelPending:false),true);
        }
        public static AssistantReduction RegisterAction(AssistantSnapshot state,AssistantStamp expected,string actionId)
        {
            AssistantValidation.Text(actionId,256,nameof(actionId));
            if(!state.Stamp.Equals(expected)||state.Phase==AssistantPhase.Listening||state.Actions.ContainsKey(actionId))return Reject(state);
            var actions=CopyActions(state);
            if(actions.Count>=128)
            {
                var old=actions.FirstOrDefault(pair=>pair.Value.Terminal);
                if(old.Key==null)return Reject(state);actions.Remove(old.Key);
            }
            actions.Add(actionId,new PresentationReceipt(actionId,expected,PresentationStatus.Accepted));
            return new AssistantReduction(Next(state,AssistantPhase.Presenting,state.Focus,null,actions:actions),true);
        }
        public static AssistantReduction ReceiveReceipt(AssistantSnapshot state,PresentationReceipt receipt)
        {
            if(!state.Stamp.Equals(receipt.Stamp)||!state.Actions.TryGetValue(receipt.ActionId,out var prior)||!prior.Stamp.Equals(receipt.Stamp)||prior.Terminal||receipt.Status==PresentationStatus.Accepted)return Reject(state);
            var actions=CopyActions(state);actions[receipt.ActionId]=receipt;
            var phase=receipt.Status==PresentationStatus.Failed?AssistantPhase.Error:actions.Values.Any(r=>r.Stamp.Equals(state.Stamp)&&!r.Terminal)?AssistantPhase.Presenting:AssistantPhase.Idle;
            return new AssistantReduction(Next(state,phase,state.Focus,state.ActiveSpeech,receipt.Reason,actions,speechPlaying:state.SpeechPlaying),true);
        }
        public static AssistantReduction StartSpeech(AssistantSnapshot state,AssistantStamp expected,NarrationCue cue)
        {
            if(cue==null)throw new ArgumentNullException(nameof(cue));
            if(!state.Stamp.Equals(expected)||state.Listening||state.SpokenCueIds.Contains(cue.Id)||state.ActiveSpeech!=null)return Reject(state);
            if(cue.FocusId!=null&&state.Focus?.Id!=cue.FocusId)return Reject(state);
            if(cue.RequiredActionId!=null&&(!state.Actions.TryGetValue(cue.RequiredActionId,out var action)||!action.Stamp.Equals(expected)||action.Status!=PresentationStatus.Presented))return Reject(state);
            if((cue.Source==NarrationSource.HighlightLabel||cue.Source==NarrationSource.PurpleScreenLine)&&state.Phase!=AssistantPhase.Idle)return Reject(state);
            // Navigation must invalidate the old intent before a new purple line can replace it.
            // Accepting synthesis is not evidence that any PCM has played. No cue queue exists.
            return new AssistantReduction(Next(state,AssistantPhase.Idle,state.Focus,cue),true);
        }
        public static AssistantReduction SpeechPlaybackStarted(AssistantSnapshot state,AssistantStamp expected,string cueId)
        {
            if(!state.Stamp.Equals(expected)||state.Listening||state.ActiveSpeech?.Id!=cueId||state.SpeechPlaying)return Reject(state);
            return new AssistantReduction(Next(state,AssistantPhase.Idle,state.Focus,state.ActiveSpeech,speechPlaying:true),true);
        }
        public static AssistantReduction FinishSpeech(AssistantSnapshot state,AssistantStamp expected,string cueId)
        {
            if(!state.Stamp.Equals(expected)||state.ActiveSpeech?.Id!=cueId||!state.SpeechPlaying)return Reject(state);
            return new AssistantReduction(Next(state,AssistantPhase.Idle,state.Focus,null,spoken:state.SpokenCueIds.Concat(new[]{cueId})),true);
        }
        public static AssistantReduction SpeechPlaybackPaused(AssistantSnapshot state,AssistantStamp expected,string cueId)
        {
            if(!state.Stamp.Equals(expected)||state.ActiveSpeech?.Id!=cueId||!state.SpeechPlaying)return Reject(state);
            return new AssistantReduction(Next(state,AssistantPhase.Idle,state.Focus,state.ActiveSpeech),true);
        }
    }

    /// <summary>Single owner-loop facade. Worker callbacks submit stamped transitions on the owning application thread.</summary>
    public sealed class AssistantCoordinator
    {
        public AssistantSnapshot State { get; private set; }=new AssistantSnapshot();
        public AssistantStamp Stamp=>State.Stamp;
        public AssistantPhase Phase=>State.Phase;
        public AssistantFocus? CurrentFocus=>State.Focus;
        public event Action<AssistantSnapshot>? Changed;
        void Commit(AssistantSnapshot state){State=state;Changed?.Invoke(state);}
        bool Commit(AssistantReduction result){if(result.Accepted)Commit(result.State);return result.Accepted;}
        public void OpenSource(long sourceGeneration,AssistantRecordingFacts? recording)=>Commit(AssistantReducer.OpenSource(State,sourceGeneration,recording));
        public bool TryUpdateRecordingFacts(AssistantStamp expected,AssistantRecordingFacts recording)=>Commit(AssistantReducer.UpdateRecordingFacts(State,expected,recording));
        public bool TryUpdateAttention(AssistantStamp expected,UtteranceReference reference)=>Commit(AssistantReducer.UpdateAttention(State,expected,reference));
        public AssistantStamp UserInteraction(AssistantFocus? focus=null){Commit(AssistantReducer.UserInteraction(State,focus));return Stamp;}
        public AssistantStamp BeginListening(UtteranceReference? reference=null){Commit(AssistantReducer.BeginListening(State,reference));return Stamp;}
        public bool TryTranscriptReady(AssistantStamp expected)=>Commit(AssistantReducer.TranscriptReady(State,expected));
        public bool TryResolveUtterance(AssistantStamp expected,UtteranceReference reference)=>Commit(AssistantReducer.ResolveUtterance(State,expected,reference));
        public bool TrySetFocus(AssistantStamp expected,AssistantFocus focus,out AssistantStamp updatedStamp){bool ok=Commit(AssistantReducer.SetFocus(State,expected,focus));updatedStamp=Stamp;return ok;}
        public bool TrySetPhase(AssistantStamp expected,AssistantPhase phase)=>Commit(AssistantReducer.SetPhase(State,expected,phase));
        public bool TryFail(AssistantStamp expected,string reason)=>Commit(AssistantReducer.Fail(State,expected,reason));
        public bool TryRegisterAction(AssistantStamp expected,string actionId)=>Commit(AssistantReducer.RegisterAction(State,expected,actionId));
        public bool TryReceipt(PresentationReceipt receipt)=>Commit(AssistantReducer.ReceiveReceipt(State,receipt));
        public bool TryStartSpeech(AssistantStamp expected,NarrationCue cue)=>Commit(AssistantReducer.StartSpeech(State,expected,cue));
        public bool TrySpeechPlaybackStarted(AssistantStamp expected,string cueId)=>Commit(AssistantReducer.SpeechPlaybackStarted(State,expected,cueId));
        public bool TrySpeechPlaybackPaused(AssistantStamp expected,string cueId)=>Commit(AssistantReducer.SpeechPlaybackPaused(State,expected,cueId));
        public bool TryFinishSpeech(AssistantStamp expected,string cueId)=>Commit(AssistantReducer.FinishSpeech(State,expected,cueId));
        public void Cancel()=>UserInteraction();
        public bool IsCurrent(AssistantStamp stamp)=>Stamp.Equals(stamp);
    }

    /// <summary>Canonical model-facing facts, derived only from app state; a model cannot set revisions.</summary>
    public static class AssistantSessionFacts
    {
        public static JObject Derive(AssistantSnapshot state)
        {
            if(state==null)throw new ArgumentNullException(nameof(state));
            return new JObject{["context"]=state.Stamp.ToJson(),["recording"]=state.Recording?.ToJson(),["phase"]=state.Phase.ToString(),["focus"]=state.Focus?.ToJson(),
                ["utterance_reference"]=state.Utterance?.ToJson(),["current_attention"]=state.CurrentAttention?.ToJson(),["speaking"]=state.SpeechPlaying,["speech_requested"]=state.ActiveSpeech!=null,["speech_cue_id"]=state.ActiveSpeech?.Id,
                ["actions"]=new JArray(state.Actions.Values.Where(r=>r.Stamp.Equals(state.Stamp)).Select(r=>new JObject{["id"]=r.ActionId,["status"]=r.Status.ToString(),["reason"]=r.Reason,["evidence"]=r.Evidence}))};
        }
    }
}
