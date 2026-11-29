using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Client.Assistant;
using UnityEngine;
using UnityEngine.UI;

namespace RerunXR.Presentation
{
    /// <summary>One persistent narrator. Portable coordinator is the only focus/intent authority.</summary>
    [DefaultExecutionOrder(1100)]
    public sealed class NarratorCoordinator : MonoBehaviour
    {
        public static NarratorCoordinator Active { get; private set; }
        public AssistantCoordinator Coordinator { get; }=new AssistantCoordinator();
        public event Action<string,AssistantStamp> TranscriptReady;
        public event Action<string> Failed;
        public Func<UtteranceReference> CaptureReference { get; set; }
        public string Language { get; set; }="en";
        public string SpeechStatus=>speech?.Status??UiLocalization.Text("Voice unavailable");
        public bool SpeechReady=>speech?.Ready==true;
        public bool VoiceActivationAllowed=>owner?.Onboarding==null||owner.Onboarding.SampleIntroductionOnly||!owner.Onboarding.Running&&!owner.Onboarding.Closing;
        public long PlacementRevision=>presentationRevision;
        public bool SphereInteractionAllowed=>isActiveAndEnabled&&!focusLost&&!applicationPaused&&orb?.RenderingReady==true&&orb.EntranceScale>.01f;
        public bool SphereActivationAdmitted=>SphereInteractionAllowed&&sphereAdmission?.Admitted==true;
        public long SphereActivationReceipt{get;private set;}
        public long CaptureAdmissionReceipt=>speech?.CaptureAdmissionReceipt??0;
        public int CapturedSamplesLatest=>speech?.CapturedSamplesLatest??0;
        public long TranscriptReceipt{get;private set;}
        public long ModelResponseReceipt{get;private set;}
        public long AgentResponseStartReceipt{get;private set;}
        public long AgentResponseCompletionReceipt{get;private set;}
        public bool TranscriptCaptionVisible=>captions?.TranscriptVisible==true;
        public bool UserTranscriptCaptionVisible=>!transcriptIsAgent&&TranscriptCaptionVisible;
        public bool AgentResponseCaptionVisible=>transcriptIsAgent&&TranscriptCaptionVisible;
        public bool StatusCaptionVisible=>captions?.StatusVisible==true;
        public int TranscriptCaptionLineLimit=>captions?.TranscriptLineLimit??2;
        public LocalSpeechTranscriptTiming LastTranscriptTiming=>speech?.LastTranscriptTiming??receivedTranscriptTiming;
        public bool Hovered => HoverStrength > 0;
        public float HoverStrength { get; private set; }
        public Vector3 SpherePosition=>orb!=null?orb.Position:transform.position;
        public float SphereScale=>orb?.Scale??1;
        public float SphereVisualRadius=>orb?.VisualRadius??0;
        public RectTransform CaptionFrame=>captions?.VisibleFrame;
        public Vector2 CaptionReservedWorldSize=>captions?.ReservedWorldSize??new Vector2(.36f,.18f);
        public bool PlacementClear=>orb?.PlacementClear==true;
        public int SphereInstanceId=>orb?.AudioOutput!=null?orb.AudioOutput.gameObject.GetInstanceID():0;
        public bool SphereRenderingReady=>orb?.RenderingReady==true;
        public AudioSource VoiceAudioSource=>orb?.AudioOutput;
        public float VoicePlaybackProgress=>speech?.PlaybackProgress??0;
        public int VoicePlaybackFrames=>speech?.PlaybackFrames??0;
        public int VoicePlaybackFramesTotal=>speech?.PlaybackFramesTotal??0;
        public int VoicePlaybackSampleRate=>speech?.PlaybackSampleRate??0;
        public string VoicePlaybackText=>speech?.PlaybackText??"";
        public string VoicePlaybackOrigin=>speech?.PlaybackOrigin??"";
        public string VoicePlaybackAssetId=>speech?.PlaybackAssetId??"";
        public string VoicePlaybackPcmSha256=>speech?.PlaybackPcmSha256??"";
        public long VoicePlaybackStartReceipt=>speech?.PlaybackStartReceipt??0;
        public long VoicePlaybackCompletionReceipt=>speech?.PlaybackCompletionReceipt??0;
        readonly Dictionary<string,Func<Vector3>> anchors=new Dictionary<string,Func<Vector3>>();
        WorkspacePresenter owner;NarratorOrbPresenter orb;NarratorCaptionPresenter captions;LocalSpeechClient speech;
        RerunXRSession sourceOwner;long observedSource=-1,sourceSerial;
        string observedStore,activeCue;AssistantStamp speechStamp;
        NarrativeScreen currentScreen,placementScreen;long currentScreenRevision,placementScreenRevision;string pendingScreenText;
        readonly AuthoredNarrationLedger authoredNarration=new AuthoredNarrationLedger();
        bool AuthoredPlaybackOwned=>Coordinator.State.ActiveSpeech!=null&&Coordinator.State.ActiveSpeech.Source!=NarrationSource.AgentResponse&&authoredNarration.IsInFlight(Coordinator.State.ActiveSpeech.Id);
        bool acknowledging;
        LocalSpeechTranscriptTiming receivedTranscriptTiming;
        bool initialized,speechDirty,permissionPending,permissionGranted,focusLost,applicationPaused,transcriptIsAgent;
        AssistantStamp permissionStamp;double permissionDeadline;
        ButtonActivationGuard sphereAdmission;
        AssistantStamp voiceRequestStamp;bool voiceRequestActive;string voiceRequestStage="idle";double voiceStageDeadline,voiceStageStarted;bool voiceProcessingShown;
        bool SameVoiceTurn=>voiceRequestActive&&Coordinator.Stamp.SourceGeneration==voiceRequestStamp.SourceGeneration&&Coordinator.Stamp.IntentRevision==voiceRequestStamp.IntentRevision&&Coordinator.Stamp.TurnId==voiceRequestStamp.TurnId;
        public JObject VoiceDiagnosticStatus=>new JObject{["coordinator_phase"]=Coordinator.Phase.ToString(),["turn"]=Coordinator.Stamp.TurnId,["voice_request_active"]=voiceRequestActive,["voice_stage"]=voiceRequestStage,["stage_deadline_remaining_seconds"]=voiceRequestActive?Math.Max(0,(int)Math.Ceiling(voiceStageDeadline-Time.realtimeSinceStartupAsDouble)):0,["capture"]=speech?.CaptureDiagnosticStatus};
        void TraceVoice(string stage){
#if DEVELOPMENT_BUILD || UNITY_EDITOR
            Debug.Log("RERUN_XR_VOICE coordinator_stage="+stage+" turn="+Coordinator.Stamp.TurnId);
#endif
        }
        void EndVoiceRequest(string stage){voiceRequestActive=false;voiceRequestStage=stage;TraceVoice(stage);}
        string presentedTarget;long presentationRevision;
        enum PlacementKind { Startup,AuthoredText,Menu,Recording }
        sealed class PlacementState {
            public PlacementKind Kind;public string Owner;public Transform Frame;
            public Vector3 WorldAnchor,LocalDragOffset;public bool Dragging;
        }
        readonly PlacementState seat=new PlacementState();
        public string PlacementContext=>seat.Owner??"startup";
        public Vector3 PlacementAnchor=>seat.WorldAnchor;
        public Vector3 PlacementDragOffset=>seat.LocalDragOffset;
        readonly ConcurrentQueue<(AssistantStamp Stamp,string CueId)> speechCancellations=new ConcurrentQueue<(AssistantStamp,string)>();
        int ownerThreadId;
        bool CurrentPlayback=>Coordinator.IsCurrent(speechStamp)&&(activeCue==null||Coordinator.State.ActiveSpeech?.Id==activeCue);
        public void Initialize(WorkspacePresenter presenter)
        {
            if(initialized)return;initialized=true;owner=presenter;Active=this;ownerThreadId=Thread.CurrentThread.ManagedThreadId;Language=UiLocalization.SpeechLanguage;UiLocalization.Changed+=LanguageChanged;
            orb=new NarratorOrbPresenter(transform);sphereAdmission=ButtonActivationGuard.Bind3D(orb.AudioOutput.gameObject,()=>SphereInteractionAllowed,ray=>orb.Raycast(ray,out var distance)?distance:float.PositiveInfinity);captions=new NarratorCaptionPresenter(transform);speech=new LocalSpeechClient(orb.AudioOutput);
            speech.Transcript+=text=>{
                Language=UiLocalization.SpeechLanguage;receivedTranscriptTiming=speech.LastTranscriptTiming;ShowTranscript(text);
                var stamp=Coordinator.Stamp;if(!Coordinator.TryTranscriptReady(stamp))return;TranscriptReceipt++;TraceVoice("transcript_admitted");
                // Cached PCM begins immediately; inference starts concurrently and may replace it.
                // Keep this conversational acknowledgement outside factual answer/action receipts.
                var acknowledgement=AuthoredNarrationCatalogue.Current.Get("interaction.acknowledge");
                speechStamp=stamp;activeCue=null;speechDirty=false;
                acknowledging=true;
                if(!speech.Speak(acknowledgement.Text,acknowledgement.Language))acknowledging=false;
                if(acknowledging)UpdateRecordingGain(Coordinator.State);
                TranscriptReady?.Invoke(text,stamp);
            };
            speech.PlaybackStarted+=()=>{if(!CurrentPlayback)return;if(activeCue!=null){bool agentResponse=Coordinator.State.ActiveSpeech?.Source==NarrationSource.AgentResponse;bool admitted=Coordinator.TrySpeechPlaybackStarted(speechStamp,activeCue);if(admitted&&!agentResponse)authoredNarration.Started(activeCue);if(agentResponse&&admitted)AgentResponseStartReceipt++;if(currentScreen!=null&&activeCue==ScreenCue(currentScreen,currentScreenRevision))currentScreen.BeginNarrationReveal(currentScreenRevision);}};
            // Authored narration uses its screen/label; live answers share the single transcript area.
            speech.PlaybackSegmentStarted+=text=>{if(CurrentPlayback&&Coordinator.State.ActiveSpeech?.Source==NarrationSource.AgentResponse){transcriptIsAgent=true;captions.Show(Language=="zh"?"正在回答":"Speaking",120);captions.ShowTranscript(Coordinator.State.ActiveSpeech.Text);}};
            speech.PlaybackPaused+=()=>{if(!CurrentPlayback)return;if(activeCue!=null){Coordinator.TrySpeechPlaybackPaused(speechStamp,activeCue);if(AuthoredPlaybackOwned)authoredNarration.Paused(activeCue);}};
            speech.Completed+=()=>{if(!CurrentPlayback)return;if(acknowledging){acknowledging=false;UpdateRecordingGain(Coordinator.State);return;}var cue=activeCue;if(cue!=null){bool agentResponse=Coordinator.State.ActiveSpeech?.Source==NarrationSource.AgentResponse;bool admitted=Coordinator.TryFinishSpeech(speechStamp,cue);if(admitted&&!agentResponse)authoredNarration.Complete(cue);if(agentResponse&&admitted){AgentResponseCompletionReceipt++;EndVoiceRequest("completed");}activeCue=null;ClearCaption();}};
            speech.Failed+=reason=>{if(!CurrentPlayback&&!SameVoiceTurn)return;if(acknowledging){acknowledging=false;UpdateRecordingGain(Coordinator.State);return;}if(activeCue!=null&&AuthoredPlaybackOwned)authoredNarration.Retire(activeCue);activeCue=null;var stamp=SameVoiceTurn?Coordinator.Stamp:speechStamp;Coordinator.TryFail(stamp,reason);EndVoiceRequest("failed");ReportFailure(reason);};
            Coordinator.Changed+=state=>{speechDirty=true;if(state.ActiveSpeech==null&&activeCue!=null)ClearCaption();UpdateRecordingGain(state);};
            speech.CaptureStopped+=()=>{UpdateRecordingGain(Coordinator.State);if(speech.Transcribing&&Coordinator.State.Listening)ShowStatus(Language=="zh"?"正在识别你的问题…":UiLocalization.Text("Understanding your question"),90);};
            NarrativeScreen.PrimaryPresented+=ScreenPresented;NarrativeScreen.Retired+=ScreenRetired;
            FeatureAnnotation.LabelPresented+=LabelPresented;FeatureAnnotation.Retired+=LabelRetired;
            foreach(var screen in GetComponentsInChildren<NarrativeScreen>(true))if(screen.Visible)ScreenPresented(screen,screen.NarrationRevision,screen.Text);
            owner.InitializeAssistantAgent();
        }
        public void ShowStatus(string text,float seconds=8){captions?.Show(text,seconds);}
        public void ShowTranscript(string text){transcriptIsAgent=false;captions?.ShowTranscript(text);ShowStatus(Language=="zh"?"正在思考…":"Thinking…",120);}
        void ClearCaption(){transcriptIsAgent=false;captions?.Clear();}
        void ReportFailure(string reason){ShowStatus(reason);Failed?.Invoke(reason);}
        /// <summary>Ordinary UI, panel and workspace gestures preserve the current question and admitted authored narration.</summary>
        public void UserInteraction(AssistantFocus focus=null,float fadeSeconds=.15f)
        {
            if(!initialized)return;
            if(AuthoredPlaybackOwned)return;
            if(AssistantVoiceInteractionPolicy.PreserveQuestion(voiceRequestActive,permissionPending,Coordinator.State.Listening,Coordinator.State.ModelPending,Coordinator.State.ActiveSpeech?.Source==NarrationSource.AgentResponse)){TraceVoice("passive_ui_preserved_question");return;}
            InterruptVoice(focus,fadeSeconds,AssistantVoiceInterruption.PassiveUi);
        }
        /// <summary>Only explicit new questions, selected source targets and language changes retire a voice turn.</summary>
        public void InterruptVoice(AssistantFocus focus=null,float fadeSeconds=.15f,AssistantVoiceInterruption reason=AssistantVoiceInterruption.Explicit)
        {
            if(!initialized)return;if(AuthoredPlaybackOwned)authoredNarration.Retire(Coordinator.State.ActiveSpeech.Id);bool wasQuestion=AssistantVoiceInteractionPolicy.PreserveQuestion(voiceRequestActive,permissionPending,Coordinator.State.Listening,Coordinator.State.ModelPending,Coordinator.State.ActiveSpeech?.Source==NarrationSource.AgentResponse);
            if(voiceRequestActive)EndVoiceRequest(reason==AssistantVoiceInterruption.NewQuestion?"replaced_by_new_question":reason==AssistantVoiceInterruption.SelectedFocusChanged?"canceled_by_selected_focus":reason==AssistantVoiceInterruption.LanguageChanged?"canceled_by_language_change":"canceled_explicitly");
            acknowledging=false;receivedTranscriptTiming=null;permissionPending=permissionGranted=false;pendingScreenText=null;Coordinator.UserInteraction(focus);activeCue=null;speechStamp=Coordinator.Stamp;speechDirty=false;speech.Cancel(fadeSeconds);UpdateRecordingGain(Coordinator.State);ClearCaption();
            if(wasQuestion&&reason==AssistantVoiceInterruption.SelectedFocusChanged)ShowStatus(Language=="zh"?"所选对象已更改，问题已取消。点语音球重新提问。":"Question canceled because the selected object changed. Tap the sphere to ask again.");
            else if(wasQuestion&&reason==AssistantVoiceInterruption.LanguageChanged)ShowStatus(Language=="zh"?"语言已更改，问题已取消。点语音球重新提问。":"Question canceled because the language changed. Tap the sphere to ask again.");
        }
        public bool RecordModelResponse(AssistantStamp expected)
        {
            if(!Coordinator.IsCurrent(expected)||Coordinator.State.ModelPending||Coordinator.State.LastError!=null)return false;
            ModelResponseReceipt++;TraceVoice("model_response_completed");return true;
        }
        public bool AuthoredCueFinished(string id)=>!string.IsNullOrEmpty(id)&&authoredNarration.Finished(id);
        public bool AuthoredCueCompleted(string id)=>!string.IsNullOrEmpty(id)&&authoredNarration.Completed(id);
        public void RetireAuthoredNarration(string id=null,float fadeSeconds=.15f)
        {
            var cue=Coordinator.State.ActiveSpeech;if(id!=null)authoredNarration.Retire(id);
            if(cue==null||cue.Source==NarrationSource.AgentResponse||id!=null&&cue.Id!=id)return;
            authoredNarration.Retire(cue.Id);Coordinator.UserInteraction();activeCue=null;pendingScreenText=null;speech.Cancel(fadeSeconds);ClearCaption();
        }
        public void BeginTutorialNarrationRun(){RetireAuthoredNarration(fadeSeconds:0);authoredNarration.Reset();}
        public void InterruptScreen(NarrativeScreen screen,long revision,float fadeSeconds=.15f)
        {
            if(currentScreen!=screen||currentScreenRevision!=revision)return;
            anchors.Remove(ScreenCue(screen,revision));currentScreen=null;pendingScreenText=null;
            RetireAuthoredNarration(ScreenCue(screen,revision),fadeSeconds);
        }
        public void SetAnchor(string id,Func<Vector3> anchor){if(string.IsNullOrEmpty(id)||anchor==null)throw new ArgumentException("Invalid narrator anchor");if(anchors.Count>=256&&!anchors.ContainsKey(id))anchors.Clear();anchors[id]=anchor;}
        public bool SpeakAgentResponse(AssistantStamp stamp,string text,string language="en",string actionId=null)
            =>Coordinator.TryStartSpeech(stamp,new NarrationCue("answer:"+stamp.TurnId+":"+stamp.FocusRevision,text,NarrationSource.AgentResponse,SpeechLanguagePolicy.Resolve(text,language),Coordinator.CurrentFocus?.Id,actionId));
        public string ResolveSpeechLanguage(string text,string fallback=null)=>SpeechLanguagePolicy.Resolve(text,fallback??Language);
        /// <summary>One exact cue, with no queue. Success requires an actual completed PCM playback receipt.</summary>
        public async Task<bool> SpeakCueAsync(AssistantStamp stamp,NarrationCue cue,CancellationToken cancellation)
        {
            if(Thread.CurrentThread.ManagedThreadId!=ownerThreadId)throw new InvalidOperationException("Narration must start on the owning application thread");
            cancellation.ThrowIfCancellationRequested();
            if(!speech.CanSpeak(cue.Text,ResolveSpeechLanguage(cue.Text,cue.Language))||Coordinator.State.ActiveSpeech!=null||!Coordinator.IsCurrent(stamp))return false;
            var normalized=new NarrationCue(cue.Id,cue.Text,cue.Source,ResolveSpeechLanguage(cue.Text,cue.Language),cue.FocusId,cue.RequiredActionId);
            var completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Observe(AssistantSnapshot state){if(!state.Stamp.Equals(stamp)){completion.TrySetCanceled();return;}if(state.SpokenCueIds.Contains(cue.Id)){completion.TrySetResult(true);return;}if(state.ActiveSpeech?.Id!=cue.Id)completion.TrySetResult(false);}
            Coordinator.Changed+=Observe;
            try{
                if(!Coordinator.TryStartSpeech(stamp,normalized))return false;
                using var registration=cancellation.Register(()=>{completion.TrySetCanceled(cancellation);speechCancellations.Enqueue((stamp,cue.Id));});
                return await completion.Task;
            }finally{Coordinator.Changed-=Observe;}
        }
        public bool ScreenComplete(NarrativeScreen screen,long revision)
        {
            if(currentScreen!=screen||currentScreenRevision!=revision)return false;
            var state=Coordinator.State;string id=ScreenCue(screen,revision);
            if(state.Listening||state.Phase==AssistantPhase.Thinking||state.Phase==AssistantPhase.Presenting||state.ActiveSpeech!=null&&state.ActiveSpeech.Id!=id)return false;
            return authoredNarration.Completed(id)||state.SpokenCueIds.Contains(id);
        }
        static string ScreenCue(NarrativeScreen screen,long revision)=>screen.NarrationCueId(revision);
        void ScreenPresented(NarrativeScreen screen,long revision,string primary)
        {

            if(owner==null||screen.View!=owner.view||string.IsNullOrWhiteSpace(primary))return;
            if(activeCue!=null&&activeCue!=ScreenCue(screen,revision)&&(Coordinator.State.ActiveSpeech?.Source==NarrationSource.PurpleScreenLine||Coordinator.State.ActiveSpeech?.Source==NarrationSource.HighlightLabel)){UserInteraction();}
            currentScreen=placementScreen=screen;currentScreenRevision=placementScreenRevision=revision;pendingScreenText=authoredNarration.CanStart(ScreenCue(screen,revision))?primary:null;
            var id=ScreenCue(screen,revision);SetAnchor(id,()=>screen.NarrationAnchor);speechDirty=true;
        }
        void ScreenRetired(NarrativeScreen screen)
        {

            if(currentScreen!=screen)return;string id=ScreenCue(screen,currentScreenRevision);currentScreen=null;pendingScreenText=null;anchors.Remove(id);
            if(Coordinator.CurrentFocus?.Id==id)RetireAuthoredNarration(id);
        }
        public bool TryNarrateLabel(string id,string text,Func<Vector3> anchor)
        {
            if(!initialized||!authoredNarration.CanStart(id)||AuthoredPlaybackOwned||speech.FadingOut||string.IsNullOrWhiteSpace(text)||anchor==null||FindObjectsByType<NarrativeScreen>(FindObjectsSortMode.None).Any(screen=>screen.View==owner.view&&screen.Visible)||Coordinator.Phase!=AssistantPhase.Idle)return false;
            var point=anchor();SetAnchor(id,anchor);var focus=new AssistantFocus(id,text,AssistantTargetKind.Ui,new AssistantVector3(point.x,point.y,point.z));
            if(!Coordinator.TrySetFocus(Coordinator.Stamp,focus,out var updated))return false;
            bool admitted=!speech.CanSpeak(text,ResolveSpeechLanguage(text))||Coordinator.TryStartSpeech(updated,new NarrationCue(id,text,NarrationSource.HighlightLabel,ResolveSpeechLanguage(text),id));if(admitted)authoredNarration.Prepare(id);return admitted;
        }
        public bool TryNarrateTutorialAssistant(string id,string text)
        {
            if(!initialized||!authoredNarration.CanStart(id)||AuthoredPlaybackOwned||speech.FadingOut||string.IsNullOrWhiteSpace(id)||!speech.CanSpeak(text,ResolveSpeechLanguage(text))||Coordinator.Phase!=AssistantPhase.Idle)return false;
            // The label follows the sphere; its narration must not send the sphere toward that label.
            if(!Coordinator.TrySetFocus(Coordinator.Stamp,new AssistantFocus(id,text,AssistantTargetKind.Ui),out var stamp))return false;
            bool admitted=Coordinator.TryStartSpeech(stamp,new NarrationCue(id,text,NarrationSource.HighlightLabel,ResolveSpeechLanguage(text),id));if(admitted)authoredNarration.Prepare(id);return admitted;
        }
        void LabelPresented(FeatureAnnotation label)
        {if(label.NarrateOnPresentation&&owner!=null&&label.View==owner.view)TryNarrateLabel("annotation:"+label.GetInstanceID(),label.Title,()=>label.NarrationAnchor);}
        void LabelRetired(FeatureAnnotation label)
        {
            string id="annotation:"+label.GetInstanceID();anchors.Remove(id);
            if(Coordinator.CurrentFocus?.Id==id){UserInteraction(new AssistantFocus("idle","Narrator",AssistantTargetKind.Idle));}
        }
        public void ActivateVoice()
        {
            if(!VoiceActivationAllowed){ShowStatus(Language=="zh"?"完成或跳过教程后，就可以向我提问。":UiLocalization.Text("Finish or skip the tour, then you can ask me questions."));return;}
            var action=AssistantVoiceActivationPolicy.Resolve(permissionPending,Coordinator.State.Listening,speech.Transcribing,Coordinator.State.ModelPending,Coordinator.State.ActiveSpeech?.Source==NarrationSource.AgentResponse&&!Coordinator.State.SpeechPlaying);
            if(action==AssistantVoiceActivation.CancelPermission){permissionPending=permissionGranted=false;Coordinator.Cancel();speech.Cancel();EndVoiceRequest("permission_canceled");ShowStatus(Language=="zh"?"已取消语音请求。":"Voice request canceled.");return;}
            if(action==AssistantVoiceActivation.AwaitResult){ShowStatus(speech.Transcribing?(Language=="zh"?"正在识别你的问题…":UiLocalization.Text("Understanding your question")):(Language=="zh"?"正在思考…":"Thinking…"),90);TraceVoice("stop_tap_preserves_processing");return;}
            if(action==AssistantVoiceActivation.FinishCapture){
                if(speech.Listening){speech.FinishListening();ShowStatus(Language=="zh"?"正在结束录音…":"Finishing recording…",6);TraceVoice("stop_tap");}
                else FailVoiceProgress(Language=="zh"?"录音意外停止，请重试。":"Recording stopped unexpectedly. Please try again.");
                return;
            }
            InterruptVoice(reason:AssistantVoiceInterruption.NewQuestion);if(!SpeechReady){ReportFailure(SpeechStatus);return;}if(owner.AssistantAgent?.Ready!=true){ReportFailure(UiLocalization.Text("The assistant model provider is unavailable in this build."));return;}
            UtteranceReference reference=null;try{reference=CaptureReference?.Invoke();}catch(Exception){TraceVoice("reference_unavailable");}
            AssistantStamp stamp;try{stamp=Coordinator.BeginListening(reference);}catch(ArgumentException){stamp=Coordinator.BeginListening();TraceVoice("stale_reference_recovered");}
            voiceRequestStamp=stamp;voiceRequestActive=true;voiceRequestStage="requested";voiceStageDeadline=Time.realtimeSinceStartupAsDouble+10;TraceVoice("requested");
            speechStamp=stamp;activeCue=null;speechDirty=false;
#if UNITY_ANDROID && !UNITY_EDITOR
            const string microphone="android.permission.RECORD_AUDIO";
            if(!UnityEngine.Android.Permission.HasUserAuthorizedPermission(microphone)){
                permissionPending=true;permissionGranted=false;permissionStamp=stamp;permissionDeadline=Time.realtimeSinceStartupAsDouble+90;ShowStatus(Language=="zh"?"请允许麦克风访问。":"Allow microphone access to start listening.",90);var callbacks=new UnityEngine.Android.PermissionCallbacks();
                callbacks.PermissionGranted+=_=>{if(permissionPending&&permissionStamp.Equals(stamp)&&Coordinator.IsCurrent(stamp)){permissionGranted=true;TryStartPermissionCapture();}};
                callbacks.PermissionDenied+=_=>PermissionCaptureFailed(stamp,UiLocalization.Text("Microphone permission is required"));
                callbacks.PermissionDeniedAndDontAskAgain+=_=>PermissionCaptureFailed(stamp,UiLocalization.Text("Enable microphone access in headset settings to use voice"));
                UnityEngine.Android.Permission.RequestUserPermission(microphone,callbacks);return;
            }
#endif
            if(!permissionPending)BeginCapture();
        }
        void BeginCapture(){ShowStatus(Language=="zh"?"正在聆听… 再点一次即可完成。":UiLocalization.Text("Listening… Tap again to finish."),35);speech.StartListening();}
        void PermissionCaptureFailed(AssistantStamp stamp,string reason){if(!permissionPending||!permissionStamp.Equals(stamp)||!Coordinator.IsCurrent(stamp))return;permissionPending=permissionGranted=false;Coordinator.Cancel();speech.Cancel();ReportFailure(reason);}
        void TryStartPermissionCapture(){
            if(permissionPending&&!Coordinator.IsCurrent(permissionStamp)){permissionPending=permissionGranted=false;return;}
            if(!permissionPending||!permissionGranted||focusLost||applicationPaused)return;
            var stamp=permissionStamp;permissionPending=permissionGranted=false;
            if(Coordinator.IsCurrent(stamp)&&isActiveAndEnabled&&VoiceActivationAllowed)BeginCapture();
            else if(Coordinator.IsCurrent(stamp)){Coordinator.Cancel();speech.Cancel();ClearCaption();}
        }
        void FailVoiceProgress(string reason){
            var stamp=Coordinator.Stamp;speech.Cancel();permissionPending=permissionGranted=false;acknowledging=false;activeCue=null;Coordinator.TryFail(stamp,reason);EndVoiceRequest("failed_progress");ReportFailure(reason);
        }
        void ObserveVoiceProgress(){
            if(!voiceRequestActive)return;
            if(!SameVoiceTurn){EndVoiceRequest("retired_turn");return;}
            var state=Coordinator.State;if(state.LastError!=null){EndVoiceRequest("failed");return;}string stage;double limit;
            if(permissionPending){stage="permission";limit=91;}
            else if(speech.Listening){stage=speech.CaptureStage;limit=speech.FinishRequested?6:stage=="starting"?9:36;}
            else if(speech.Transcribing){stage="transcribing";limit=91;}
            else if(state.ModelPending){stage="model";limit=95;}
            else if(state.ActiveSpeech?.Source==NarrationSource.AgentResponse){stage=state.SpeechPlaying?"playback":"speech_start";limit=state.SpeechPlaying?180:80;}
            else if(speech.FadingOut){stage="capture_fade";limit=2;}
            else{stage="missing_progress";limit=2;}
            double now=Time.realtimeSinceStartupAsDouble;
            if(stage!=voiceRequestStage){voiceRequestStage=stage;voiceStageStarted=now;voiceProcessingShown=false;voiceStageDeadline=now+limit;TraceVoice(stage);}
            if(stage=="model"&&!voiceProcessingShown&&now-voiceStageStarted>=6){voiceProcessingShown=true;ShowStatus(Language=="zh"?"正在查看录制内容，请稍等…":state.Recording!=null?"I’m checking the recording. This may take a moment…":"I’m thinking about your question. This may take a moment…",90);}
            if(now>voiceStageDeadline)FailVoiceProgress(Language=="zh"?"语音请求超时，请重试。":"The voice request timed out. Please try again.");
        }
        public bool Raycast(Ray ray,out float distance){distance=float.PositiveInfinity;return SphereInteractionAllowed&&isActiveAndEnabled&&orb!=null&&orb.Raycast(ray,out distance);}
        public void SetSphereHover(bool hovered)=>SetSphereHover(hovered ? 1f : 0f);
        public void SetSphereHover(float strength)=>HoverStrength=SphereInteractionAllowed?Mathf.Clamp01(strength):0;
        public void ActivateSphere()
        {
            if(!SphereActivationAdmitted)return;SphereActivationReceipt++;
            bool completedTutorial=owner.Onboarding?.CompleteAssistantActivation()==true;
#if UNITY_EDITOR
            if(!completedTutorial||!PresentationTime.Capturing)ActivateVoice();
#else
            ActivateVoice();
#endif
        }
        public void ReserveUiSurface(Transform context,Rect bounds,Matrix4x4 world,bool intended)=>orb?.ReserveUiSurface(context,bounds,world,intended);
        public bool UiSurfaceRevealReady(Transform context)=>orb==null||orb.UiSurfaceRevealReady(context);
        void SelectSeat(PlacementKind kind,string identity,Transform frame)
        {
            if(seat.Kind!=kind||seat.Owner!=identity){
                seat.Kind=kind;seat.Owner=identity;seat.LocalDragOffset=Vector3.zero;seat.Dragging=false;
                orb.UseAutomaticPlacement();orb.ResetPlacementContext();
            }
            seat.Frame=frame;
        }
        void AnchorSeat(Vector3 anchor,out Vector3? target)
        {
            seat.WorldAnchor=anchor;
            target=anchor+(seat.Frame!=null?seat.Frame.TransformVector(seat.LocalDragOffset):seat.LocalDragOffset);
        }
        public void BeginSpherePlacement(){
            ResolvePresentedTarget(out var target,out var exact);orb.Recompose(target,exact,presentationRevision);
            seat.Dragging=true;
            seat.LocalDragOffset=seat.Frame!=null?seat.Frame.InverseTransformVector(SpherePosition-seat.WorldAnchor):SpherePosition-seat.WorldAnchor;
        }
        public void MoveSpherePlacement(Vector3 world){if(seat.Dragging&&float.IsFinite(world.sqrMagnitude))seat.LocalDragOffset=seat.Frame!=null?seat.Frame.InverseTransformVector(world-seat.WorldAnchor):world-seat.WorldAnchor;}
        public void EndSpherePlacement(){seat.Dragging=false;}
        void Update()
        {
            if(!initialized||owner==null)return;
            if(permissionPending&&Time.realtimeSinceStartupAsDouble>permissionDeadline)PermissionCaptureFailed(permissionStamp,Language=="zh"?"麦克风授权超时，请重试。":"Microphone permission timed out. Please try again.");
            TryStartPermissionCapture();
            if(!VoiceActivationAllowed&&(permissionPending||speech.Listening||speech.Transcribing||Coordinator.State.ModelPending||Coordinator.State.ActiveSpeech?.Source==NarrationSource.AgentResponse)){permissionPending=permissionGranted=false;Coordinator.Cancel();speech.Cancel();ClearCaption();}
            for(int i=0;i<8&&speechCancellations.TryDequeue(out var canceled);i++)if(Coordinator.IsCurrent(canceled.Stamp)&&Coordinator.State.ActiveSpeech?.Id==canceled.CueId){Coordinator.UserInteraction();speech.Cancel();ClearCaption();}
            var session=owner.Session;long source=session?.SourceGeneration??-1;string store=(string)session?.Recording?["store_id"];
            // Facts can arrive after the recording opens. Enrich an idle source without
            // retiring a question asked while it was loading; a real source switch still
            // retires the old turn immediately. Use the same presented frame as agent tools.
            var facts=owner.AssistantCurrentRecordingFacts();
            bool sourceFactsArrived=Coordinator.State.Recording==null&&facts!=null&&!AssistantVoiceInteractionPolicy.PreserveQuestion(voiceRequestActive,permissionPending,Coordinator.State.Listening,Coordinator.State.ModelPending,Coordinator.State.ActiveSpeech?.Source==NarrationSource.AgentResponse);
            if(sourceOwner!=session||observedSource!=source||observedStore!=store||sourceFactsArrived){sourceOwner=session;observedSource=source;observedStore=store;anchors.Clear();
                if(voiceRequestActive)EndVoiceRequest("canceled_by_source_change");OpenNarrationSource(facts);
            }
            speech.Pump(PresentationTime.DeltaTime);ObserveVoiceProgress();
            if(currentScreen!=null&&currentScreen.Visible&&pendingScreenText==null&&Coordinator.State.ActiveSpeech==null&&authoredNarration.CanStart(ScreenCue(currentScreen,currentScreenRevision))&&!Coordinator.State.SpokenCueIds.Contains(ScreenCue(currentScreen,currentScreenRevision)))pendingScreenText=currentScreen.Text;
            UpdateRecordingGain(Coordinator.State);
            if(speech.Listening&&!string.IsNullOrWhiteSpace(speech.PartialTranscript))ShowTranscript(speech.PartialTranscript);
            if(!string.IsNullOrWhiteSpace(pendingScreenText)&&currentScreen!=null&&currentScreen.Visible&&!speech.FadingOut&&Coordinator.Phase==AssistantPhase.Idle&&Coordinator.State.ActiveSpeech==null){
                string id=ScreenCue(currentScreen,currentScreenRevision);var point=currentScreen.NarrationAnchor;
                if(Coordinator.CurrentFocus?.Id!=id){SetAnchor(id,()=>currentScreen!=null?currentScreen.NarrationAnchor:point);Coordinator.TrySetFocus(Coordinator.Stamp,new AssistantFocus(id,pendingScreenText,AssistantTargetKind.Ui,new AssistantVector3(point.x,point.y,point.z)),out _);}
                // Speech and text reveal share the actual playback start; orb travel never delays narration.
                if(authoredNarration.CanStart(id)&&Coordinator.CurrentFocus?.Id==id&&speech.CanSpeak(pendingScreenText,ResolveSpeechLanguage(pendingScreenText))&&Coordinator.TryStartSpeech(Coordinator.Stamp,new NarrationCue(id,pendingScreenText,NarrationSource.PurpleScreenLine,ResolveSpeechLanguage(pendingScreenText),id))){authoredNarration.Prepare(id);pendingScreenText=null;}
                else if(!speech.CanSpeak(pendingScreenText,ResolveSpeechLanguage(pendingScreenText)))currentScreen.BeginNarrationReveal(currentScreenRevision);
            }
            if(speechDirty&&!speech.FadingOut){speechDirty=false;var state=Coordinator.State;var cue=state.ActiveSpeech;
                if(activeCue!=cue?.Id||!speechStamp.Equals(state.Stamp)){acknowledging=false;speech.Cancel();activeCue=cue?.Id;speechStamp=state.Stamp;
                    if(cue!=null&&!speech.Speak(cue.Text,cue.Language)&&Coordinator.IsCurrent(state.Stamp)&&Coordinator.State.ActiveSpeech?.Id==cue.Id){activeCue=null;Coordinator.TryFail(state.Stamp,SpeechStatus);}
                }
            }
        }
        void OpenNarrationSource(AssistantRecordingFacts facts)
        {
            var previous=Coordinator.State;var cue=AuthoredPlaybackOwned?previous.ActiveSpeech:null;
            bool outputOwned=cue!=null&&activeCue==cue.Id&&speech.PlaybackOrigin=="authored";
            Coordinator.OpenSource(++sourceSerial,facts);
            if(cue!=null){
                if(cue.FocusId!=null&&previous.Focus!=null)Coordinator.TrySetFocus(Coordinator.Stamp,previous.Focus,out _);
                if(Coordinator.TryStartSpeech(Coordinator.Stamp,cue)){
                    if(outputOwned){activeCue=cue.Id;speechStamp=Coordinator.Stamp;if(previous.SpeechPlaying)Coordinator.TrySpeechPlaybackStarted(speechStamp,cue.Id);}
                    return;
                }
            }
            speech.Cancel();activeCue=null;ClearCaption();
        }
        void UpdateRecordingGain(AssistantSnapshot state)=>owner?.AudioRenderer?.SetExternalGain(speech?.Listening==true?0:state.SpeechPlaying||acknowledging||speech?.FadingOut==true?.18f:1);
        void LateUpdate()=>AdvanceVisuals(PresentationTime.DeltaTime,speech?.Envelope??0);
        void OnEnable(){Application.onBeforeRender+=BeforeRender;}
        [BeforeRenderOrder(1200)]void BeforeRender(){if(initialized&&owner?.view!=null){ResolvePresentedTarget(out var target,out var reading);orb.Recompose(target,reading,presentationRevision);ComposeVisualAttachments();}}
        void ResolvePresentedTarget(out Vector3? target,out bool reading)
        {
            orb.ConfigureUiGroup(CaptionReservedWorldSize,owner.Onboarding?.SkipShouldBeVisible==true);
            target=null;reading=true;orb.SetAuthoredText(null);
            // Placement belongs to visible UI, independently of voice/focus ownership.
            if(placementScreen!=null&&placementScreen.Visible&&placementScreen.TryContentBounds(out var textFrame,out var textBounds)){
                string context="text:"+placementScreen.GetInstanceID()+":"+placementScreenRevision;
                SelectSeat(PlacementKind.AuthoredText,context,textFrame);
                orb.SetAuthoredText(placementScreen.transform);
                if(placementScreen.TryReadingPosition(0,out var textAnchor)||orb.TryTextAnchor(textFrame,textBounds,false,out textAnchor))AnchorSeat(textAnchor,out target);
                SetPresentedBinding(context);return;
            }
            orb.SetAuthoredText(null);
            if(owner.Onboarding!=null&&owner.Onboarding.TryPlacementText(out var guidanceFrame,out var guidanceBounds,out var guidanceIdentity)){
                string context="text:"+guidanceIdentity;SelectSeat(PlacementKind.AuthoredText,context,guidanceFrame);
                if(orb.TryTextAnchor(guidanceFrame,guidanceBounds,false,out var guidanceAnchor))AnchorSeat(guidanceAnchor,out target);
                SetPresentedBinding(context);return;
            }
            var menu=owner.ConnectionWizard;var canvas=menu!=null?menu.GetComponent<Canvas>():null;
            if(menu?.PresentationOpen==true&&canvas!=null&&canvas.isActiveAndEnabled){
                string context="menu:"+menu.GetInstanceID();SelectSeat(PlacementKind.Menu,context,menu.transform);
                if(orb.TryMenuAnchor(menu.transform,seat.LocalDragOffset.sqrMagnitude<.000001f&&!seat.Dragging,out var menuAnchor))AnchorSeat(menuAnchor,out target);
                SetPresentedBinding(context);return;
            }
            // Session identity is stable while recording facts are enriched and
            // panels load/hide. Voice coordinator revisions do not own this seat.
            if(owner.Session!=null||owner.Ready){
                string context="recording:"+(owner.Session!=null?System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(owner.Session):owner.GetInstanceID())+":"+(owner.Session?.SourceGeneration??0);
                SelectSeat(PlacementKind.Recording,context,owner.motion!=null?owner.motion.transform:null);
                if(orb.TryRecordingAnchor(owner.motion,seat.LocalDragOffset.sqrMagnitude<.000001f&&!seat.Dragging,out var recordingFrame,out var recordingAnchor)){
                    seat.Frame=recordingFrame;AnchorSeat(recordingAnchor,out target);
                }else {
                    // No UI yet: preserve this view's initial world slot, never
                    // inherit a menu/text destination or derive it from the head.
                    var initial=orb.StartupPosition(owner.view);
                    AnchorSeat(initial,out target);
                }
                SetPresentedBinding(context);return;
            }
            SelectSeat(PlacementKind.Startup,"startup",null);
            AnchorSeat(orb.StartupPosition(owner.view),out target);SetPresentedBinding("startup");
        }
        void SetPresentedBinding(string binding){if(presentedTarget!=binding){presentedTarget=binding;presentationRevision++;}}
        /// <summary>Integrate once per presentation frame; BeforeRender only recomposes attachment to the latest target.</summary>
        public void AdvanceVisuals(float deltaTime,float speechEnvelope)
        {
            if(!initialized||owner?.view==null)return;
            ResolvePresentedTarget(out var target,out var reading);
            var state=Coordinator.Phase;bool selected=state==AssistantPhase.Listening||state==AssistantPhase.Thinking||state==AssistantPhase.Presenting||state==AssistantPhase.PreparingSpeech||state==AssistantPhase.Speaking;
            orb.EntranceScale=owner.Onboarding?.Step==TutorialStep.Boot?Mathf.SmoothStep(0,1,owner.Onboarding.StepSeconds/2f):1;
            orb.Advance(owner.view,target,deltaTime,speechEnvelope,owner.ReducedMotion,selected,HoverStrength,reading,presentationRevision);
            ComposeVisualAttachments();
        }
        void ComposeVisualAttachments()
        {
            captions.ReserveSkipSlot=owner.Onboarding?.SkipShouldBeVisible==true;
            captions.Advance(owner.view,Coordinator.State.SpeechPlaying,SpherePosition,orb.VisualRadius);
            owner.Onboarding?.RefreshAssistantAttachment();
            // Refresh world destinations only; this callback never integrates,
            // rebases, or writes the sphere position during rendering.
            orb.RefreshUiSafety(captions.VisibleFrame,owner.Onboarding?.VisibleSkipFrame);
        }
        void OnApplicationPause(bool paused){applicationPaused=paused;if(paused)Suspend(true);else{if(!focusLost)speech?.ResumeAuthored();TryStartPermissionCapture();}}
        void OnApplicationFocus(bool focus){focusLost=!focus;if(!focus)Suspend(true);else{if(!applicationPaused)speech?.ResumeAuthored();TryStartPermissionCapture();}}
        void Suspend(bool preservePermission=false){
            if(!initialized)return;owner?.GetComponent<TimelinePointerInput>()?.CancelCapturedInput();HoverStrength=0;
            if(preservePermission&&AuthoredPlaybackOwned&&speech.PauseAuthored())return;
            // The OS permission sheet may temporarily remove application focus. Keep only its explicit pending request.
            if(preservePermission&&permissionPending){speech.Cancel();return;}
            permissionPending=permissionGranted=false;Coordinator.Cancel();speech.Cancel();if(voiceRequestActive)EndVoiceRequest("canceled_by_app_suspension");ClearCaption();
        }
        void OnDisable(){Application.onBeforeRender-=BeforeRender;Suspend();}
        void LanguageChanged(){Language=UiLocalization.SpeechLanguage;InterruptVoice(reason:AssistantVoiceInterruption.LanguageChanged);}
        void OnDestroy()
        {
            UiLocalization.Changed-=LanguageChanged;NarrativeScreen.PrimaryPresented-=ScreenPresented;NarrativeScreen.Retired-=ScreenRetired;FeatureAnnotation.LabelPresented-=LabelPresented;FeatureAnnotation.Retired-=LabelRetired;
            speech?.Dispose();orb?.Dispose();captions?.Dispose();if(Active==this)Active=null;
        }
    }
}
