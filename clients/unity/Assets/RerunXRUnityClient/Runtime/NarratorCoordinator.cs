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
        public string SpeechStatus=>packInstalling?"Preparing local voice":speech?.Status??"Voice unavailable";
        public bool SpeechReady=>speech?.Ready==true;
        public LocalSpeechTranscriptTiming LastTranscriptTiming=>speech?.LastTranscriptTiming;
        public bool Hovered { get; private set; }
        public bool Captured { get; private set; }
        public Vector3 SpherePosition=>orb!=null?orb.Position:transform.position;
        public float SphereScale=>orb?.Scale??1;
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
        readonly List<RectTransform> protectedUi=new List<RectTransform>();
        readonly Dictionary<string,Func<Vector3>> anchors=new Dictionary<string,Func<Vector3>>();
        readonly Dictionary<string,Func<Bounds>> subjects=new Dictionary<string,Func<Bounds>>();
        WorkspacePresenter owner;NarratorOrbPresenter orb;NarratorCaptionPresenter captions;LocalSpeechClient speech;
        RerunXRSession sourceOwner;long observedSource=-1,sourceSerial;
        string observedStore,activeCue,completedScreen;AssistantStamp speechStamp;
        NarrativeScreen currentScreen;long currentScreenRevision;string pendingScreenText;
        CancellationTokenSource packLifetime=new CancellationTokenSource();
        bool packInstalling;
        public async System.Threading.Tasks.Task InstallSpeechPackAsync(AssistantServiceClient service,CancellationToken cancellation)
        {
            var configuration=Resources.Load<TextAsset>("RerunXR/SpeechPack");if(configuration==null)throw new InvalidOperationException("Voice manifest identity is missing");string hash=(string)JObject.Parse(configuration.text)["manifest_sha256"];
            using var linked=CancellationTokenSource.CreateLinkedTokenSource(cancellation,packLifetime.Token);
            packInstalling=true;try{var root=await LocalSpeechPackInstaller.InstallFromPairedHostAsync(service,hash,text=>ShowStatus(text),linked.Token);linked.Token.ThrowIfCancellationRequested();speech.Configure(root,hash);}finally{packInstalling=false;}
        }
        float nextUiCollection;bool initialized,speechDirty,permissionPending;
        AssistantStamp lastUiStamp;AssistantPhase lastUiPhase;
        readonly ConcurrentQueue<(AssistantStamp Stamp,string CueId)> speechCancellations=new ConcurrentQueue<(AssistantStamp,string)>();
        int ownerThreadId;
        public void Initialize(WorkspacePresenter presenter)
        {
            if(initialized)return;initialized=true;owner=presenter;Active=this;ownerThreadId=Thread.CurrentThread.ManagedThreadId;
            orb=new NarratorOrbPresenter(transform);captions=new NarratorCaptionPresenter(transform);speech=new LocalSpeechClient(orb.AudioOutput);
            speech.Transcript+=text=>{Language=SpeechLanguagePolicy.Resolve(text,Language);ShowTranscript(text);var stamp=Coordinator.Stamp;if(Coordinator.TryTranscriptReady(stamp))TranscriptReady?.Invoke(text,stamp);};
            speech.PlaybackStarted+=()=>{if(activeCue!=null){Coordinator.TrySpeechPlaybackStarted(speechStamp,activeCue);if(currentScreen!=null&&activeCue==ScreenCue(currentScreen,currentScreenRevision))currentScreen.BeginNarrationReveal(currentScreenRevision);}};
            speech.PlaybackSegmentStarted+=text=>{if(activeCue!=null&&Coordinator.State.SpeechPlaying)ShowStatus(text,60);};
            speech.PlaybackPaused+=()=>{if(activeCue!=null)Coordinator.TrySpeechPlaybackPaused(speechStamp,activeCue);ClearCaption();};
            speech.Completed+=()=>{var cue=activeCue;if(cue!=null){completedScreen=cue;Coordinator.TryFinishSpeech(speechStamp,cue);activeCue=null;ClearCaption();}};
            speech.Failed+=reason=>{var cue=activeCue;activeCue=null;if(cue!=null)completedScreen=cue;Coordinator.TryFail(Coordinator.Stamp,reason);ReportFailure(reason);};
            Coordinator.Changed+=state=>{speechDirty=true;if(state.ActiveSpeech==null&&activeCue!=null)ClearCaption();if(!lastUiStamp.Equals(state.Stamp)||lastUiPhase!=state.Phase){nextUiCollection=0;lastUiStamp=state.Stamp;lastUiPhase=state.Phase;}UpdateRecordingGain(state);};
            NarrativeScreen.PrimaryPresented+=ScreenPresented;NarrativeScreen.Retired+=ScreenRetired;
            FeatureAnnotation.LabelPresented+=LabelPresented;FeatureAnnotation.Retired+=LabelRetired;
            foreach(var screen in GetComponentsInChildren<NarrativeScreen>(true))if(screen.Visible)ScreenPresented(screen,screen.NarrationRevision,screen.Text);
            // The build contains no credentials or model weights. A pinned pack can be supplied separately.
            var configuration=Resources.Load<TextAsset>("RerunXR/SpeechPack");if(configuration!=null){try{var value=JObject.Parse(configuration.text);ConfigureSpeechPack((string)value["path"],(string)value["manifest_sha256"]);}catch(Exception){Failed?.Invoke("Local voice configuration is invalid");}}
            owner.InitializeAssistantAgent();
        }
        public void ShowStatus(string text,float seconds=8){nextUiCollection=0;captions?.Show(text,seconds);}
        public void ShowTranscript(string text)=>ShowStatus((Language=="zh"?"你：":"You: ")+text);
        void ClearCaption()=>captions?.Clear();
        void ReportFailure(string reason){ShowStatus(reason);Failed?.Invoke(reason);}
        public async void ConfigureSpeechPack(string path,string expectedManifestSha256)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            packLifetime.Cancel();packLifetime.Dispose();packLifetime=new CancellationTokenSource();var cancellation=packLifetime.Token;
            try{if(string.IsNullOrEmpty(path)){path=LocalSpeechPackInstaller.InstalledRoot();if(!System.IO.File.Exists(System.IO.Path.Combine(path,"manifest.json")))return;}cancellation.ThrowIfCancellationRequested();speech.Configure(path,expectedManifestSha256);await System.Threading.Tasks.Task.CompletedTask;}
            catch(OperationCanceledException){}catch(Exception){if(!cancellation.IsCancellationRequested)ReportFailure("Local voice pack is unavailable. Reconnect to the paired host.");}
