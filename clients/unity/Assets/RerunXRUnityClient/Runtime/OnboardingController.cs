using System;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    public enum TutorialStep { Boot,Welcome,Introduction,Library,Go2,Loading,Move,Play,Camera,Plot,Costmap,Wrist,Finish,Done }
    /// <summary>One session-owned tour. Input is intercepted before any ordinary hover or capture.</summary>
    [DefaultExecutionOrder(50)]
    public sealed partial class OnboardingController : MonoBehaviour
    {
        public static OnboardingController Active {get;private set;}
        public TutorialStep Step {get;private set;}=TutorialStep.Boot;
        public bool Paused {get;private set;}
        public float StepSeconds=>elapsed;public float HighlightSeconds=>highlightAge;
        public bool Restricted=>Step!=TutorialStep.Done&&!Paused;
        public bool AllowsWorkspace=>!Restricted||Step==TutorialStep.Move;
        public bool Running=>Step!=TutorialStep.Done;
        public bool Closing {get;private set;}
        bool applicationPaused,bootStarted;
        WorkspacePresenter owner;TimelinePointerInput router;RerunTheme theme;Transform anchor,overlay;
        StartupArtwork artwork;TutorialSilhouette silhouette;TutorialOutlineGraphic outline;Transform outlineFrame;Rect outlineBounds;
        GameObject outlineRoot,calloutRoot;Text callout,narration;LineRenderer leader,circleOutline;Material leaderMaterial;RoundedPanelGraphic skip,advance;RectTransform skipFrame,advanceFrame;
        float elapsed,stageWait,pauseElapsed;bool heldBefore,releaseRequired=true,moveObserved,playRequested,introLeaving;float introExit;
        Vector3 grabOrigin;string recording;bool tutorialOwnsSource;Task closing;Action deferred;
        public static bool EnabledForLaunch=>!Application.isBatchMode||Environment.GetEnvironmentVariable("RERUN_XR_VERIFY_ONBOARDING")=="1";
        public void Initialize(WorkspacePresenter presenter,Action afterTour){
            owner=presenter;theme=owner.theme;router=owner.GetComponent<TimelinePointerInput>();deferred=afterTour;Active=this;
            var root=new GameObject("Startup composition");anchor=root.transform;anchor.SetParent(transform,false);PlaceAnchor();
            artwork=new GameObject("Startup artwork").AddComponent<StartupArtwork>();artwork.Initialize(anchor,theme);
            var ui=new GameObject("Tutorial persistent controls",typeof(RectTransform),typeof(Canvas));overlay=ui.transform;overlay.SetParent(transform,false);overlay.localScale=Vector3.one*.0006f;ui.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;ui.GetComponent<Canvas>().overrideSorting=true;ui.GetComponent<Canvas>().sortingOrder=2002;
            skip=UiButton.Create(overlay,"Skip tutorial",new Rect(-100,-32,200,64),"Skip tutorial",theme,out _);skipFrame=skip.rectTransform;
            var intro=new GameObject("Introduction copy",typeof(RectTransform),typeof(Canvas));intro.transform.SetParent(anchor,false);intro.transform.localScale=Vector3.one*.001f;intro.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;
            narration=RerunPanelChrome.Label(intro.transform,"Rerun brings physical AI data to life.",new Rect(-285,-30,570,90),theme,28);narration.gameObject.AddComponent<TutorialTextReveal>();narration.alignment=TextAnchor.MiddleCenter;narration.color=theme.tutorialAccent;narration.gameObject.SetActive(false);
            advance=UiButton.Create(intro.transform,"Continue introduction",new Rect(-90,-180,180,60),"Continue",theme,out _);advanceFrame=advance.rectTransform;advance.transform.parent.gameObject.SetActive(false);
            outlineRoot=new GameObject("Tutorial target outline",typeof(RectTransform),typeof(Canvas),typeof(CanvasRenderer),typeof(TutorialOutlineGraphic));outlineRoot.transform.SetParent(transform,false);outlineRoot.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;outlineRoot.GetComponent<Canvas>().overrideSorting=true;outlineRoot.GetComponent<Canvas>().sortingOrder=2000;outline=outlineRoot.GetComponent<TutorialOutlineGraphic>();outline.color=theme.tutorialAccent;outline.raycastTarget=false;
            calloutRoot=new GameObject("Tutorial annotation",typeof(RectTransform),typeof(Canvas));calloutRoot.transform.SetParent(transform,false);calloutRoot.transform.localScale=Vector3.one*.001f;calloutRoot.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;calloutRoot.GetComponent<Canvas>().overrideSorting=true;calloutRoot.GetComponent<Canvas>().sortingOrder=2001;
            RerunPanelChrome.Surface(calloutRoot.transform,"Annotation surface",new Rect(-130,-24,260,48),theme.panel,theme.radiusChip);
            callout=RerunPanelChrome.Label(calloutRoot.transform,"",new Rect(-122,-20,244,40),theme,18);callout.color=theme.tutorialAccent;callout.alignment=TextAnchor.MiddleCenter;
            leaderMaterial=new Material(Resources.Load<Shader>("TutorialLine"));leaderMaterial.color=Color.white;leader=calloutRoot.AddComponent<LineRenderer>();leader.sharedMaterial=leaderMaterial;leader.useWorldSpace=true;leader.positionCount=3;leader.startWidth=leader.endWidth=.0012f;leader.numCornerVertices=6;
            var circle=new GameObject("Tutorial grab circle outline");circle.transform.SetParent(transform,false);circleOutline=circle.AddComponent<LineRenderer>();circleOutline.sharedMaterial=leaderMaterial;circleOutline.useWorldSpace=true;circleOutline.startWidth=circleOutline.endWidth=theme.controlStrokeWidth*.5f;circleOutline.enabled=false;
            silhouette=gameObject.AddComponent<TutorialSilhouette>();silhouette.Initialize(owner);owner.ConnectionWizard.gameObject.SetActive(false);owner.NavigationMenu.gameObject.SetActive(false);WorkspacePassthrough.StartupOpacity=1;SetVisuals(false);
        }
        long launchGeneration;bool launchObserved,restoreWorkspace;
        public void RestartForLaunch(){
            if(Closing)return;if(Step==TutorialStep.Loading)owner.ConnectionWizard.CancelPendingOpening();
            owner.ConnectionWizard.ResetCarousel();router?.CancelCapturedInput();owner.Manipulator?.Release();
            if(owner.TimelinePlayingIntent)owner.TogglePlayback();restoreWorkspace=owner.Ready&&owner.motion.requested;owner.motion.requested=false;
            artwork.EndExamples();narration.transform.parent.gameObject.SetActive(false);silhouette.Visible=false;
            recording=null;tutorialOwnsSource=false;introLeaving=false;bootStarted=false;Paused=false;Closing=false;elapsed=stageWait=pauseElapsed=0;
            Step=TutorialStep.Boot;releaseRequired=true;heldBefore=false;outlineFrame=null;highlightAge=0;labelPlaced=false;SetVisuals(false);
            owner.ConnectionWizard.gameObject.SetActive(false);owner.NavigationMenu.gameObject.SetActive(false);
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
        void PlaceAnchor(){if(owner?.view==null)return;var head=owner.view.transform;var direction=Vector3.ProjectOnPlane(head.forward,Vector3.up).normalized;if(direction.sqrMagnitude<.1f)direction=Vector3.forward;anchor.SetPositionAndRotation(head.position+direction*.85f-Vector3.up*.03f,Quaternion.LookRotation(direction));}
        public void QueueConnection(Action action){deferred=action;}
        public void MenuOpened(){
            if(!Running||Step==TutorialStep.Boot)return;
            if(Step==TutorialStep.Wrist){owner.ConnectionWizard.ShowNormalHome();Enter(TutorialStep.Finish);return;}
            Paused=true;pauseElapsed=0;owner.ConnectionWizard.ShowNormalHome();SetVisuals(false);
        }
        public void SourceRequested(){if(Running&&Paused){tutorialOwnsSource=false;deferred=null;Complete(false);}}
        void Enter(TutorialStep next){
            router?.CancelCapturedInput();owner.Manipulator?.Release();owner.ClearPointHover();ControlHover.UpdateAll(default,false,float.NegativeInfinity);PanelWindowController.UpdateHover(default,float.NegativeInfinity);
            Step=next;elapsed=stageWait=highlightAge=0;labelPlaced=false;releaseRequired=true;heldBefore=false;outlineFrame=null;playRequested=false;
            if(next==TutorialStep.Move){restoreWorkspace=false;grabOrigin=owner.motion.targetPosition;moveObserved=false;recording=owner.LocalPackageIdentity;tutorialOwnsSource=true;silhouette.SourceEntity=owner.Session.Scene.Representations.FirstOrDefault(e=>(string)e.Parameters["entity_path"]=="/world/lidar")?.entity_idx;}
            if(next==TutorialStep.Costmap)owner.WorkspacePanels.SetFilter("3D");
            if(next==TutorialStep.Welcome)owner.NavigationMenu.gameObject.SetActive(true);
            if(next==TutorialStep.Welcome)owner.ConnectionWizard.ShowWelcome(Continue,Skip);
            if(next==TutorialStep.Library)owner.ConnectionWizard.ShowNormalHome();
            if(next==TutorialStep.Go2){owner.ConnectionWizard.TutorialExamples=true;owner.ConnectionWizard.ShowNormalHome();}
            if(next==TutorialStep.Introduction){owner.ConnectionWizard.CloseMenu();narration.transform.parent.gameObject.SetActive(true);narration.gameObject.SetActive(true);artwork.BeginExamples();}
        }
        public void Continue(){if(Step==TutorialStep.Welcome)Enter(TutorialStep.Introduction);else if(Step==TutorialStep.Introduction&&!introLeaving){introLeaving=true;introExit=0;}}
        public async void Skip(){
            if(Closing||!Running)return;Closing=true;SetVisuals(false);silhouette.Visible=false;artwork.EndExamples();narration.transform.parent.gameObject.SetActive(false);Step=TutorialStep.Done;WorkspacePassthrough.StartupOpacity=0;owner.Manipulator?.Release();router?.CancelCapturedInput();
            try{if(tutorialOwnsSource){closing=owner.CloseTutorialRecordingAsync();await closing;}}
            catch(Exception error){Debug.LogException(error);owner.ConnectionWizard.ReportFailure("Could not close the recording. Restart the app.");}
            finally{if(!tutorialOwnsSource&&restoreWorkspace&&owner.Ready)owner.motion.requested=true;restoreWorkspace=false;Closing=false;owner.ConnectionWizard.EndTutorialLibrary();owner.ConnectionWizard.ShowNormalHome();InvokeDeferred();}
        }
        void Complete(bool closeMenu){artwork.EndExamples();narration.transform.parent.gameObject.SetActive(false);Step=TutorialStep.Done;Paused=false;SetVisuals(false);silhouette.Visible=false;circleOutline.enabled=false;owner.ConnectionWizard.EndTutorialLibrary();router?.RequireInputRelease();if(closeMenu)owner.ConnectionWizard.CloseMenu();InvokeDeferred();}
        void InvokeDeferred(){var pending=deferred;deferred=null;pending?.Invoke();}
        void SetVisuals(bool show){if(overlay!=null)overlay.gameObject.SetActive(show);if(outlineRoot!=null)outlineRoot.SetActive(show&&outlineFrame!=null);if(calloutRoot!=null)calloutRoot.SetActive(show&&outlineFrame!=null);if(circleOutline!=null&&!show)circleOutline.enabled=false;}
        void Update(){
            if(owner==null)return;ObserveLaunch();if(!Running)return;if(applicationPaused||!Application.isFocused&&!Application.isBatchMode)return;
            float dt=Time.unscaledDeltaTime;
            if(Paused){pauseElapsed+=dt;if(pauseElapsed>.2f&&owner.ConnectionWizard?.Visible!=true){Paused=false;releaseRequired=true;if(Step==TutorialStep.Welcome)owner.ConnectionWizard.ShowWelcome(Continue,Skip);else if(Step==TutorialStep.Library)owner.ConnectionWizard.ShowNormalHome();else if(Step==TutorialStep.Go2)owner.ConnectionWizard.ShowNormalHome();}
                if(recording!=null&&owner.LocalPackageIdentity!=recording){tutorialOwnsSource=false;Complete(false);}UpdateOverlay();return;}
            elapsed+=dt;
            if(Step==TutorialStep.Boot){if(!bootStarted){var device=UnityEngine.XR.InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.Head);if(!Application.isEditor&&(!device.isValid||!device.TryGetFeatureValue(UnityEngine.XR.CommonUsages.isTracked,out var tracked)||!tracked))return;PlaceAnchor();artwork.BeginBoot();bootStarted=true;elapsed=0;}artwork.Boot(elapsed);WorkspacePassthrough.StartupOpacity=1-Mathf.SmoothStep(0,1,elapsed-2.5f);if(elapsed>=3.5f){Enter(TutorialStep.Welcome);owner.ConnectionWizard.Place(owner.view.transform);}return;}
            if(Step==TutorialStep.Introduction){float alpha=Mathf.SmoothStep(0,1,elapsed/.6f);if(introLeaving){introExit+=dt;alpha*=1-Mathf.SmoothStep(0,1,introExit/.6f);}artwork.Examples(elapsed,alpha);var c=theme.tutorialAccent;c.a=alpha;narration.color=c;narration.GetComponent<TutorialTextReveal>().SetProgress(Mathf.Clamp01(elapsed/1.6f));if(introLeaving&&introExit>=.6f){artwork.EndExamples();narration.transform.parent.gameObject.SetActive(false);introLeaving=false;Enter(TutorialStep.Go2);}}
            if(Step==TutorialStep.Library&&owner.ConnectionWizard.Page=="local-library")Enter(TutorialStep.Go2);
            if(Step==TutorialStep.Go2&&owner.ConnectionWizard.Message.Contains("Opening")){tutorialOwnsSource=true;Enter(TutorialStep.Loading);}
            if(Step==TutorialStep.Loading){if(owner.Ready&&owner.motion.ContentReady&&!owner.Loading&&owner.motion.Opacity>.9f)Enter(TutorialStep.Move);else if(elapsed>90||owner.ConnectionWizard.LastFailure!=null){Fail("Replay could not open.");return;}}
            if(recording!=null&&owner.LocalPackageIdentity!=recording&&Step>=TutorialStep.Move){tutorialOwnsSource=false;Complete(false);return;}
            if(Step==TutorialStep.Move){moveObserved|=Vector3.Distance(grabOrigin,owner.motion.targetPosition)>=.02f;if(moveObserved&&!owner.Manipulator.Grabbed&&!owner.Manipulator.PointerWorkspaceCaptured)Enter(TutorialStep.Play);}
            if(Step==TutorialStep.Play&&playRequested&&owner.Session?.Timeline.Current.mode=="playing")Enter(TutorialStep.Camera);
            if(Step==TutorialStep.Camera&&highlightAge>=3)Enter(TutorialStep.Plot);
            if(Step==TutorialStep.Plot&&highlightAge>=3)Enter(TutorialStep.Costmap);
            if(Step==TutorialStep.Costmap&&TryTarget(out _,out _,out var source)&&!owner.WorkspacePanels.SourceVisible(source))Enter(TutorialStep.Wrist);
            if(Step==TutorialStep.Finish&&owner.ConnectionWizard?.Visible!=true){Complete(false);return;}
            UpdateOverlay();UpdateTarget();
        }
        void Fail(string reason){Complete(false);owner.ConnectionWizard.ReportFailure(reason);}
        void UpdateOverlay(){if(overlay==null)return;overlay.gameObject.SetActive(Step!=TutorialStep.Boot&&Running);var head=owner.view.transform;overlay.SetPositionAndRotation(head.position+head.forward*.55f-head.up*.34f,head.rotation);MenuOverlay.Apply(overlay);}
        public bool TryCurrentTarget(out Transform frame,out Rect bounds)=>TryTarget(out frame,out bounds,out _);
        bool TryTarget(out Transform frame,out Rect bounds,out uint source){
            frame=null;bounds=default;source=0;
            if(Step==TutorialStep.Welcome)return owner.ConnectionWizard.TryTutorialControl("tour-continue",out frame,out bounds);
            if(Step==TutorialStep.Introduction){frame=advanceFrame;bounds=advanceFrame.rect;return true;}
            if(Step==TutorialStep.Library)return owner.ConnectionWizard.TryTutorialControl("local-library",out frame,out bounds);
            if(Step==TutorialStep.Go2)return owner.ConnectionWizard.TryTutorialControl("example-open-go2-moving",out frame,out bounds);
            if(Step==TutorialStep.Move){frame=owner.MapBase.transform;float radius=owner.MapBase.WorldRadius;bounds=new Rect(-radius,-radius,radius*2,radius*2);return true;}
            if(Step==TutorialStep.Play){frame=owner.Timeline.transform;bounds=TimelinePanel.PlayRect;return true;}
            if(Step==TutorialStep.Camera){var panel=PanelWindowController.Windows.FirstOrDefault(w=>!w.Standalone&&w.Target!=null&&w.ContentInteractive&&(w.Target.GetComponent<Canvas>()?.enabled??true)&&(w.Title.IndexOf("camera",StringComparison.OrdinalIgnoreCase)>=0||w.Title.IndexOf("color_image",StringComparison.OrdinalIgnoreCase)>=0));frame=panel?.Target;if(frame==null)return false;var rect=frame.GetComponent<RectTransform>();if(rect==null||rect.rect.width<1||rect.rect.height<1)return false;bounds=rect.rect;return true;}
            if(Step==TutorialStep.Plot){frame=owner.PlotPanels.FirstOrDefault()?.transform;if(frame!=null){bounds=frame.GetComponent<RectTransform>().rect;return true;}return false;}
            if(Step==TutorialStep.Costmap)return owner.WorkspacePanels.TutorialSourceControl("/world/global_costmap",out frame,out bounds,out source);
            if(Step==TutorialStep.Wrist){frame=owner.NavigationMenu.TutorialSurface;if(frame!=null){bounds=frame.name=="Screen menu"?AppNavigationPanel.ButtonRect:new Rect(-45,-45,90,90);return true;}return false;}
            if(Step==TutorialStep.Finish){var window=PanelWindowController.Windows.FirstOrDefault(w=>w.Standalone&&w.Target==owner.ConnectionWizard.transform);if(window!=null){frame=window.ControlFrame;bounds=window.CloseRect;return true;}}
            return false;
        }
        static string Copy(TutorialStep step)=>step switch {TutorialStep.Welcome=>"Take a quick tour",TutorialStep.Library=>"Open your first replay",TutorialStep.Go2=>"Open Unitree Go2",TutorialStep.Move=>"Drag the circle",TutorialStep.Play=>"Press play",TutorialStep.Camera=>"Recorded camera view",TutorialStep.Plot=>"Motion over time",TutorialStep.Costmap=>"Hide the global costmap",TutorialStep.Wrist=>"Open the main menu",TutorialStep.Finish=>"Close the menu to explore.",_=>""};
        void UpdateTarget(){
            bool found=TryTarget(out var frame,out var bounds,out _);silhouette.Visible=false;
            if(found&&!HighlightReady(frame)){stageWait+=Time.unscaledDeltaTime;if(stageWait>20){Fail("Tour target did not appear.");return;}highlightAge=0;outlineRoot.SetActive(false);calloutRoot.SetActive(false);circleOutline.enabled=false;return;}if(found)highlightAge+=Time.unscaledDeltaTime;silhouette.Visible=found&&Step==TutorialStep.Move;silhouette.Progress=Mathf.Clamp01(highlightAge/theme.tutorialOutlineSeconds);
            if(!found){stageWait+=Time.unscaledDeltaTime;outlineRoot.SetActive(false);calloutRoot.SetActive(false);circleOutline.enabled=false;if(stageWait>15&&Step!=TutorialStep.Wrist&&Step!=TutorialStep.Loading)Fail("Tour target unavailable.");return;}
            stageWait=0;outlineFrame=frame;outlineBounds=bounds;bool spatial=Step==TutorialStep.Move;circleOutline.enabled=spatial;if(spatial){int count=Mathf.Max(2,Mathf.CeilToInt(96*Mathf.Clamp01(highlightAge/theme.tutorialOutlineSeconds)));circleOutline.positionCount=count;var widths=new AnimationCurve();for(int j=0;j<count;j++){float a=(-135+j*360f/95)*Mathf.Deg2Rad;var q=owner.MapBase.Center+new Vector3(Mathf.Sin(a)* (owner.MapBase.WorldRadius+.04f),.004f,Mathf.Cos(a)*(owner.MapBase.WorldRadius+.04f));widths.AddKey(j/(float)(count-1),AngularWidth(q,theme.tutorialStrokeDegrees));}circleOutline.widthMultiplier=1;circleOutline.widthCurve=widths;circleOutline.startColor=circleOutline.endColor=theme.tutorialAccent;float radius=owner.MapBase.WorldRadius+.04f;for(int i=0;i<count;i++){float a=(-135+i*360f/95)*Mathf.Deg2Rad;circleOutline.SetPosition(i,owner.MapBase.Center+new Vector3(Mathf.Sin(a)*radius,.004f,Mathf.Cos(a)*radius));}}
            outlineRoot.SetActive(!spatial&&(Step!=TutorialStep.Introduction||elapsed>=3));calloutRoot.SetActive(Step!=TutorialStep.Introduction);outlineRoot.transform.SetPositionAndRotation(frame.TransformPoint(bounds.center)-frame.forward*.002f,frame.rotation);outlineRoot.transform.localScale=frame.lossyScale;outline.rectTransform.sizeDelta=bounds.size+Vector2.one*10;outline.CameraReference=owner.view;outline.AngularWidth=theme.tutorialStrokeDegrees;outline.Thickness=AngularWidth(outlineRoot.transform.position,theme.tutorialStrokeDegrees)/Mathf.Max(.000001f,frame.lossyScale.x);outline.Progress=Mathf.Clamp01(highlightAge/theme.tutorialOutlineSeconds);outline.color=theme.tutorialAccent;outline.Refresh();
            UpdateAnnotation(frame,bounds,spatial);
            MenuOverlay.Apply(outlineRoot.transform);MenuOverlay.Apply(calloutRoot.transform);
        }
        public static bool Hit(Transform frame,Rect bounds,Ray ray,out float distance){distance=0;return frame!=null&&frame.gameObject.activeInHierarchy&&new Plane(frame.forward,frame.position).Raycast(ray,out distance)&&distance>=0&&distance<=5&&bounds.Contains((Vector2)frame.InverseTransformPoint(ray.GetPoint(distance)));}
        public Transform ContactFrame(Ray ray){if(Running&&Hit(skipFrame,skipFrame.rect,ray,out _))return skipFrame;if(Restricted&&TryTarget(out var f,out var b,out _)&&Hit(f,b,ray,out _))return f;return null;}
        public bool ExtraRaycast(Ray ray,out float distance){distance=float.PositiveInfinity;if(!Running||Step==TutorialStep.Boot)return false;if(Hit(skipFrame,skipFrame.rect,ray,out var d))distance=d;if(Restricted&&TryTarget(out var frame,out var bounds,out _)&&Step!=TutorialStep.Move&&Hit(frame,bounds,ray,out d))distance=Mathf.Min(distance,d);return !float.IsPositiveInfinity(distance);}
        public bool TryNear(Vector3 tip,out Ray ray,out float distance){ray=default;distance=float.PositiveInfinity;if(!Running||Step==TutorialStep.Boot)return false;Transform best=null;float nearest=float.PositiveInfinity; // Local candidates avoid capturing an out parameter in callbacks.
            if(Hit(skipFrame,skipFrame.rect,new Ray(tip-skipFrame.forward*.1f,skipFrame.forward),out var hit)){nearest=Mathf.Abs(hit-.1f);if(nearest<.06f)best=skipFrame;}
            if(Restricted&&Step!=TutorialStep.Move&&TryTarget(out var frame,out var bounds,out _)&&Hit(frame,bounds,new Ray(tip-frame.forward*.1f,frame.forward),out hit)){float d=Mathf.Abs(hit-.1f);if(d<.06f&&d<nearest){best=frame;nearest=d;}}
            distance=nearest;if(best==null)return false;ray=new Ray(tip-best.forward*.1f,best.forward);return true;
        }
        public bool Route(Ray ray,bool held,int source){
            if(!Running)return false;bool pressed=held&&!heldBefore;heldBefore=held;
            if(Step==TutorialStep.Boot)return true;
            bool skipHit=Hit(skipFrame,skipFrame.rect,ray,out _);skip.color=skipHit?theme.hover:theme.title;
            if(releaseRequired){if(!held)releaseRequired=false;return Restricted||skipHit;}
            if(skipHit){if(pressed)Skip();return true;}
            if(Paused)return false;
            ControlHover.UpdateAll(default,false,float.NegativeInfinity);PanelWindowController.UpdateHover(default,float.NegativeInfinity);owner.ClearPointHover();
            var nav=owner.NavigationMenu;if(nav.RaycastDistance(ray,out _)){nav.Pointer(ray,pressed,held);return true;}nav.Release();
            bool hit=TryTarget(out var frame,out var bounds,out _)&&Step!=TutorialStep.Move&&Hit(frame,bounds,ray,out _);
            if(Step==TutorialStep.Move){if(owner.Manipulator.PointerWorkspaceCaptured){if(held)owner.Manipulator.UpdatePointerWorkspaceGrab(ray);else owner.Manipulator.EndPointerWorkspaceGrab();}else if(pressed&&(source==1||source==4))owner.Manipulator.BeginPointerWorkspaceGrab(ray,source);return true;}
            if(Step==TutorialStep.Introduction){advance.color=hit?theme.hover:theme.title;if(hit&&pressed)Continue();return true;}
            if(Step==TutorialStep.Welcome&&owner.ConnectionWizard.TryControlRect("tour-skip",out var skipRect)&&Hit(owner.ConnectionWizard.transform,skipRect,ray,out _)){if(pressed)Skip();return true;}
            if(Step==TutorialStep.Welcome||Step==TutorialStep.Library||Step==TutorialStep.Go2){owner.ConnectionWizard.Pointer(hit?ray:default,hit&&pressed,hit&&held);if(hit&&pressed&&Step==TutorialStep.Go2){tutorialOwnsSource=true;Enter(TutorialStep.Loading);}return true;}
            if(Step==TutorialStep.Play){owner.Timeline.Pointer(hit?ray:default,hit&&pressed,hit&&held);if(hit&&pressed)playRequested=true;return true;}
            if(Step==TutorialStep.Costmap){owner.WorkspacePanels.Pointer(hit?ray:default,hit&&pressed,hit&&held);return true;}
            if(Step==TutorialStep.Finish&&hit){var window=PanelWindowController.Windows.FirstOrDefault(w=>w.Standalone&&w.Target==owner.ConnectionWizard.transform);window?.Pointer(ray,pressed,held);}
            return true;
        }
        void OnApplicationPause(bool paused){applicationPaused=paused;if(paused){router?.CancelCapturedInput();owner?.Manipulator?.Release();heldBefore=false;releaseRequired=true;}}
        void OnDestroy(){if(Active==this)Active=null;WorkspacePassthrough.StartupOpacity=0;if(leaderMaterial!=null)Destroy(leaderMaterial);}
    }
}
