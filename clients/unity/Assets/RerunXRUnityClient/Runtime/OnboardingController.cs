using System;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    public enum TutorialStep { Boot,Welcome,Introduction,Library,Go2,Preparing,Robot,Sees,Loading,LocateRobot,Move,Scale,Play,RobotPlayback,Camera,Entities,AccumulatedMap,Wrist,Finish,Explore,Assistant,Done }
    /// <summary>One session-owned tour. Input is intercepted before any ordinary hover or capture.</summary>
    [DefaultExecutionOrder(50)]
    public sealed partial class OnboardingController : MonoBehaviour
    {
        public static OnboardingController Active {get;private set;}
        TutorialStep tutorialStep=TutorialStep.Boot;
        public TutorialStep Step{get=>SampleIntroductionOnly?exampleIntroduction.ReviewStep:tutorialStep==TutorialStep.Robot&&exampleIntroduction!=null&&exampleIntroduction.Transitioning?TutorialStep.Sees:tutorialStep;private set=>tutorialStep=value;}
        public bool Paused {get;private set;}
        public float StepSeconds=>SampleIntroductionOnly?exampleIntroduction.Seconds:elapsed;public float HighlightSeconds=>highlightAge;
        public bool Restricted=>!SampleIntroductionOnly&&Step!=TutorialStep.Done&&!Paused;
        public bool TimelineEligible=>!Restricted||Step==TutorialStep.Play||Step==TutorialStep.RobotPlayback||Step==TutorialStep.Entities||Step==TutorialStep.AccumulatedMap||Step==TutorialStep.Wrist||Step==TutorialStep.Finish||Step==TutorialStep.Explore||Step==TutorialStep.Assistant;
        public bool AllowsWorkspace=>!Restricted||owner!=null&&owner.Ready&&!owner.motion.OpeningHeld&&Step>=TutorialStep.LocateRobot;
        public void CancelPreviewInteraction()=>robotIntroduction?.CancelInteraction();
        public bool PreviewCaptured=>robotIntroduction!=null&&robotIntroduction.Captured;
        public bool Running=>Step!=TutorialStep.Done;
        public bool Closing {get;private set;}
        bool applicationPaused,bootStarted;Vector3 startupVelocity;
        WorkspacePresenter owner;TimelinePointerInput router;RerunTheme theme;Transform anchor,overlay;
        public NarrativeScreen Narration{get;private set;}
        ExampleIntroductionController exampleIntroduction;
        public bool SampleIntroductionOnly=>exampleIntroduction!=null&&exampleIntroduction.Standalone;
        public bool HoldTutorialPanels=>exampleIntroduction?.HoldsPanels==true||Running&&!SampleIntroductionOnly&&(Step==TutorialStep.Preparing||Step==TutorialStep.Robot||Step==TutorialStep.Sees||Step==TutorialStep.Loading||Step==TutorialStep.LocateRobot||Step==TutorialStep.Move||Step==TutorialStep.Scale);
        ExampleHero robotIntroduction;bool revealingSample;Vector3 skipVelocity;bool skipPlaced;Transform robotTarget,assistantTarget;
        StartupArtwork artwork;TutorialSilhouette silhouette;TutorialOutlineGraphic outline;Transform outlineFrame;Rect outlineBounds;
        GameObject outlineRoot,calloutRoot;Text callout,skipLabel;LineRenderer leader,circleOutline;Material leaderMaterial;RoundedPanelGraphic skip,calloutEdge;RectTransform skipFrame;
        float scaleOrigin;
        float lookSeconds,playbackFocusSeconds;
        float elapsed,stageWait,pauseElapsed;bool heldBefore,releaseRequired=true,playRequested,introLeaving;float introExit;
        string recording;bool tutorialOwnsSource;Task closing;Action deferred;
        public static bool EnabledForLaunch=>!Application.isBatchMode||Environment.GetEnvironmentVariable("RERUN_XR_VERIFY_ONBOARDING")=="1";
        public void Initialize(WorkspacePresenter presenter,Action afterTour){
            owner=presenter;owner.Manipulator.GrabStarted+=WorkspaceGrabStarted;theme=owner.theme;router=owner.GetComponent<TimelinePointerInput>();deferred=afterTour;Active=this;
            var root=new GameObject("Startup composition");anchor=root.transform;anchor.SetParent(transform,false);PlaceAnchor();
            artwork=new GameObject("Startup artwork").AddComponent<StartupArtwork>();artwork.Initialize(anchor,theme);
            var ui=new GameObject("Tutorial persistent controls",typeof(RectTransform),typeof(Canvas));overlay=ui.transform;overlay.SetParent(transform,false);overlay.localScale=Vector3.one*.0006f;ui.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;ui.GetComponent<Canvas>().overrideSorting=true;ui.GetComponent<Canvas>().sortingOrder=2002;
            skip=UiButton.Create(overlay,UiLocalization.Text("Skip tour"),new Rect(-100,-32,200,64),UiLocalization.Text("Skip tour"),theme,out skipLabel);skipFrame=skip.rectTransform;NarrativeBackdropFeature.SetLayer(overlay);
            Narration=new GameObject("Reusable narration screen",typeof(RectTransform)).AddComponent<NarrativeScreen>();Narration.transform.SetParent(transform,false);Narration.Initialize(owner.view,theme);
            robotIntroduction=new GameObject("Robot introduction").AddComponent<ExampleHero>();robotIntroduction.transform.SetParent(transform,false);robotIntroduction.Initialize(Narration,theme);robotIntroduction.HideImmediately();exampleIntroduction=gameObject.AddComponent<ExampleIntroductionController>();exampleIntroduction.Initialize(owner,Narration,robotIntroduction);
            outlineRoot=new GameObject("Tutorial target outline",typeof(RectTransform),typeof(Canvas),typeof(CanvasRenderer),typeof(TutorialOutlineGraphic));outlineRoot.transform.SetParent(transform,false);outlineRoot.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;outlineRoot.GetComponent<Canvas>().overrideSorting=true;outlineRoot.GetComponent<Canvas>().sortingOrder=2000;outline=outlineRoot.GetComponent<TutorialOutlineGraphic>();outline.color=theme.tutorialAccent;outline.raycastTarget=false;
            calloutRoot=new GameObject("Tutorial annotation",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));calloutRoot.transform.SetParent(transform,false);calloutRoot.transform.localScale=Vector3.one*.001f;calloutRoot.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;calloutRoot.GetComponent<Canvas>().overrideSorting=true;calloutRoot.GetComponent<Canvas>().sortingOrder=2001;
            RerunPanelChrome.Surface(calloutRoot.transform,"Annotation surface",new Rect(-130,-24,260,48),theme.panel,theme.radiusChip);
            calloutEdge=RerunPanelChrome.Surface(calloutRoot.transform,"Leader connection edge",new Rect(0,0,3,52),theme.tutorialAccent,0);
            callout=RerunPanelChrome.Label(calloutRoot.transform,"",new Rect(-122,-20,244,40),theme,18);callout.color=theme.tutorialAccent;callout.alignment=TextAnchor.MiddleCenter;
            leaderMaterial=new Material(Resources.Load<Shader>("TutorialLine"));leaderMaterial.color=Color.white;leader=calloutRoot.AddComponent<LineRenderer>();leader.sharedMaterial=leaderMaterial;leader.useWorldSpace=true;leader.positionCount=3;leader.startWidth=leader.endWidth=.0012f;leader.numCornerVertices=6;
            var circle=new GameObject("Tutorial grab circle outline");circle.transform.SetParent(transform,false);circleOutline=circle.AddComponent<LineRenderer>();circleOutline.sharedMaterial=leaderMaterial;circleOutline.useWorldSpace=true;circleOutline.startWidth=circleOutline.endWidth=theme.controlStrokeWidth*.5f;circleOutline.enabled=false;
            silhouette=gameObject.AddComponent<TutorialSilhouette>();silhouette.Initialize(owner);owner.ConnectionWizard.gameObject.SetActive(false);owner.NavigationMenu.gameObject.SetActive(true);WorkspacePassthrough.StartupOpacity=1;SetVisuals(false);
        }
        long launchGeneration,openingCancellationRevision;bool launchObserved,restoreWorkspace;
        public void RestartForLaunch(){
            if(Closing)return;pendingStep=null;ResetGuidanceNarration();
            owner.DiscardMenuPlaybackResume();
            if(Step==TutorialStep.Loading||Step==TutorialStep.Robot||Step==TutorialStep.Sees)owner.ConnectionWizard.CancelPendingOpening();
            owner.ConnectionWizard.ResetCarousel();router?.CancelCapturedInput();owner.Manipulator?.Release();
            if(owner.TimelinePlayingIntent)owner.TogglePlayback();restoreWorkspace=owner.Ready&&owner.motion.requested;owner.motion.requested=false;
            artwork.EndExamples();Narration.HideImmediately();robotIntroduction.HideImmediately();owner.motion.OpeningHeld=false;silhouette.Visible=false;
            exampleIntroduction.CancelImmediately();skipLabel.text=UiLocalization.Text("Skip tour");recording=null;tutorialOwnsSource=false;introLeaving=false;bootStarted=false;Paused=false;Closing=false;elapsed=stageWait=pauseElapsed=0;
            CancelHighlightExit();Step=TutorialStep.Boot;releaseRequired=true;heldBefore=false;outlineFrame=null;highlightAge=0;labelPlaced=false;SetVisuals(false);
            owner.ConnectionWizard.gameObject.SetActive(false);owner.NavigationMenu.gameObject.SetActive(true);
            owner.ConnectionWizard.GetComponent<PanelGrabAnchor>()?.RecenterStandalone(owner.view);
            WorkspacePassthrough.StartupOpacity=1;
        }
        void ObserveLaunch(){
#if UNITY_ANDROID && !UNITY_EDITOR
            using(var activity=new AndroidJavaClass("io.rerun.xr.connectivity.RerunXRActivity")){
                long current=activity.CallStatic<long>("getLaunchGeneration");
                if(!launchObserved){launchGeneration=current;launchObserved=true;return;}
                if(current!=launchGeneration&&!Closing){launchGeneration=current;RestartForLaunch();}
            }
#endif
        }
        void PlaceAnchor(){if(owner?.view==null)return;var head=owner.view.transform;var direction=Vector3.ProjectOnPlane(head.forward,Vector3.up).normalized;if(direction.sqrMagnitude<.1f)direction=Vector3.forward;anchor.SetPositionAndRotation(head.position+direction*1.25f-Vector3.up*.03f,Quaternion.LookRotation(direction));}
        public bool BeginSampleIntroduction(){if((Running&&!SampleIntroductionOnly)||Closing)return false;if(owner.TimelinePlayingIntent)owner.TogglePlayback();exampleIntroduction.PrepareStandalone();return true;}
        bool IsGo2=>(owner.ActiveExampleTitle??"").ToLowerInvariant().Contains("go2");
        string ReplayIntroduction(){return ExampleIntroduction.For(owner.ActiveExampleId).Title;}
        public void CancelSampleIntroduction(){if(!SampleIntroductionOnly)return;exampleIntroduction.CancelImmediately();owner.motion.PrepareContentReveal();owner.NavigationMenu.gameObject.SetActive(true);}
        void FinishSampleIntroduction()=>CancelSampleIntroduction();
        public void QueueConnection(Action action){deferred=action;}
        public void MenuOpened(){
            CancelHighlightExit();if(!Running)return;if(SampleIntroductionOnly){owner.ConnectionWizard.ShowNormalHome();return;}
            if(Step==TutorialStep.Wrist){owner.ConnectionWizard.ShowNormalHome();EnterAccepted(TutorialStep.Finish);return;}
            CancelHighlightExit();highlightAge=0;Narration.Hide();robotIntroduction.Hide();Paused=true;pauseElapsed=0;owner.ConnectionWizard.ShowNormalHome();SetVisuals(false);
        }
        public void SourceRequested(){if(Running&&Paused){tutorialOwnsSource=false;deferred=null;Complete(false);}}
        void Enter(TutorialStep next){if(Step!=next&&!GuidanceNarrationFinished){pendingStep=next;return;}if(Step!=next&&highlightAge>0&&!LeavingHighlight){pendingStep=next;BeginHighlightExit();return;}EnterNow(next);}
        void EnterNow(TutorialStep next){
            CancelHighlightExit();ResetGuidanceNarration();
            bool preserveWorkspace=(next==TutorialStep.Scale||next==TutorialStep.Camera)&&(owner.Manipulator.Grabbed||owner.Manipulator.PointerWorkspaceCaptured);if(!preserveWorkspace){router?.CancelCapturedInput();owner.Manipulator?.Release();}owner.ClearPointHover();ControlHover.UpdateAll(default,false,float.NegativeInfinity);PanelWindowController.UpdateHover(default,float.NegativeInfinity);
            foreach(var window in PanelWindowController.Windows)if(window!=null)window.TutorialEmphasis=false;
            if(next==TutorialStep.Move||next==TutorialStep.Play||next==TutorialStep.Camera||next==TutorialStep.Entities||next==TutorialStep.AccumulatedMap||next==TutorialStep.Wrist||next==TutorialStep.Finish)UiSound.Play(true);Step=next;lookSeconds=playbackFocusSeconds=0;elapsed=stageWait=highlightAge=0;labelPlaced=false;releaseRequired=!preserveWorkspace;if(!preserveWorkspace)heldBefore=false;outlineFrame=null;playRequested=false;
            if(next==TutorialStep.Done){Complete(false);return;}
            if(next==TutorialStep.Explore)ShowExplore();
            if(next==TutorialStep.Assistant)ShowAssistant();
            if(next==TutorialStep.LocateRobot)ShowSubjectAnnotation(false);
            if(next==TutorialStep.RobotPlayback){ShowSubjectAnnotation(true);BeginRobotPlaybackNarration();}
            if(next==TutorialStep.Move){owner.NavigationMenu.gameObject.SetActive(true);restoreWorkspace=false;recording=owner.LocalPackageIdentity;tutorialOwnsSource=true;silhouette.SourceEntity=owner.Session.Scene.Representations.FirstOrDefault(e=>(string)e.Parameters["entity_path"]=="/world/instantaneous_lidar")?.entity_idx;}
            if(next==TutorialStep.Scale){scaleOrigin=owner.Manipulator.ContentScale;}
            if(next==TutorialStep.Welcome)owner.NavigationMenu.gameObject.SetActive(true);
            if(next==TutorialStep.Welcome)ShowTourInvitation();
            if(next==TutorialStep.Library)owner.ConnectionWizard.ShowNormalHome();
            if(next==TutorialStep.Go2){openingCancellationRevision=owner.ConnectionWizard.OpeningCancellationRevision;owner.NavigationMenu.gameObject.SetActive(true);owner.ConnectionWizard.TutorialExamples=true;owner.ConnectionWizard.ShowNormalHome();}
            if(next==TutorialStep.Introduction){owner.ConnectionWizard.CloseMenu();Narration.ShowAuthored("tour.introduction",UiLocalization.Text("Continue"),Continue);artwork.BeginExamples();}
            if(next==TutorialStep.Preparing){owner.motion.OpeningHeld=true;}
            if(next==TutorialStep.Robot)exampleIntroduction.Show(ExampleIntroduction.For(owner.ActiveExampleId),()=>EnterNow(TutorialStep.Loading));
        }
        void ShowTourInvitation(){owner.ConnectionWizard.CloseMenu();Narration.ShowAuthored("tour.welcome",UiLocalization.Text("Take tour"),Continue,UiLocalization.Text("Skip"),Skip);}
        void ShowExplore()=>Narration.ShowAuthored("tour.explore",UiLocalization.Text("Continue"),()=>EnterAccepted(TutorialStep.Assistant));
        void ShowAssistant(){Narration.HideImmediately();assistantNarrationStarted=false;assistantNarrationCue="tutorial-assistant:"+GetInstanceID()+":"+guidanceRevision;}
        public bool CompleteAssistantActivation(){
            if(Step!=TutorialStep.Assistant||Paused)return false;
            // The sphere owns this press. Finish immediately so its normal activation can start listening.
            CancelHighlightExit();highlightAge=0;Complete(false);return true;
        }
        void EnterAccepted(TutorialStep next){RetireGuidanceNarration(.15f);EnterNow(next);}
        public void Continue(){owner.AssistantNarrator?.InterruptScreen(Narration,Narration.NarrationRevision);if(Step==TutorialStep.Robot){exampleIntroduction.Continue();return;}if(Step==TutorialStep.Welcome)EnterAccepted(TutorialStep.Introduction);else if(Step==TutorialStep.Introduction&&!introLeaving){CancelHighlightExit();SetVisuals(false);introLeaving=true;introExit=0;Narration.Hide();}}
        public async void Skip(){
            if(Closing||!Running)return;owner.AssistantNarrator?.InterruptScreen(Narration,Narration.NarrationRevision,.15f);RetireGuidanceNarration(.15f);artwork.EndBoot();if(SampleIntroductionOnly){CancelSampleIntroduction();return;}Closing=true;pendingStep=null;afterHighlight=null;exampleIntroduction.CancelImmediately();CancelHighlightExit();Paused=false;SetVisuals(false);silhouette.Visible=false;artwork.EndExamples();Narration.HideImmediately();robotIntroduction.HideImmediately();owner.motion.OpeningHeld=false;Step=TutorialStep.Done;WorkspacePassthrough.StartupOpacity=0;owner.Manipulator?.Release();router?.RequireInputRelease();owner.ConnectionWizard.EndTutorialLibrary();owner.ConnectionWizard.ShowNormalHome();
            try{if(tutorialOwnsSource){closing=owner.CloseTutorialRecordingAsync();await closing;}}
            catch(Exception error){Debug.LogException(error);owner.ConnectionWizard.ReportFailure(UiLocalization.Text("Could not close the recording. Restart the app."));}
            finally{if(!tutorialOwnsSource&&restoreWorkspace&&owner.Ready)owner.motion.requested=true;restoreWorkspace=false;Closing=false;tutorialOwnsSource=false;InvokeDeferred();}
        }
        void Complete(bool closeMenu){artwork.EndBoot();pendingStep=null;if(SampleIntroductionOnly){FinishSampleIntroduction();return;}CancelHighlightExit();exampleIntroduction.CancelImmediately();artwork.EndExamples();Narration.Hide();robotIntroduction.HideImmediately();owner.motion.OpeningHeld=false;Step=TutorialStep.Done;Paused=false;SetVisuals(false);silhouette.Visible=false;circleOutline.enabled=false;owner.ConnectionWizard.EndTutorialLibrary();router?.RequireInputRelease();if(closeMenu)owner.ConnectionWizard.CloseMenu();InvokeDeferred();}
        void ShowSubjectAnnotation(bool looked){if(owner.GetComponentsInChildren<RecordedSubjectAnnotation>(true).Any(annotation=>annotation.IsFor(owner)))return;var node=new GameObject("Recorded subject annotation");node.transform.SetParent(transform,false);node.AddComponent<RecordedSubjectAnnotation>().Show(owner,looked,looked?(Vector3?)calloutRoot.transform.position:null);}
        void InvokeDeferred(){var pending=deferred;deferred=null;pending?.Invoke();}
        void SetVisuals(bool show){if(!show)RetireGuidanceNarration();if(overlay!=null)overlay.gameObject.SetActive(show);if(outlineRoot!=null)outlineRoot.SetActive(show&&outlineFrame!=null);if(calloutRoot!=null)calloutRoot.SetActive(show&&outlineFrame!=null);if(circleOutline!=null&&!show)circleOutline.enabled=false;}
        void Update(){
            if(owner==null)return;ObserveLaunch();if(SampleIntroductionOnly){UpdateOverlay();return;}if(!Running)return;if(Step==TutorialStep.Preparing&&owner.ConnectionWizard.OpeningCancellationRevision!=openingCancellationRevision){Complete(false);return;}if(applicationPaused||!Application.isFocused&&!Application.isBatchMode)return;
            float dt=PresentationTime.DeltaTime;
            if(pendingStep.HasValue&&!LeavingHighlight&&GuidanceNarrationFinished){var next=pendingStep.Value;pendingStep=null;Enter(next);}
            if(afterHighlight!=null&&!LeavingHighlight&&GuidanceNarrationFinished)BeginHighlightExit();
            if(LeavingHighlight){AdvanceHighlightExit(dt);UpdateOverlay();return;}
            if(Paused){pauseElapsed+=dt;if(pauseElapsed>.2f&&owner.ConnectionWizard?.Visible!=true){Paused=false;releaseRequired=true;if(Step==TutorialStep.Welcome)ShowTourInvitation();else if(Step==TutorialStep.Library)owner.ConnectionWizard.ShowNormalHome();else if(Step==TutorialStep.Go2)owner.ConnectionWizard.ShowNormalHome();else if(Step==TutorialStep.Introduction)Narration.ShowAuthored("tour.introduction",UiLocalization.Text("Continue"),Continue);else if(Step==TutorialStep.Explore)ShowExplore();else if(Step==TutorialStep.Assistant)ShowAssistant();}
                if(recording!=null&&owner.LocalPackageIdentity!=recording){tutorialOwnsSource=false;Complete(false);}UpdateOverlay();return;}
            elapsed+=dt;
            if(Step==TutorialStep.Boot){var direction=Vector3.ProjectOnPlane(owner.view.transform.forward,Vector3.up).normalized;var target=owner.view.transform.position+direction*1.25f-Vector3.up*.03f;anchor.position=Vector3.SmoothDamp(anchor.position,target,ref startupVelocity,.8f);anchor.rotation=Quaternion.Slerp(anchor.rotation,Quaternion.LookRotation(direction),1-Mathf.Exp(-dt/.8f));if(!bootStarted){var device=UnityEngine.XR.InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.Head);if(!Application.isEditor&&(!device.isValid||!device.TryGetFeatureValue(UnityEngine.XR.CommonUsages.isTracked,out var tracked)||!tracked))return;PlaceAnchor();artwork.BeginBoot();bootStarted=true;elapsed=0;}artwork.Boot(elapsed);WorkspacePassthrough.StartupOpacity=1-Mathf.SmoothStep(0,1,elapsed-2.5f);if(elapsed>=3.5f){Enter(TutorialStep.Welcome);owner.ConnectionWizard.Place(owner.view.transform);}return;}
            if(Step==TutorialStep.Introduction){float alpha=Mathf.SmoothStep(0,1,elapsed/.6f);if(introLeaving){introExit+=dt;alpha*=1-Mathf.SmoothStep(0,1,introExit/.6f);}artwork.Examples(elapsed,alpha);if(introLeaving&&introExit>=.6f&&!Narration.Visible){artwork.EndExamples();introLeaving=false;Enter(TutorialStep.Go2);}}
            if(owner.PresentationError!=null&&((Step==TutorialStep.Preparing&&!owner.ConnectionWizard.OpeningRecording)||(Step>=TutorialStep.Robot&&Step<=TutorialStep.Assistant))){Fail(UiLocalization.Text("Replay could not open."));return;}
            if((Step==TutorialStep.Preparing||Step==TutorialStep.Robot||Step==TutorialStep.Sees)&&owner.ConnectionWizard.LastFailure!=null){Fail(UiLocalization.Text("Replay could not open."));return;}
            if(Step==TutorialStep.Preparing&&elapsed>90){Fail(UiLocalization.Text("Replay could not open."));return;}
            if(Step==TutorialStep.Preparing&&!owner.ConnectionWizard.Visible){try{if(exampleIntroduction.PrepareInitialSubject())Enter(TutorialStep.Robot);}catch(Exception error){Debug.LogException(error);Fail(UiLocalization.Text("Replay could not open."));return;}}
            if(Step==TutorialStep.Library&&owner.ConnectionWizard.Page=="local-library")Enter(TutorialStep.Go2);
            if(Step==TutorialStep.Go2&&owner.ConnectionWizard.OpeningRecording){ResetGuidanceNarration();tutorialOwnsSource=true;Enter(TutorialStep.Preparing);}
            if(Step==TutorialStep.Loading){if(owner.Ready&&owner.motion.ContentReady&&!owner.Loading&&owner.motion.PanelsReady&&owner.motion.PoseAtRest&&!owner.ConnectionWizard.Visible){ShowSubjectAnnotation(false);EnterNow(TutorialStep.Move);}else if(elapsed>90||owner.ConnectionWizard.LastFailure!=null){Fail(UiLocalization.Text("Replay could not open."));return;}}
            if(recording!=null&&owner.LocalPackageIdentity!=recording&&Step>=TutorialStep.Move){tutorialOwnsSource=false;Complete(false);return;}
            if(Step==TutorialStep.Scale&&Mathf.Abs(owner.Manipulator.ContentScale/Mathf.Max(.000001f,scaleOrigin)-1)>.005f){EnterAccepted(TutorialStep.Camera);}
            if(Step==TutorialStep.Play&&playRequested&&owner.Session?.Timeline.Current.mode=="playing")EnterAccepted(TutorialStep.RobotPlayback);
            if(Step==TutorialStep.RobotPlayback){AdvanceRobotPlaybackNarration();if(highlightAge>=1.05f&&owner.Session?.Timeline.Current.mode=="playing"){playbackFocusSeconds+=dt;if(playbackFocusSeconds>=5&&RobotPlaybackNarrationFinished)Enter(TutorialStep.Entities);}}
            if(Step==TutorialStep.Camera||Step==TutorialStep.Entities){bool looking=false;if(TryTarget(out var lookFrame,out var lookBounds,out _)&&HighlightReady(lookFrame)&&highlightAge>=theme.tutorialOutlineSeconds){Ray lookRay;if(router==null||!router.EyeRay(out lookRay))lookRay=new Ray(owner.view.transform.position,owner.view.transform.forward);looking=Hit(lookFrame,lookBounds,lookRay,out _);}lookSeconds=looking?lookSeconds+dt:0;if(lookSeconds>=.75f)Enter(Step==TutorialStep.Camera?TutorialStep.Play:TutorialStep.AccumulatedMap);}
            if(Step==TutorialStep.AccumulatedMap&&TryTarget(out _,out _,out var source)&&owner.WorkspacePanels.SourceVisible(source))EnterAccepted(TutorialStep.Wrist);
            if(Step==TutorialStep.Finish&&owner.ConnectionWizard?.Visible!=true){ResetGuidanceNarration();Enter(TutorialStep.Explore);return;}
            UpdateOverlay();if(!LeavingHighlight)UpdateTarget();
        }
        void Fail(string reason){Complete(false);owner.ConnectionWizard.ShowNormalHome();owner.ConnectionWizard.ReportFailure(reason);}
        void UpdateOverlay(){
            if(overlay==null)return;
            overlay.gameObject.SetActive(!Paused&&Step!=TutorialStep.Boot&&Step!=TutorialStep.Welcome&&Step!=TutorialStep.Preparing&&Step!=TutorialStep.Explore&&Step!=TutorialStep.Assistant&&!SampleIntroductionOnly&&Running);
            if(Narration.TryContentBounds(out var frame,out var bounds)){
                if(overlay.parent!=frame)overlay.SetParent(frame,false);
                overlay.localPosition=new Vector3(bounds.center.x,bounds.yMax+114,0);overlay.rotation=Quaternion.LookRotation(Vector3.ProjectOnPlane(frame.forward,Vector3.up).sqrMagnitude>.000001f?Vector3.ProjectOnPlane(frame.forward,Vector3.up):Vector3.forward,Vector3.up);overlay.localScale=Vector3.one;skipPlaced=false;skipVelocity=Vector3.zero;
            }else{
                if(overlay.parent!=transform)overlay.SetParent(transform,true);
                var camera=owner.view;float depth=.8f;var position=camera.ViewportToWorldPoint(new Vector3(.5f,.22f,depth));var forward=Vector3.ProjectOnPlane(camera.transform.forward,Vector3.up);if(forward.sqrMagnitude<.000001f)forward=Vector3.forward;var rotation=Quaternion.LookRotation(forward,Vector3.up);
                if(!skipPlaced){overlay.SetPositionAndRotation(position,rotation);skipPlaced=true;}else{overlay.position=Vector3.SmoothDamp(overlay.position,position,ref skipVelocity,.45f);overlay.rotation=Quaternion.Slerp(overlay.rotation,rotation,1-Mathf.Exp(-PresentationTime.DeltaTime/.45f));}
                overlay.localScale=Vector3.one*.001f;
            }MenuOverlay.Apply(overlay);
        }

        public bool TryCurrentTarget(out Transform frame,out Rect bounds)=>TryTarget(out frame,out bounds,out _);
        bool TryTarget(out Transform frame,out Rect bounds,out uint source){
            frame=null;bounds=default;source=0;
            if(Step==TutorialStep.Assistant){var narrator=owner.AssistantNarrator;if(narrator==null||!narrator.SphereRenderingReady)return false;if(assistantTarget==null){assistantTarget=new GameObject("Tutorial actual sphere target").transform;assistantTarget.SetParent(transform,false);}assistantTarget.SetPositionAndRotation(narrator.SpherePosition,owner.view.transform.rotation);float radius=NarratorOrbPresenter.MaximumVisualRadius*narrator.SphereScale;frame=assistantTarget;bounds=new Rect(-radius,-radius,radius*2,radius*2);return true;}
            if(Step==TutorialStep.Welcome||Step==TutorialStep.Robot||Step==TutorialStep.Explore)return Narration.TryPrimary(out frame,out bounds);
            if(Step==TutorialStep.Introduction)return Narration.TryPrimary(out frame,out bounds);
            if(Step==TutorialStep.Library)return owner.ConnectionWizard.TryTutorialControl("local-library",out frame,out bounds);
            if(Step==TutorialStep.Go2)return owner.ConnectionWizard.TryTutorialControl("example-open-go2-moving",out frame,out bounds);
            if(Step==TutorialStep.LocateRobot||Step==TutorialStep.RobotPlayback){if(!owner.TryRecordedSubjectHighlight(out var point))return false;if(robotTarget==null){robotTarget=new GameObject("Tutorial robot gaze target").transform;robotTarget.SetParent(transform,false);}var camera=owner.view;robotTarget.SetPositionAndRotation(point,Quaternion.LookRotation(point-camera.transform.position,Vector3.up));float radius=Mathf.Max(.0175f,Vector3.Distance(camera.transform.position,point)*.03f);bounds=new Rect(-radius,-radius,radius*2,radius*2);frame=robotTarget;return true;}
            if(Step==TutorialStep.Move||Step==TutorialStep.Scale){frame=owner.MapBase.transform;float radius=owner.MapBase.WorldRadius;bounds=new Rect(-radius,-radius,radius*2,radius*2);return true;}
            if(Step==TutorialStep.Play){frame=owner.Timeline.transform;bounds=TimelinePanel.PlayRect;return true;}
            if(Step==TutorialStep.Camera){var panel=PanelWindowController.Windows.FirstOrDefault(w=>!w.Standalone&&w.Target!=null&&w.ContentInteractive&&(w.Target.GetComponent<Canvas>()?.enabled??true)&&w.Target.GetComponent<PanelGrabAnchor>() is PanelGrabAnchor cameraAnchor&&cameraAnchor.Workspace==owner.motion&&cameraAnchor.Seat==PanelSeat.PrimaryImage);frame=panel?.Target;if(frame==null)return false;var rect=frame.GetComponent<RectTransform>();if(rect==null||rect.rect.width<1||rect.rect.height<1)return false;bounds=rect.rect;return true;}
            if(Step==TutorialStep.Entities){frame=owner.WorkspacePanels.Chrome.transform;bounds=RerunPanelChrome.Bounds(owner.WorkspacePanels.Chrome.PanelSize);return owner.WorkspacePanels.BrowserVisible;}
            if(Step==TutorialStep.AccumulatedMap)return owner.WorkspacePanels.TutorialSourceControl("/world/prior_map",out frame,out bounds,out source);
            if(Step==TutorialStep.Wrist){frame=owner.NavigationMenu.TutorialSurface;if(frame!=null){bounds=frame.name=="Screen menu"?AppNavigationPanel.ButtonRect:new Rect(-45,-45,90,90);return true;}return false;}
            if(Step==TutorialStep.Finish){var window=PanelWindowController.Windows.FirstOrDefault(w=>w.Standalone&&w.Target==owner.ConnectionWizard.transform);if(window!=null){frame=window.ControlFrame;bounds=window.CloseRect;return true;}}
            return false;
        }
        static string GuidanceId(TutorialStep step)=>step switch {TutorialStep.Welcome=>"guidance.welcome",TutorialStep.Library=>"guidance.library",TutorialStep.Go2=>"guidance.go2",TutorialStep.Move=>"guidance.move",TutorialStep.Scale=>"guidance.scale",TutorialStep.Play=>"guidance.play",TutorialStep.Camera=>"guidance.camera",TutorialStep.Entities=>"guidance.entities",TutorialStep.AccumulatedMap=>"guidance.accumulated-map",TutorialStep.Wrist=>"guidance.wrist",TutorialStep.Finish=>"guidance.finish",_=>null};
        static string Copy(TutorialStep step){var id=GuidanceId(step);return id!=null?AuthoredNarrationCatalogue.Current.Get(id).Text:"";}
        void OnEnable(){Application.onBeforeRender+=RecomposeGuidance;}
        void OnDisable(){Application.onBeforeRender-=RecomposeGuidance;}
        [BeforeRenderOrder(1100)]
        void RecomposeGuidance(){if(owner!=null&&Running&&!Paused&&!SampleIntroductionOnly)ComposeTarget(false);}
        internal void RefreshAssistantAttachment(){if(owner!=null&&Step==TutorialStep.Assistant&&!Paused)UpdateAssistantHighlight(false);}
        void UpdateTarget()=>ComposeTarget(true);
        void ComposeTarget(bool advanceClock){
            if(SampleIntroductionOnly){outlineRoot.SetActive(false);calloutRoot.SetActive(false);circleOutline.enabled=false;silhouette.Visible=false;return;}
            if(Step==TutorialStep.Assistant){UpdateAssistantHighlight(advanceClock);return;}
            if(Step==TutorialStep.Wrist){calloutRoot.SetActive(false);leader.enabled=false;}
            bool found=TryTarget(out var frame,out var bounds,out _);foreach(var window in PanelWindowController.Windows)if(window!=null)window.TutorialEmphasis=found&&frame==window.ControlFrame;silhouette.Visible=false;
            if(found&&!LeavingHighlight&&!HighlightReady(frame)){if(advanceClock)stageWait+=PresentationTime.DeltaTime;if(advanceClock&&stageWait>20){Fail(UiLocalization.Text("Tour target did not appear."));return;}highlightAge=0;outlineRoot.SetActive(false);calloutRoot.SetActive(false);circleOutline.enabled=false;return;}if(found&&advanceClock)highlightAge+=PresentationTime.DeltaTime;silhouette.Visible=found&&(Step==TutorialStep.Move||Step==TutorialStep.Scale)&&!LeavingHighlight;silhouette.Progress=Mathf.Clamp01(highlightAge/theme.tutorialOutlineSeconds);
            if(!found){if(advanceClock)stageWait+=PresentationTime.DeltaTime;outlineRoot.SetActive(false);calloutRoot.SetActive(false);circleOutline.enabled=false;if(advanceClock&&stageWait>15&&Step!=TutorialStep.Wrist&&Step!=TutorialStep.Loading&&Step!=TutorialStep.Preparing&&Step!=TutorialStep.Sees&&Step!=TutorialStep.Explore)Fail(UiLocalization.Text("Tour target unavailable."));return;}
            stageWait=0;outlineFrame=frame;outlineBounds=bounds;bool spatial=(Step==TutorialStep.Move||Step==TutorialStep.Scale);circleOutline.enabled=spatial;if(spatial){int count=Mathf.Max(2,Mathf.CeilToInt(96*Mathf.Clamp01(highlightAge/theme.tutorialOutlineSeconds)));circleOutline.positionCount=count;var widths=new AnimationCurve();for(int j=0;j<count;j++){float a=(-135+j*360f/95)*Mathf.Deg2Rad;var q=owner.MapBase.Center+new Vector3(Mathf.Sin(a)* (owner.MapBase.WorldRadius+.04f),.004f,Mathf.Cos(a)*(owner.MapBase.WorldRadius+.04f));widths.AddKey(j/(float)(count-1),AngularWidth(q,theme.tutorialStrokeDegrees));}circleOutline.widthMultiplier=1;circleOutline.widthCurve=widths;circleOutline.startColor=circleOutline.endColor=theme.tutorialAccent;float radius=owner.MapBase.WorldRadius+.04f;for(int i=0;i<count;i++){float a=(-135+i*360f/95)*Mathf.Deg2Rad;circleOutline.SetPosition(i,owner.MapBase.Center+new Vector3(Mathf.Sin(a)*radius,.004f,Mathf.Cos(a)*radius));}}
            outlineRoot.SetActive(!spatial&&Step!=TutorialStep.LocateRobot&&Step!=TutorialStep.RobotPlayback&&(Step!=TutorialStep.Introduction||elapsed>=3));calloutRoot.SetActive(Step!=TutorialStep.Welcome&&Step!=TutorialStep.Introduction&&Step!=TutorialStep.Wrist&&!string.IsNullOrEmpty(Copy(Step)));outlineRoot.transform.SetPositionAndRotation(frame.TransformPoint(bounds.center)-frame.forward*.002f,frame.rotation);outlineRoot.transform.localScale=frame.lossyScale;outline.rectTransform.sizeDelta=bounds.size+Vector2.one*((Step==TutorialStep.LocateRobot||Step==TutorialStep.RobotPlayback)?.008f:10);outline.CameraReference=owner.view;outline.AngularWidth=theme.tutorialStrokeDegrees;outline.Thickness=AngularWidth(outlineRoot.transform.position,theme.tutorialStrokeDegrees)/Mathf.Max(.000001f,frame.lossyScale.x);outline.Progress=Mathf.Clamp01(highlightAge/theme.tutorialOutlineSeconds);outline.color=theme.tutorialAccent;outline.Refresh();
            if(Step==TutorialStep.Wrist){
                // The wrist button is explained by speech and its outline only.
                calloutRoot.SetActive(false);leader.enabled=false;
                if(advanceClock)NarratePresentedGuidance(frame,bounds,false,true);
                MenuOverlay.Apply(outlineRoot.transform);return;
            }
            UpdateAnnotation(frame,bounds,spatial,advanceClock);
            MenuOverlay.Apply(outlineRoot.transform);MenuOverlay.Apply(calloutRoot.transform);
        }
        public static bool Hit(Transform frame,Rect bounds,Ray ray,out float distance){distance=0;return frame!=null&&frame.gameObject.activeInHierarchy&&new Plane(frame.forward,frame.position).Raycast(ray,out distance)&&distance>=0&&distance<=5&&bounds.Contains((Vector2)frame.InverseTransformPoint(ray.GetPoint(distance)));}
        public Transform ContactFrame(Ray ray){if(Narration.TryPrimary(out var narrativeFrame,out var narrativeBounds)&&Hit(narrativeFrame,narrativeBounds,ray,out _))return narrativeFrame;if(Running&&Hit(skipFrame,skipFrame.rect,ray,out _))return skipFrame;if(Step==TutorialStep.Welcome&&Narration.TrySecondary(out var secondaryFrame,out var secondaryBounds)&&Hit(secondaryFrame,secondaryBounds,ray,out _))return secondaryFrame;if(Restricted&&TryTarget(out var f,out var b,out _)&&Hit(f,b,ray,out _))return f;return null;}
        internal bool TryPointerTarget(Ray ray,out Transform frame,out float distance,out int control)
        {
            Transform receiver=null;
            float nearest=float.PositiveInfinity;
            int target=0;
            void Consider(Transform candidate,Rect bounds,int index)
            {
                if(!Hit(candidate,bounds,ray,out var hit)||hit>=nearest)return;
                receiver=candidate;
                nearest=hit;
                target=index;
            }
            if(Running&&!Paused&&Step!=TutorialStep.Boot)
            {
                if(!SampleIntroductionOnly&&skipFrame!=null)Consider(skipFrame,skipFrame.rect,1);
                if(Narration?.Interactive==true)
                {
                    if(Narration.TryPrimary(out var primary,out var primaryBounds))Consider(primary,primaryBounds,2);
                    if(Narration.TrySecondary(out var secondary,out var secondaryBounds))Consider(secondary,secondaryBounds,3);
                }
                if((Step==TutorialStep.Robot||SampleIntroductionOnly)&&robotIntroduction!=null
                    &&robotIntroduction.TryPointerHit(ray,out var preview)&&preview<nearest)
                {
                    receiver=null;
                    nearest=preview;
                    target=4;
                }
                bool tutorialAction=Step==TutorialStep.Library||Step==TutorialStep.Go2||Step==TutorialStep.Play
                    ||Step==TutorialStep.AccumulatedMap||Step==TutorialStep.Finish;
                if(Restricted&&tutorialAction&&!LeavingHighlight&&TryTarget(out var highlighted,out var bounds,out _)
                    &&HighlightReady(highlighted))
                    Consider(highlighted,bounds,5+(int)Step);
            }
            frame=receiver;distance=nearest;control=target;
            return target!=0;
        }
        public bool ExtraRaycast(Ray ray,out float distance){distance=float.PositiveInfinity;if(!Running||Step==TutorialStep.Boot)return false;if(Hit(skipFrame,skipFrame.rect,ray,out var d))distance=d;if(Narration.Visible&&Narration.Raycast(ray,out d))distance=Mathf.Min(distance,d);if(Restricted&&TryTarget(out var frame,out var bounds,out _)&&Step!=TutorialStep.Move&&Step!=TutorialStep.Scale&&Hit(frame,bounds,ray,out d))distance=Mathf.Min(distance,d);return !float.IsPositiveInfinity(distance);}
        public bool TryNear(Vector3 tip,out Ray ray,out float distance){ray=default;distance=float.PositiveInfinity;if(!Running||Step==TutorialStep.Boot)return false;Transform best=null;float nearest=float.PositiveInfinity; // Local candidates avoid capturing an out parameter in callbacks.
            if(Step==TutorialStep.Welcome&&Narration.TrySecondary(out var secondaryFrame,out var secondaryBounds)&&Hit(secondaryFrame,secondaryBounds,new Ray(tip-secondaryFrame.forward*.1f,secondaryFrame.forward),out var secondaryHit)&&Mathf.Abs(secondaryHit-.1f)<.06f){distance=Mathf.Abs(secondaryHit-.1f);ray=new Ray(tip-secondaryFrame.forward*.1f,secondaryFrame.forward);return true;}
            if(Hit(skipFrame,skipFrame.rect,new Ray(tip-skipFrame.forward*.1f,skipFrame.forward),out var hit)){nearest=Mathf.Abs(hit-.1f);if(nearest<.06f)best=skipFrame;}
            if(Narration.TryPrimary(out var primaryFrame,out var primaryBounds)&&Hit(primaryFrame,primaryBounds,new Ray(tip-primaryFrame.forward*.1f,primaryFrame.forward),out var primaryHit)&&Mathf.Abs(primaryHit-.1f)<.06f){distance=Mathf.Abs(primaryHit-.1f);ray=new Ray(tip-primaryFrame.forward*.1f,primaryFrame.forward);return true;}if(Restricted&&Step!=TutorialStep.Move&&Step!=TutorialStep.Scale&&TryTarget(out var frame,out var bounds,out _)&&Hit(frame,bounds,new Ray(tip-frame.forward*.1f,frame.forward),out hit)){float d=Mathf.Abs(hit-.1f);if(d<.06f&&d<nearest){best=frame;nearest=d;}}
            distance=nearest;if(best==null)return Step==TutorialStep.Robot&&robotIntroduction.TryNear(tip,owner.view.transform,out ray,out distance);ray=new Ray(tip-best.forward*.1f,best.forward);return true;
        }
        public bool AllowsActivation(Ray ray){if(owner.ConnectionWizard.Interactive&&PanelWindowController.TryHit(ray,out var menuWindow,out _)&&menuWindow.Standalone)return true;if(owner.ConnectionWizard.Interactive&&PanelMotion.TryTitleHit(ray,out var menuAnchor,out _)&&menuAnchor.transform.IsChildOf(owner.ConnectionWizard.transform))return true;if(!Restricted||SampleIntroductionOnly)return true;if(owner.Manipulator.PointerWorkspaceCaptured)return true;if(AllowsWorkspace&&owner.Manipulator.WorkspaceRaycast(ray,out var distance)&&router.NearestUiDistance(ray)>distance)return true;if(owner.NavigationMenu.RaycastDistance(ray,out _))return true;if(Hit(skipFrame,skipFrame.rect,ray,out _))return true;return !LeavingHighlight&&TryTarget(out var frame,out var bounds,out _)&&HighlightReady(frame)&&Hit(frame,bounds,ray,out _);}
        bool HitTutorialTarget(Ray ray)=>TryTarget(out var frame,out var bounds,out _)&&Hit(frame,bounds,ray,out _);
        bool RouteWorkspace(Ray ray,bool held,bool pressed,int source){if(owner.Manipulator.PointerWorkspaceCaptured){if(held){owner.Manipulator.UpdatePointerWorkspaceGrab(ray);if(source==4&&UnityEngine.InputSystem.Mouse.current!=null)owner.Manipulator.ScalePointerWorkspace(UnityEngine.InputSystem.Mouse.current.scroll.ReadValue().y*.0015f);}else owner.Manipulator.EndPointerWorkspaceGrab();}else if(pressed&&(source==1||source==4))owner.Manipulator.BeginPointerWorkspaceGrab(ray,source);return true;}
        public bool Route(Ray ray,bool held,int source){
            if(!Running)return false;bool pressed=held&&!heldBefore;heldBefore=held;if(SampleIntroductionOnly){if(Step==TutorialStep.Preparing||Step==TutorialStep.Loading)return false;if(Narration.Pointer(ray,pressed)){if(pressed)robotIntroduction.CancelInteraction();return true;}if(robotIntroduction.Captured)return robotIntroduction.Pointer(ray,held,owner.view.transform);return robotIntroduction.Pointer(ray,held,owner.view.transform);}
            if(Paused)return false;
            if(Step==TutorialStep.Boot)return true;if(Step==TutorialStep.Preparing)return false;
            if(AllowsWorkspace&&owner.Manipulator.PointerWorkspaceCaptured)return false;
            if(AllowsWorkspace&&owner.Manipulator.WorkspaceRaycast(ray,out var workspaceDistance)&&router.NearestUiDistance(ray)>workspaceDistance)return false;
            if(Step==TutorialStep.Robot&&robotIntroduction.Captured&&!Narration.Raycast(ray,out _))return robotIntroduction.Pointer(ray,held,owner.view.transform);
            bool skipHit=Hit(skipFrame,skipFrame.rect,ray,out _);skip.color=skipHit?theme.hover:theme.title;
            if(releaseRequired){if(!held)releaseRequired=false;return Restricted||skipHit;}
            if(skipHit){if(pressed){UiSound.Play();Skip();}return true;}
            if(Step==TutorialStep.Welcome&&Narration.TrySecondary(out var secondaryFrame,out var secondaryBounds)&&Hit(secondaryFrame,secondaryBounds,ray,out _)){Narration.Pointer(ray,pressed);return true;}
            if(Narration.Visible&&Narration.Pointer(ray,pressed))return true;
            if(Step==TutorialStep.Robot&&robotIntroduction.Pointer(ray,held,owner.view.transform))return true;
            if(owner.ConnectionWizard.Interactive&&PanelMotion.TryTitleHit(ray,out var menuAnchor,out _)&&menuAnchor.transform.IsChildOf(owner.ConnectionWizard.transform))return false;
            if(owner.ConnectionWizard.Interactive&&PanelWindowController.TryHit(ray,out var menuWindow,out _)&&menuWindow.Standalone&&!HitTutorialTarget(ray))return false;
            if(!held)return false;
            if(LeavingHighlight)return false;
            if(Step!=TutorialStep.Move&&Step!=TutorialStep.Scale&&TryTarget(out var readyFrame,out _,out _)&&!HighlightReady(readyFrame))return true;
            owner.ClearPointHover();
            var nav=owner.NavigationMenu;if(nav.RaycastDistance(ray,out _)){if(nav.Pointer(ray,pressed,held)&&pressed)RetireGuidanceNarration(.15f);return true;}nav.Release();
            bool hit=TryTarget(out var frame,out var bounds,out _)&&Step!=TutorialStep.Move&&Step!=TutorialStep.Scale&&Hit(frame,bounds,ray,out _);
            if(Step==TutorialStep.Move||Step==TutorialStep.Scale)return false;
            if(hit&&pressed&&highlightAge>0&&Step!=TutorialStep.Play&&Step!=TutorialStep.Finish){RetireGuidanceNarration(.15f);var actionStep=Step;long actionRevision=guidanceRevision;var localOrigin=frame.InverseTransformPoint(ray.origin);var localDirection=frame.InverseTransformDirection(ray.direction);afterHighlight=()=>{if(frame==null||Step!=actionStep||guidanceRevision!=actionRevision)return;heldBefore=false;var deferredRay=new Ray(frame.TransformPoint(localOrigin),frame.TransformDirection(localDirection));router.SubmitRay(deferredRay,true,source);router.SubmitRay(deferredRay,false,source);};BeginHighlightExit();return true;}
            if(Step==TutorialStep.Welcome||Step==TutorialStep.Introduction||Step==TutorialStep.Robot||Step==TutorialStep.Explore||Step==TutorialStep.Assistant){Narration.Pointer(ray,hit&&pressed);return true;}
            if(Step==TutorialStep.Welcome&&owner.ConnectionWizard.TryControlRect("tour-skip",out var skipRect)&&Hit(owner.ConnectionWizard.transform,skipRect,ray,out _)){if(pressed)Skip();return true;}
            if(Step==TutorialStep.Library||Step==TutorialStep.Go2){if(hit&&pressed)ResetGuidanceNarration();owner.ConnectionWizard.Pointer(hit?ray:default,hit&&pressed,hit&&held);if(hit&&pressed&&Step==TutorialStep.Go2){tutorialOwnsSource=true;Enter(TutorialStep.Preparing);}return true;}
            if(Step==TutorialStep.Play){if(owner.Timeline.Pointer(hit?ray:default,hit&&pressed,hit&&held)==TimelinePanel.Control.Play)AcceptTutorialPlay();return true;}
            if(Step==TutorialStep.AccumulatedMap){owner.WorkspacePanels.Pointer(hit?ray:default,hit&&pressed,hit&&held);return true;}
            if(Step==TutorialStep.Finish&&hit){var window=PanelWindowController.Windows.FirstOrDefault(w=>w.Standalone&&w.Target==owner.ConnectionWizard.transform);if(window?.Pointer(ray,pressed,held)==true&&pressed)ResetGuidanceNarration();}
            return true;
        }
        void OnApplicationPause(bool paused){applicationPaused=paused;if(paused){router?.CancelCapturedInput();owner?.Manipulator?.Release();heldBefore=false;releaseRequired=true;}}
        void AcceptTutorialPlay(){
            if(Step!=TutorialStep.Play||SampleIntroductionOnly)return;
            if(owner.ActiveExampleId=="go2-moving"){
                owner.UpdateRecordedSubjectPin();owner.motion.SpatialPresentation?.SetSubjectPin(true);
            }
            playRequested=true;RetireGuidanceNarration(.15f);
        }
        void WorkspaceGrabStarted(){if(Step==TutorialStep.Move)EnterAccepted(TutorialStep.Scale);}
        void OnDestroy(){if(owner?.Manipulator!=null){owner.Manipulator.GrabStarted-=WorkspaceGrabStarted;}if(Active==this)Active=null;WorkspacePassthrough.StartupOpacity=0;if(leaderMaterial!=null)Destroy(leaderMaterial);}
    }
}