#else
            speech.Configure(path,expectedManifestSha256);await System.Threading.Tasks.Task.CompletedTask;
#endif
        }
        public void UserInteraction(AssistantFocus focus=null){if(!initialized)return;permissionPending=false;pendingScreenText=null;Coordinator.UserInteraction(focus);speech.Cancel();Captured=false;ClearCaption();}
        public void SetAnchor(string id,Func<Vector3> anchor){if(string.IsNullOrEmpty(id)||anchor==null)throw new ArgumentException("Invalid narrator anchor");if(anchors.Count>=256&&!anchors.ContainsKey(id))anchors.Clear();anchors[id]=anchor;}
        public void SetProtectedSubject(string id,Func<Bounds> bounds){if(string.IsNullOrEmpty(id)||bounds==null)throw new ArgumentException("Invalid subject bounds");if(subjects.Count>=256&&!subjects.ContainsKey(id))subjects.Clear();subjects[id]=bounds;}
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
            if(currentScreen!=screen||currentScreenRevision!=revision)return true;
            var state=Coordinator.State;string id=ScreenCue(screen,revision);
            if(state.Listening||state.Phase==AssistantPhase.Thinking||state.Phase==AssistantPhase.Presenting||state.ActiveSpeech!=null&&state.ActiveSpeech.Id!=id)return false;
            return completedScreen==id||pendingScreenText==null&&state.ActiveSpeech?.Id!=id;
        }
        static string ScreenCue(NarrativeScreen screen,long revision)=>"screen:"+screen.GetInstanceID()+":"+revision;
        void ScreenPresented(NarrativeScreen screen,long revision,string primary)
        {
            nextUiCollection=0;
            if(owner==null||screen.View!=owner.view||string.IsNullOrWhiteSpace(primary))return;
            if(activeCue!=null&&activeCue!=ScreenCue(screen,revision)&&(Coordinator.State.ActiveSpeech?.Source==NarrationSource.PurpleScreenLine||Coordinator.State.ActiveSpeech?.Source==NarrationSource.HighlightLabel)){Coordinator.UserInteraction();speech.Cancel();activeCue=null;}
            currentScreen=screen;currentScreenRevision=revision;pendingScreenText=primary;
            var id=ScreenCue(screen,revision);SetAnchor(id,()=>screen.NarrationAnchor);speechDirty=true;
        }
        void ScreenRetired(NarrativeScreen screen)
        {
            nextUiCollection=0;
            if(currentScreen!=screen)return;string id=ScreenCue(screen,currentScreenRevision);currentScreen=null;pendingScreenText=null;anchors.Remove(id);
            if(Coordinator.CurrentFocus?.Id==id){Coordinator.UserInteraction(new AssistantFocus("idle","Narrator",AssistantTargetKind.Idle));speech.Cancel();activeCue=null;}
        }
        public bool TryNarrateLabel(string id,string text,Func<Vector3> anchor)
        {
            if(!initialized||string.IsNullOrWhiteSpace(text)||anchor==null||FindObjectsByType<NarrativeScreen>(FindObjectsSortMode.None).Any(screen=>screen.View==owner.view&&screen.Visible)||Coordinator.Phase!=AssistantPhase.Idle)return false;
            SetAnchor(id,anchor);var point=anchor();var focus=new AssistantFocus(id,text,AssistantTargetKind.Ui,new AssistantVector3(point.x,point.y,point.z));
            if(!Coordinator.TrySetFocus(Coordinator.Stamp,focus,out var updated))return false;
            return !speech.CanSpeak(text,ResolveSpeechLanguage(text))||Coordinator.TryStartSpeech(updated,new NarrationCue(id,text,NarrationSource.HighlightLabel,ResolveSpeechLanguage(text),id));
        }
        void LabelPresented(FeatureAnnotation label)
        {if(label.NarrateOnPresentation&&owner!=null&&label.View==owner.view)TryNarrateLabel("annotation:"+label.GetInstanceID(),label.Title,()=>label.NarrationAnchor);}
        void LabelRetired(FeatureAnnotation label)
        {
            string id="annotation:"+label.GetInstanceID();anchors.Remove(id);
            if(Coordinator.CurrentFocus?.Id==id){Coordinator.UserInteraction(new AssistantFocus("idle","Narrator",AssistantTargetKind.Idle));speech.Cancel();}
        }
        public void ActivateVoice()
        {
            if(Coordinator.Phase==AssistantPhase.Listening){speech.FinishListening();return;}
            UserInteraction();if(!SpeechReady){ReportFailure(SpeechStatus);return;}
            var stamp=Coordinator.BeginListening(CaptureReference?.Invoke());
            speechStamp=stamp;activeCue=null;speechDirty=false;
#if UNITY_ANDROID && !UNITY_EDITOR
            const string microphone="android.permission.RECORD_AUDIO";
            if(!UnityEngine.Android.Permission.HasUserAuthorizedPermission(microphone)){
                permissionPending=true;var callbacks=new UnityEngine.Android.PermissionCallbacks();
                callbacks.PermissionGranted+=_=>{permissionPending=false;if(Coordinator.IsCurrent(stamp)&&isActiveAndEnabled)speech.StartListening();};
                callbacks.PermissionDenied+=_=>{permissionPending=false;if(Coordinator.IsCurrent(stamp)){Coordinator.Cancel();ReportFailure("Microphone permission is required");}};
                callbacks.PermissionDeniedAndDontAskAgain+=_=>{permissionPending=false;if(Coordinator.IsCurrent(stamp)){Coordinator.Cancel();ReportFailure("Enable microphone access in headset settings to use voice");}};
                UnityEngine.Android.Permission.RequestUserPermission(microphone,callbacks);return;
            }
#endif
            if(!permissionPending){ShowStatus(Language=="zh"?"正在聆听… 再点一次即可完成。":"Listening… Tap again to finish.",30);speech.StartListening();}
        }
        public bool Raycast(Ray ray,out float distance){distance=float.PositiveInfinity;return isActiveAndEnabled&&orb!=null&&orb.Raycast(ray,out distance);}
        public bool Pointer(Ray ray,bool pressed,bool held)
        {
            Hovered=Raycast(ray,out _);if(pressed&&Hovered){Captured=true;ActivateVoice();}if(!held)Captured=false;return Hovered||Captured;
        }
        public void ClearPointer(){Hovered=false;Captured=false;}
        void Update()
        {
            if(!initialized||owner==null)return;
            for(int i=0;i<8&&speechCancellations.TryDequeue(out var canceled);i++)if(Coordinator.IsCurrent(canceled.Stamp)&&Coordinator.State.ActiveSpeech?.Id==canceled.CueId){Coordinator.UserInteraction();speech.Cancel();ClearCaption();}
            var session=owner.Session;long source=session?.SourceGeneration??-1;string store=(string)session?.Recording?["store_id"];
            if(sourceOwner!=session||observedSource!=source||observedStore!=store){sourceOwner=session;observedSource=source;observedStore=store;anchors.Clear();subjects.Clear();AssistantRecordingFacts facts=null;
                if(!string.IsNullOrEmpty(store)&&!string.IsNullOrEmpty(session?.Timeline.Current.timeline))facts=new AssistantRecordingFacts(store,session.Timeline.Current.timeline,session.Timeline.Current.t,presentedRevision:Math.Max(0,session.PresentationSceneRevision));
                Coordinator.OpenSource(++sourceSerial,facts);speech.Cancel();activeCue=null;ClearCaption();
            }
            speech.Pump(PresentationTime.DeltaTime);
            UpdateRecordingGain(Coordinator.State);
            if(speech.Listening&&!string.IsNullOrWhiteSpace(speech.PartialTranscript))ShowTranscript(speech.PartialTranscript);
            if(!string.IsNullOrWhiteSpace(pendingScreenText)&&currentScreen!=null&&currentScreen.Visible&&(Coordinator.Phase==AssistantPhase.Idle||Coordinator.Phase==AssistantPhase.Error)&&Coordinator.State.ActiveSpeech==null){
                string id=ScreenCue(currentScreen,currentScreenRevision);var point=currentScreen.NarrationAnchor;
                if(Coordinator.CurrentFocus?.Id!=id){SetAnchor(id,()=>currentScreen!=null?currentScreen.NarrationAnchor:point);Coordinator.TrySetFocus(Coordinator.Stamp,new AssistantFocus(id,pendingScreenText,AssistantTargetKind.Ui,new AssistantVector3(point.x,point.y,point.z)),out _);}
                // Speech and text reveal share the actual playback start; orb travel never delays narration.
                if(Coordinator.CurrentFocus?.Id==id&&speech.CanSpeak(pendingScreenText,ResolveSpeechLanguage(pendingScreenText))&&Coordinator.TryStartSpeech(Coordinator.Stamp,new NarrationCue(id,pendingScreenText,NarrationSource.PurpleScreenLine,ResolveSpeechLanguage(pendingScreenText),id)))pendingScreenText=null;
                else if(!speech.CanSpeak(pendingScreenText,ResolveSpeechLanguage(pendingScreenText)))currentScreen.BeginNarrationReveal(currentScreenRevision);
            }
            if(speechDirty){speechDirty=false;var state=Coordinator.State;var cue=state.ActiveSpeech;
                if(activeCue!=cue?.Id||!speechStamp.Equals(state.Stamp)){speech.Cancel();activeCue=cue?.Id;speechStamp=state.Stamp;
                    if(cue!=null&&!speech.Speak(cue.Text,cue.Language)){completedScreen=cue.Id;activeCue=null;Coordinator.TryFail(state.Stamp,SpeechStatus);}
                }
            }
        }
        void UpdateRecordingGain(AssistantSnapshot state)=>owner?.AudioRenderer?.SetExternalGain(state.Listening?0:state.SpeechPlaying?.18f:1);
        void LateUpdate()=>AdvanceVisuals(PresentationTime.DeltaTime,speech?.Envelope??0);
        /// <summary>Deterministic presentation step; production passes the real playback envelope.</summary>
        public void AdvanceVisuals(float deltaTime,float speechEnvelope)
        {
            if(!initialized||owner?.view==null)return;
            captions.Advance(owner.view,Coordinator.State.SpeechPlaying);
            if(Time.unscaledTime>=nextUiCollection){nextUiCollection=Time.unscaledTime+.25f;protectedUi.Clear();owner.Onboarding?.CollectNarrationProtectedUi(protectedUi);foreach(var screen in FindObjectsByType<NarrativeScreen>(FindObjectsSortMode.None))if(screen.View==owner.view)screen.CollectNarrationProtectedUi(protectedUi);foreach(var label in FindObjectsByType<FeatureAnnotation>(FindObjectsSortMode.None))if(label.View==owner.view)label.CollectNarrationProtectedUi(protectedUi);
                foreach(var canvas in FindObjectsByType<Canvas>(FindObjectsSortMode.None)){if(!canvas.enabled||canvas.GetComponent<NarrativeScreen>()!=null||canvas.GetComponentInParent<FeatureAnnotation>()!=null||canvas.GetComponent<NarratorCoordinator>()!=null)continue;var group=canvas.GetComponent<CanvasGroup>();if(group!=null&&group.alpha<=.001f)continue;var rect=canvas.transform as RectTransform;if(rect!=null&&rect.rect.width>0&&rect.rect.height>0)protectedUi.Add(rect);}
            }
            Vector3? target=null;var focus=Coordinator.CurrentFocus;if(focus!=null&&anchors.TryGetValue(focus.Id,out var resolver)){try{target=resolver();}catch(MissingReferenceException){anchors.Remove(focus.Id);}}
            else if(focus?.Position!=null&&focus.PositionSpace==AssistantPositionSpace.World){var p=focus.Position.Value;target=new Vector3((float)p.X,(float)p.Y,(float)p.Z);}
            bool reading=currentScreen!=null&&currentScreen.Visible&&focus?.Id==ScreenCue(currentScreen,currentScreenRevision);
            bool introducingAssistant=reading&&owner.Onboarding?.Step==TutorialStep.Assistant&&owner.Onboarding.Narration==currentScreen;
            if(introducingAssistant){target=null;reading=false;}
            else if(reading&&currentScreen.TryReadingPosition(!owner.ReducedMotion?(Coordinator.State.SpeechPlaying?VoicePlaybackProgress:completedScreen==ScreenCue(currentScreen,currentScreenRevision)?1:0):0,out var readingPoint))target=readingPoint;
            Bounds? inspected=null;if(focus!=null&&subjects.TryGetValue(focus.Id,out var boundsResolver)){try{inspected=boundsResolver();}catch(MissingReferenceException){subjects.Remove(focus.Id);}}
            if(!inspected.HasValue&&target.HasValue&&focus?.Kind!=AssistantTargetKind.Ui)inspected=new Bounds(target.Value,Vector3.one*.08f);
            var state=Coordinator.Phase;bool selected=state==AssistantPhase.Listening||state==AssistantPhase.Thinking||state==AssistantPhase.Presenting||state==AssistantPhase.PreparingSpeech||state==AssistantPhase.Speaking;
            orb.Advance(owner.view,target,inspected,protectedUi,deltaTime,speechEnvelope,owner.ReducedMotion,selected,Hovered,Captured,reading,focus?.Kind==AssistantTargetKind.Idle?null:focus?.Id);
        }
        void OnApplicationPause(bool paused){if(paused)Suspend();}
        void OnApplicationFocus(bool focus){if(!focus)Suspend();}
        void Suspend(){if(!initialized)return;permissionPending=false;Coordinator.Cancel();speech.Cancel();ClearPointer();ClearCaption();}
        void OnDisable(){Suspend();}
        void OnDestroy()
        {
            NarrativeScreen.PrimaryPresented-=ScreenPresented;NarrativeScreen.Retired-=ScreenRetired;FeatureAnnotation.LabelPresented-=LabelPresented;FeatureAnnotation.Retired-=LabelRetired;
            packLifetime.Cancel();packLifetime.Dispose();
            speech?.Dispose();orb?.Dispose();captions?.Dispose();if(Active==this)Active=null;
        }
    }
}
