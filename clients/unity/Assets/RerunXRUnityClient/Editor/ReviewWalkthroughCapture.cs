#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;
using System.Diagnostics;
using Debug=UnityEngine.Debug;
using Unity.Collections;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Records startup, the full tutorial, menu navigation, and the extended input demonstrations.</summary>
    [InitializeOnLoad]
    public static class ReviewWalkthroughCapture
    {
        const string Key="rerunxr.review.capture";
        const int Width=1080,Height=810;
        static readonly List<object> frames=new List<object>();
        static readonly List<object> chapters=new List<object>();
        static readonly HashSet<TutorialStep> tutorialSteps=new HashSet<TutorialStep>();
        static readonly TutorialStep[] requiredTutorialSteps={TutorialStep.Boot,TutorialStep.Welcome,TutorialStep.Introduction,TutorialStep.Go2,TutorialStep.Robot,TutorialStep.Sees,TutorialStep.Move,TutorialStep.Scale,TutorialStep.Camera,TutorialStep.Play,TutorialStep.RobotPlayback,TutorialStep.Entities,TutorialStep.AccumulatedMap,TutorialStep.Wrist,TutorialStep.Finish,TutorialStep.Explore,TutorialStep.Assistant,TutorialStep.Done};
        static WristMenuPoseFixture wristPose;static PreferenceVerificationScope preferences;static Process encoder;static ReviewFrameEncoder encoderFrames;static BinaryWriter audio;static bool audioStarted;
        static bool finishing,finalized,encoderStarted,encoderKillRequested;static Exception finishError;static double drainDeadline,encoderExitDeadline,killDeadline;static long skippedCaptureFrames;
        static bool captureFrameAdmitted;static Exception captureAdmissionError;
        const double EncoderStallSeconds=30,EncoderDrainSeconds=30,EncoderExitSeconds=30,EncoderKillSeconds=5;
        static double RealSeconds=>Stopwatch.GetTimestamp()/(double)Stopwatch.Frequency;
        static ReviewNarrationAudit narration;
        static ReviewTrackedPointerDemonstration inputDemonstration;
        static RenderTexture target;static Texture2D pixels;
        static double start,nextFrame,entered,dataShown=-1;static int index,menuStage=-1;
        static bool initialized,dragging,dragReleased,scaling,scaledOnce;static Ray scaleRay;static Ray dragRay;static string clickedTarget;
        static double dragStartedAt,scaleStartedAt;
        static Quaternion stepFacing;static Ray previewRay;static bool previewStarted,previewFinished;static double previewBegan;
        static int sourceNavigationStage=-1,sourceLibraryPages;static readonly string[] exampleIds={"ur5-hanoi","nuscenes","hocap","openneuro-mri","mast3r-slam"};
        static TutorialStep observed=(TutorialStep)(-1);
        static bool Short=>Environment.GetEnvironmentVariable("RERUN_XR_SHORT_REVIEW")=="1";
        static bool tutorialCompleted,shortHomeCompleted;
        static bool Natural=>Short||Environment.GetEnvironmentVariable("RERUN_XR_NATURAL_PLAYTHROUGH")=="1";
        static string Folder=>Environment.GetEnvironmentVariable("RERUN_XR_REVIEW_CAPTURE");
        static ReviewWalkthroughCapture(){if(SessionState.GetBool(Key,false))preferences=new PreferenceVerificationScope();EditorApplication.update+=Bootstrap;}
        public static void Run()
        {
            if(string.IsNullOrEmpty(Folder))throw new InvalidOperationException("RERUN_XR_REVIEW_CAPTURE is required");
            Directory.CreateDirectory(Folder);Directory.CreateDirectory(Path.Combine(Folder,"frames"));
            Environment.SetEnvironmentVariable("RERUN_XR_VERIFY_ONBOARDING","1");
            Environment.SetEnvironmentVariable("RERUN_XR_TOKEN",null);Environment.SetEnvironmentVariable("RERUN_XR_CONNECT_CODE",null);
            preferences=new PreferenceVerificationScope();EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            var owner=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();owner.endpoint="ws://127.0.0.1:1/ws";
            SessionState.SetBool(Key,true);SessionState.SetString(Key+"deadline",DateTime.UtcNow.AddMinutes(120).Ticks.ToString());EditorApplication.isPlaying=true;
        }
        static void Click(WorkspacePresenter p,Transform frame,Rect bounds)
        {
            Vector3 point=frame.TransformPoint(bounds.center);var ray=new Ray(point-frame.forward*.2f,frame.forward);
            var input=p.GetComponent<TimelinePointerInput>();input.SubmitRay(ray,false);input.SubmitRay(ray,true);input.SubmitRay(ray,false);
        }
        static bool Target(WorkspacePresenter p){if(narration?.NarrationComplete()!=true||!p.Onboarding.SampleIntroductionOnly&&p.Onboarding.HighlightSeconds<.25f)return false;var key=menuStage+":"+p.Onboarding.Step;if(clickedTarget==key||!p.Onboarding.TryCurrentTarget(out var frame,out var bounds))return false;if(p.Onboarding.Step==TutorialStep.Wrist&&wristPose?.Ready!=true)return false;var targetPoint=frame.TransformPoint(bounds.center);var targetRay=new Ray(targetPoint-frame.forward*.2f,frame.forward);if(ButtonActivationGuard.Blocks(targetRay,p.GetComponent<TimelinePointerInput>().NearestUiDistance(targetRay)))return false;clickedTarget=key;Click(p,frame,bounds);return true;}
        static bool AssistantTarget(WorkspacePresenter p){
            if(!p.Onboarding.AssistantIntroductionComplete||narration?.NarrationComplete()!=true)return false;
            var narrator=p.AssistantNarrator;var ray=new Ray(p.view.transform.position,(narrator.SpherePosition-p.view.transform.position).normalized);
            if(!narrator.Raycast(ray,out _))throw new InvalidOperationException("Final tutorial target is not the actual persistent sphere");
            var input=p.GetComponent<TimelinePointerInput>();input.SubmitRay(ray,false);input.SubmitRay(ray,true);input.SubmitRay(ray,false);
            if(p.Onboarding.Step!=TutorialStep.Done)throw new InvalidOperationException("Actual sphere activation did not finish the tutorial");return true;
        }
        static bool Control(WorkspacePresenter p,string name,bool press=true)
        {
            if(!p.ConnectionWizard.Interactive||!p.ConnectionWizard.TryControlRect(name,out var bounds))return false;
            if(press){var point=p.ConnectionWizard.transform.TransformPoint(bounds.center);var ray=new Ray(point-p.ConnectionWizard.transform.forward*.2f,p.ConnectionWizard.transform.forward);if(ButtonActivationGuard.Blocks(ray,p.GetComponent<TimelinePointerInput>().NearestUiDistance(ray)))return false;Click(p,p.ConnectionWizard.transform,bounds);}
            else{var point=p.ConnectionWizard.transform.TransformPoint(bounds.center);p.GetComponent<TimelinePointerInput>().SubmitRay(new Ray(point-p.ConnectionWizard.transform.forward*.2f,p.ConnectionWizard.transform.forward),false);}
            return true;
        }
        static bool OpenExampleThroughMenu(WorkspacePresenter p,string identity)
        {
            if(sourceNavigationStage!=menuStage){sourceNavigationStage=menuStage;sourceLibraryPages=0;}
            if(!p.ConnectionWizard.PresentationOpen){
                if(wristPose?.Ready!=true)return false;
                var frame=p.NavigationMenu.TutorialSurface;if(frame==null)return false;
                var bounds=new Rect(-45,-45,90,90);var point=frame.TransformPoint(bounds.center);var ray=new Ray(point-frame.forward*.2f,frame.forward);
                if(!p.NavigationMenu.RaycastDistance(ray,out _)||ButtonActivationGuard.Blocks(ray,p.GetComponent<TimelinePointerInput>().NearestUiDistance(ray)))return false;
                Click(p,frame,bounds);return false;
            }
            if(!p.ConnectionWizard.Interactive)return false;
            if(p.ConnectionWizard.Page=="home"){Control(p,"local-library");return false;}
            if(p.ConnectionWizard.Page!="local-library")throw new InvalidOperationException("Replay navigation left the normal library flow: "+p.ConnectionWizard.Page);
            if(p.ConnectionWizard.TryControlRect("example-open-"+identity,out _))return Control(p,"example-open-"+identity)&&p.ConnectionWizard.OpeningRecording;
            if(sourceLibraryPages>=3)throw new InvalidOperationException("Replay card missing from the normal library: "+identity);
            if(Control(p,"local-next"))sourceLibraryPages++;
            return false;
        }
        static bool Back(WorkspacePresenter p)
        {
            if(!p.ConnectionWizard.Interactive)return false;
            var window=PanelWindowController.Windows.First(w=>w.Standalone&&w.Target==p.ConnectionWizard.transform);
            Click(p,window.ControlFrame,window.BackRect);return p.ConnectionWizard.Page=="home";
        }
        static void Chapter(string title){chapters.Add(new{title,seconds=index/30.0,frame=index});}
        static void Bootstrap(){if(finishing)PollFinish();else if(!initialized)Update();}
        public static void Tick(){if(initialized)Update();}
        static bool AdmitCaptureFrame()
        {
            captureFrameAdmitted=false;
            if(!initialized||finishing)return false;
            try{captureFrameAdmitted=encoderFrames.CanAcceptFrame;}
            catch(Exception error){captureAdmissionError=error;}
            return captureFrameAdmitted;
        }
        static bool? PriorMapVisible(WorkspacePresenter p)
        {
            var source=(p.Session?.Recording?["entities"] as JArray)?.FirstOrDefault(entity=>(string)entity["path"]=="/world/prior_map");
            return source?["entity_idx"]!=null&&p.WorkspacePanels!=null?(bool?)p.WorkspacePanels.SourceVisible((uint)source["entity_idx"]):null;
        }
        static bool Record(WorkspacePresenter p,double now)
        {
            if(!captureFrameAdmitted){skippedCaptureFrames++;return false;}
            var camera=p.view;var previous=camera.targetTexture;var active=RenderTexture.active;
            // Hide only the editor recovery HUD in the compact capture, without changing navigation state.
            var navigation=Short?p.NavigationMenu.transform.Find("Screen menu")?.GetComponent<Canvas>():null;bool navigationEnabled=navigation!=null&&navigation.enabled;
            var wristOutline=Natural&&p.Onboarding.Step==TutorialStep.Wrist?p.transform.Find("Tutorial target outline"):null;bool outlineEnabled=wristOutline!=null&&wristOutline.gameObject.activeSelf;
            var wristLeader=Natural&&p.Onboarding.Step==TutorialStep.Wrist?p.transform.Find("Tutorial annotation")?.GetComponent<LineRenderer>():null;bool leaderEnabled=wristLeader!=null&&wristLeader.enabled;
            try{if(navigation!=null)navigation.enabled=false;if(wristOutline!=null)wristOutline.gameObject.SetActive(false);if(wristLeader!=null)wristLeader.enabled=false;Canvas.ForceUpdateCanvases();camera.targetTexture=target;p.RenderForReview();inputDemonstration?.Draw();camera.Render();RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,Width,Height),0,0);pixels.Apply();
                var bytes=pixels.GetRawTextureData<byte>().ToArray();if(!encoderFrames.TryEnqueue(index,bytes))throw new InvalidOperationException("A pre-admitted capture lost its encoder slot");
                var name=index.ToString("D6")+".jpg";
                if(index%15==0)File.WriteAllBytes(Path.Combine(Folder,"frames",name),pixels.EncodeToJPG(94));
                var clip=p.SpatialPresentation?.Initialized==true?(float[])new[]{p.SpatialPresentation.PresentedClip.Normal.x,p.SpatialPresentation.PresentedClip.Normal.y,p.SpatialPresentation.PresentedClip.Normal.z}:null;
                frames.Add(new{prior_map_visible=PriorMapVisible(p),circle_clip_normal=clip,nontext_swoosh_count=p.GetComponentsInChildren<NarrativeBrushVolume>().Count(brush=>brush.GetComponentInParent<NarrativeScreen>()==null),file=name,seconds=index/30.0,chapter=inputDemonstration?.Demo=="controller"?"Controller input":inputDemonstration?.Demo=="hand_tracking"?"Hand tracking input":menuStage>=0?"Main menu":observed==TutorialStep.Boot?"Startup":"Tutorial",step=observed.ToString(),input_demo=inputDemonstration?.Demo,input_demo_action=inputDemonstration?.ActionKey,input_demo_side=inputDemonstration?.Side,input_demo_result=inputDemonstration?.Result,input_demo_reticle_visible=inputDemonstration?.ReticleVisible,input_demo_rail_fraction=inputDemonstration?.LastRailFraction,example=p.ActiveExampleTitle,example_id=p.ActiveExampleId,manifest_sha256=p.LocalPackageIdentity,menu_page=p.ConnectionWizard.Page,menu_stage=menuStage,external_menu_visible=p.NavigationMenu.transform.Find("Screen menu")?.GetComponent<Canvas>()?.enabled==true,point_draws=p.points.LastDrawPairs,persistent_labels=p.GetComponentsInChildren<RecordedSubjectAnnotation>(true).Count(annotation=>annotation.IsFor(p)&&annotation.Visible),loading=p.Loading,opening_recording=p.ConnectionWizard.OpeningRecording,content_ready=p.motion.ContentReady,opening_held=p.motion.OpeningHeld,menu_suspended=p.motion.MenuSuspended,menu_visibility=p.motion.MenuVisibility,workspace_requested=p.motion.requested,workspace_scale=p.motion.targetScale,rendered_scale=p.motion.transform.localScale.x,workspace_position=p.motion.transform.position.ToString(),map_center=p.MapBase.Center.ToString(),narrator=narration.ObserveFrame()});
                if(audioStarted){int count=AudioRenderer.GetSampleCountForCaptureFrame();using(var samples=new NativeArray<float>(count*2,Allocator.Temp)){if(!AudioRenderer.Render(samples))throw new InvalidOperationException("Unity offline DSP failed at capture frame "+index);foreach(float sample in samples)audio.Write(sample);}}
                narration.DrainAudio();
                index++;PresentationTime.CaptureSeconds=index/30.0;return true;
            }finally{camera.targetTexture=previous;RenderTexture.active=active;if(navigation!=null)navigation.enabled=navigationEnabled;if(wristOutline!=null)wristOutline.gameObject.SetActive(outlineEnabled);if(wristLeader!=null)wristLeader.enabled=leaderEnabled;}
        }
        static void Update()
        {
            if(finishing||!SessionState.GetBool(Key,false)||!EditorApplication.isPlaying)return;
            try{
                double now=index/30.0;if(DateTime.UtcNow.Ticks>long.Parse(SessionState.GetString(Key+"deadline","0")))throw new TimeoutException("Review walkthrough timed out");
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p?.Onboarding==null)return;
                if(!initialized){
                    p.GetComponent<TimelinePointerInput>().enabled=false;foreach(var b in p.view.GetComponents<Behaviour>())if(b.GetType().Name.Contains("TrackedPoseDriver"))b.enabled=false;
                    p.view.transform.SetPositionAndRotation(new Vector3(0,1.3f,-2),Quaternion.identity);p.view.fieldOfView=64;p.view.aspect=Width/(float)Height;p.view.stereoTargetEye=StereoTargetEyeMask.None;WorkspacePassthrough.CaptureGradient=true;narration=new ReviewNarrationAudit(p,Folder);p.Onboarding.SendMessage("PlaceAnchor");p.Onboarding.RestartForLaunch();p.GetComponentInChildren<StartupArtwork>(true)?.Boot(0);
                    target=new RenderTexture(Width,Height,24);target.Create();pixels=new Texture2D(Width,Height,TextureFormat.RGB24,false);start=0;PresentationTime.Capturing=true;PresentationTime.CaptureSeconds=0;Time.captureDeltaTime=1f/30;
                    encoder=new Process{StartInfo=new ProcessStartInfo("/opt/homebrew/bin/ffmpeg","-hide_banner -loglevel error -y -f rawvideo -pixel_format rgb24 -video_size 1080x810 -framerate 30 -i pipe:0 -vf vflip -c:v h264_videotoolbox -b:v 8000000 -pix_fmt yuv420p \""+Path.Combine(Folder,"rendered.mp4")+"\""){UseShellExecute=false,RedirectStandardInput=true}};if(!encoder.Start())throw new InvalidOperationException("Video encoder did not start");encoderStarted=true;encoderFrames=new ReviewFrameEncoder(encoder.StandardInput.BaseStream,Width*Height*3,closeInput:encoder.StandardInput.Close);audio=new BinaryWriter(File.Create(Path.Combine(Folder,"audio.f32")));audioStarted=AudioRenderer.Start();if(!audioStarted)throw new InvalidOperationException("Real Unity offline DSP capture did not start");
                    ReviewCaptureClock.Install(AdmitCaptureFrame);p.gameObject.AddComponent<ReviewCaptureFrameDriver>().CaptureTick=Tick;initialized=true;Chapter("Startup / launch screen");return;
                }
                if(captureAdmissionError!=null)throw new IOException("Review capture admission failed",captureAdmissionError);
                encoderFrames.ThrowIfFailed();
                if(encoderFrames.Inspect().pending_without_progress_ms>EncoderStallSeconds*1000)throw new TimeoutException("Review encoder made no pipe progress for "+EncoderStallSeconds+" seconds");
                if(inputDemonstration!=null)
                {
                    narration.BeginFrame(index);
                    bool completed=captureFrameAdmitted&&inputDemonstration.Tick(now);
                    if(Record(p,now)&&completed)Finish(null);
                    return;
                }
                var tour=p.Onboarding;
                bool openingNextExample=!Short&&!Natural&&menuStage>=11&&menuStage<11+exampleIds.Length*2&&(menuStage-11)%2==0&&!p.ConnectionWizard.PresentationOpen;
                if(tour.Step==TutorialStep.Wrist||openingNextExample){if(wristPose==null)wristPose=new WristMenuPoseFixture(p.NavigationMenu);wristPose.Present(p.view);}else if(wristPose!=null){wristPose.Dispose();wristPose=null;}
                narration.BeginFrame(index);
                if(tour.Step!=observed){observed=tour.Step;if(observed==TutorialStep.Scale&&dragging){dragging=false;dragReleased=true;scaleRay=dragRay;}stepFacing=p.view.transform.rotation;entered=now;previewStarted=previewFinished=false;if(observed==TutorialStep.Welcome)Chapter(Short?"Complete tutorial":"Tutorial flow");}
                if(menuStage<0)tutorialSteps.Add(observed);
                float age=(float)(now-entered);
                if(Natural)p.view.transform.position=new Vector3(.018f*Mathf.Sin((float)now*.33f),1.3f+.006f*Mathf.Sin((float)now*.41f),-2+.012f*Mathf.Sin((float)now*.27f));
                if(dragging){float gestureAge=(float)(now-dragStartedAt);var ray=dragRay;ray.origin+=Vector3.right*(.10f*Mathf.SmoothStep(0,1,gestureAge/(Natural?1.3f:.8f)));bool held=gestureAge<(Natural?1.3f:.8f);p.GetComponent<TimelinePointerInput>().SubmitRay(ray,held);if(!held){dragging=false;dragReleased=true;}}
                if(observed==TutorialStep.Scale&&!scaling&&!scaledOnce&&p.Manipulator.PointerWorkspaceCaptured)p.GetComponent<TimelinePointerInput>().SubmitRay(scaleRay,true);
                if(scaling){float gestureAge=(float)(now-scaleStartedAt);var input=p.GetComponent<TimelinePointerInput>();input.SubmitRay(scaleRay,gestureAge<1);if(gestureAge<1)p.Manipulator.ScalePointerWorkspace(PresentationTime.DeltaTime*.75f);else{scaling=false;scaledOnce=true;}}

                if(observed==TutorialStep.Robot&&!previewFinished&&age>2.8f&&narration.NarrationComplete()){
                    var model=p.GetComponentInChildren<ExampleHero>()?.GetComponentsInChildren<MeshRenderer>().FirstOrDefault();
                    if(model!=null){var input=p.GetComponent<TimelinePointerInput>();if(!previewStarted){previewRay=new Ray(p.view.transform.position,(model.bounds.center-p.view.transform.position).normalized);input.SubmitRay(previewRay,false);previewStarted=true;previewBegan=now;}
                        float previewAge=(float)(now-previewBegan);if(previewAge<.3f)input.SubmitRay(previewRay,false);else if(previewAge<1.1f){var moved=previewRay;moved.origin+=p.view.transform.right*((previewAge-.3f)*.12f);input.SubmitRay(moved,true);}else{input.SubmitRay(previewRay,false);previewFinished=true;}}
                }

                if(menuStage<0){
                    Vector3? look=null;
                    if(observed==TutorialStep.Robot)look=p.view.transform.position+Vector3.forward*.85f-Vector3.up*.15f;
                    else if(observed==TutorialStep.Move||observed==TutorialStep.Scale)look=p.MapBase.Center+Vector3.up*.10f;
                    else if(observed==TutorialStep.RobotPlayback||observed==TutorialStep.Play||observed==TutorialStep.Camera||observed==TutorialStep.Entities||observed==TutorialStep.AccumulatedMap){if(tour.TryCurrentTarget(out var f,out var b))look=f.TransformPoint(b.center);}
                    if(Natural&&age<2&&(observed==TutorialStep.Camera||observed==TutorialStep.Entities))look=p.view.transform.position+stepFacing*Vector3.forward;
                    var rotation=look.HasValue?Quaternion.LookRotation(look.Value-p.view.transform.position,Vector3.up):Quaternion.identity;
                    p.view.transform.rotation=Quaternion.Slerp(p.view.transform.rotation,rotation,1-Mathf.Exp(-PresentationTime.DeltaTime*(Natural?2:4)));
                }else {var desired=p.ConnectionWizard.PresentationOpen?Quaternion.LookRotation(p.ConnectionWizard.transform.position-p.view.transform.position,Vector3.up):tour.SampleIntroductionOnly&&tour.Step==TutorialStep.Robot?Quaternion.Euler(10,0,0):(Natural?menuStage>=2:menuStage>=10)&&tour.Step==TutorialStep.Done&&p.Ready?Quaternion.LookRotation(p.MapBase.Center+Vector3.up*.10f-p.view.transform.position,Vector3.up):Quaternion.identity;p.view.transform.rotation=Quaternion.Slerp(p.view.transform.rotation,desired,1-Mathf.Exp(-PresentationTime.DeltaTime*(Natural?2:4)));}
                if(!Natural&&menuStage>=0&&menuStage<=8)p.view.transform.position=new Vector3(.045f*Mathf.Sin((float)now*.9f),1.3f,-2);
                if(!Record(p,now))return;
                if(menuStage>=0){NormalMenu(p,now);return;}
                if(!narration.NarrationComplete())return;
                switch(observed){
                    case TutorialStep.Welcome:if(age>(Natural?3:2)&&tour.Narration.Interactive&&tour.HighlightSeconds>.5f)Target(p);break;
                    case TutorialStep.Introduction:if(tour.StepSeconds>5)Target(p);break;
                    case TutorialStep.Go2:if(age>(Natural?3:2)&&p.ConnectionWizard.Interactive)Target(p);break;
                    case TutorialStep.Robot:if(age>(Natural?5:4)&&tour.HighlightSeconds>1&&(!previewStarted||previewFinished))Target(p);break;
                    case TutorialStep.Move:
                        if(age<(Natural?2.5f:1.5f))break;
                        var input=p.GetComponent<TimelinePointerInput>();
                        if(!dragging&&!dragReleased){dragRay=new Ray(p.view.transform.position,(p.MapBase.Center-p.view.transform.position).normalized);input.SubmitRay(dragRay,false);input.SubmitRay(dragRay,true);dragging=true;dragStartedAt=now;}
                        break;
                    case TutorialStep.Scale:
                        if(scaleStartedAt>0&&now-scaleStartedAt>8)throw new InvalidOperationException("Scale gesture did not advance the tutorial");
                        if(age>(Natural?2.5f:1.5f)&&!scaledOnce&&!scaling&&!dragging){if(!p.Manipulator.PointerWorkspaceCaptured)throw new InvalidOperationException("Accepted grab capture was lost before scaling; capture must advance without release/regrab");scaleRay=dragRay;p.GetComponent<TimelinePointerInput>().SubmitRay(scaleRay,true);scaling=true;scaleStartedAt=now;}
                        break;
                    case TutorialStep.Play:if(age>(Natural?3:1.5f)&&tour.HighlightSeconds>.75f&&p.Timeline.Interactive)Target(p);break;
                    case TutorialStep.AccumulatedMap:if(age>(Natural?3:2))Target(p);break;
                    case TutorialStep.Wrist:if(age>(Natural?3:1.8f))Target(p);break;
                    case TutorialStep.Finish:if(age>(Natural?3:1.8f)&&p.ConnectionWizard.Interactive)Target(p);break;
                    case TutorialStep.Explore:if(age>(Natural?3:2)&&tour.Narration.Interactive)Target(p);break;
                    case TutorialStep.Assistant:if(age>(Natural?3:2)&&tour.HighlightSeconds>.75f)AssistantTarget(p);break;
                    case TutorialStep.Done:
                        if(tour.Closing||tour.Narration.Visible)break;
                        if(!p.Ready)throw new InvalidOperationException("Tutorial ended before the replay was ready: "+p.ConnectionWizard.Message);
                        if(!requiredTutorialSteps.All(tutorialSteps.Contains))throw new InvalidOperationException("Walkthrough skipped tutorial steps: "+string.Join(", ",requiredTutorialSteps.Where(step=>!tutorialSteps.Contains(step))));
                        tutorialCompleted=true;
                        Chapter("Main menu outside tutorial");menuStage=0;entered=now;if(!Natural)p.view.transform.rotation=Quaternion.identity;p.ShowMainMenu();break;
                }
            }catch(Exception error){Finish(error);}
        }
        static void NormalMenu(WorkspacePresenter p,double now)
        {
            if(Short){if(now-entered>=3&&p.ConnectionWizard.Page=="home"&&p.ConnectionWizard.Interactive&&narration.NarrationComplete()){shortHomeCompleted=true;Finish(null);}return;}
            if(Natural){NaturalMenu(p,now);return;}
            if(now-entered<1.6)return;bool advance=false;
            switch(menuStage){
                case 0:advance=Control(p,"carousel-right");break;
                case 1:advance=Control(p,"carousel-left");break;
                case 2:advance=Control(p,"local-library")&&p.ConnectionWizard.Page=="local-library";break;
                case 3:advance=Back(p);break;
                case 4:advance=Control(p,"connect-rerun")&&p.ConnectionWizard.Page=="connect";break;
                case 5:advance=Back(p);break;
                case 6:advance=Control(p,"preferences")&&p.ConnectionWizard.Page=="settings";break;
                case 7:advance=Back(p);break;
                case 8:advance=Control(p,"example-open-go2-moving");if(advance)Chapter("Example: Unitree Go2");break;
                case 9:if(p.Onboarding.SampleIntroductionOnly&&p.Onboarding.Step==TutorialStep.Robot&&p.Onboarding.StepSeconds>8)advance=Target(p);break;
                case 10:if(p.Onboarding.Step==TutorialStep.Done&&p.Ready&&p.OpeningComplete){SixRecordingProof.RequireBound(p,"go2-moving");if(dataShown<0){dataShown=now;if(!p.TimelinePlayingIntent)p.TogglePlayback();}if(now-dataShown>5){dataShown=-1;advance=true;}}break;
                default:
                    int sample=(menuStage-11)/2;
                    if(sample>=exampleIds.Length)
                    {
                        if(narration.NarrationComplete())
                        {
                            wristPose?.Dispose();wristPose=null;
                            inputDemonstration=new ReviewTrackedPointerDemonstration(p,Chapter);
                        }
                        return;
                    }
                    if((menuStage-11)%2==0){advance=OpenExampleThroughMenu(p,exampleIds[sample]);if(advance)Chapter("Example: "+exampleIds[sample]);}
                    else {
                        if(p.Onboarding.Step==TutorialStep.Robot&&p.Onboarding.StepSeconds>8){Target(p);return;}
                        if(p.Onboarding.Step!=TutorialStep.Done||!p.OpeningComplete)return;
                        SixRecordingProof.RequireBound(p,exampleIds[sample]);
                        if(dataShown<0){dataShown=now;if(exampleIds[sample]!="openneuro-mri"&&!p.TimelinePlayingIntent)p.TogglePlayback();}
                        if(exampleIds[sample]=="openneuro-mri"&&p.TensorPanels.FirstOrDefault() is TensorPanelRenderer layer){layer.SelectLayer(Mathf.Lerp(.95f,.33f,Mathf.Clamp01((float)(now-dataShown-2)/4)));}
                        if(now-dataShown>8){dataShown=-1;advance=true;}
                    }
                    break;
            }
            if(advance){menuStage++;entered=now;}
        }
        static void NaturalMenu(WorkspacePresenter p,double now)
        {
            if(now-entered<2)return;
            if(menuStage==0){if(Control(p,"example-open-ur5-hanoi")){Chapter("UR5e RGB-D manipulation");menuStage=1;entered=now;}return;}
            if(menuStage==1){if(p.Onboarding.Step==TutorialStep.Robot&&p.Onboarding.StepSeconds>5.5&&Target(p)){menuStage=2;entered=now;}return;}
            if(p.Onboarding.Step!=TutorialStep.Done||!p.Ready||!p.OpeningComplete)return;
            if(dataShown<0){dataShown=now;if(!p.TimelinePlayingIntent)p.TogglePlayback();}
            // Real uninterrupted rendering, with time to read each step and explore the UR5e recording.
            if(now-dataShown>=8&&now>=90)Finish(null);
        }
        static void Finish(Exception error)
        {
            if(finishing){RememberFinishError(error);return;}
            wristPose?.Dispose();wristPose=null;
            finishing=true;finishError=error;drainDeadline=RealSeconds+EncoderDrainSeconds;
            try{inputDemonstration?.Dispose();}catch(Exception inputError){RememberFinishError(inputError);}finally{inputDemonstration=null;}
            WorkspacePassthrough.CaptureGradient=false;PresentationTime.Capturing=false;Time.captureDeltaTime=0;
            try{ReviewCaptureClock.Uninstall();}catch(Exception clockError){RememberFinishError(clockError);}
            // Seal DSP receipts at the last admitted frame, before the application resumes
            // normal time during the asynchronous encoder drain. No new capture is admitted.
            try{if(audioStarted)AudioRenderer.Stop();}catch(Exception audioError){RememberFinishError(audioError);}finally{audioStarted=false;}
            try{audio?.Dispose();}catch(Exception audioError){RememberFinishError(audioError);}
            if(narration!=null){try{if(finishError==null)RememberFinishError(narration.CompletionError(index));narration.Save();}catch(Exception auditError){RememberFinishError(auditError);}finally{try{narration.Dispose();}catch(Exception auditError){RememberFinishError(auditError);}}}
            if(encoderFrames!=null)encoderFrames.Complete();
            else if(encoderStarted)KillEncoder(); // A startup failure never leaves an owned encoder waiting for EOF.
            Debug.Log("RERUN_XR_CAPTURE_DRAIN frames="+index);
            PollFinish();
        }
        static void RememberFinishError(Exception error){if(error!=null&&finishError==null)finishError=error;}
        static bool EncoderExited=>!encoderStarted||encoder.HasExited;
        static void KillEncoder()
        {
            if(encoderKillRequested)return;
            encoderKillRequested=true;killDeadline=RealSeconds+EncoderKillSeconds;
            try{if(!EncoderExited)encoder.Kill();}catch(Exception error){RememberFinishError(error);}
        }
        static void PollFinish()
        {
            if(!finishing||finalized)return;
            try{
                var statistics=encoderFrames?.Inspect();
                if(statistics?.failure!=null)RememberFinishError(new IOException("Background review encoder failed: "+statistics.failure));
                bool drained=statistics==null||statistics.completed;
                if(encoderKillRequested){
                    if((!drained||!EncoderExited)&&RealSeconds<killDeadline)return;
                    if(!drained||!EncoderExited)RememberFinishError(new TimeoutException("Owned video encoder did not terminate within its cleanup deadline"));
                    FinalizeCapture();return;
                }
                if(!drained){
                    if(RealSeconds>=drainDeadline){RememberFinishError(new TimeoutException("Video encoder queue did not drain within "+EncoderDrainSeconds+" seconds"));KillEncoder();}
                    return;
                }
                if(!EncoderExited){
                    if(encoderExitDeadline==0)encoderExitDeadline=RealSeconds+EncoderExitSeconds;
                    if(RealSeconds>=encoderExitDeadline){RememberFinishError(new TimeoutException("Video encoder did not finish within "+EncoderExitSeconds+" seconds after pipe EOF"));KillEncoder();}
                    return;
                }
                if(encoderStarted&&encoder.ExitCode!=0)RememberFinishError(new IOException("Video encoder failed with exit code "+encoder.ExitCode));
                if(statistics==null||statistics.accepted_frames!=index||statistics.written_frames!=index||frames.Count!=index)RememberFinishError(new InvalidDataException("Encoded frame count differs from the captured metadata/audio frame count"));
                FinalizeCapture();
            }catch(Exception error){RememberFinishError(error);KillEncoder();}
        }
        static void FinalizeCapture()
        {
            if(finalized)return;finalized=true;SessionState.SetBool(Key,false);
            try{preferences?.Dispose();}catch(Exception error){RememberFinishError(error);}
            try{if(target!=null){target.Release();UnityEngine.Object.DestroyImmediate(target);}if(pixels!=null)UnityEngine.Object.DestroyImmediate(pixels);}catch(Exception error){RememberFinishError(error);}
            try{if(EncoderExited)encoder?.Dispose();}catch(Exception error){RememberFinishError(error);}
            // A passed receipt is published only after all admitted frames reached ffmpeg,
            // its input was closed by the worker, and the encoder exited successfully.
            try{File.WriteAllText(Path.Combine(Folder,"capture.json"),JsonConvert.SerializeObject(new{presentation_contract=2,result=finishError==null?"passed":"failed",width=Width,height=Height,audio_sample_rate=AudioSettings.outputSampleRate,capture_timing=new{skipped_capture_updates=skippedCaptureFrames,encoder_pipeline=encoderFrames?.Inspect()},frames,chapters,tutorial_completed=tutorialCompleted,tutorial_steps=tutorialSteps.Select(step=>step.ToString()).ToArray(),tutorial_shown=tutorialSteps.Contains(TutorialStep.Welcome),short_preview=Short,natural_motion=Natural,external_menu_hidden_for_capture=Short,normal_menu_completed=Short?shortHomeCompleted:Natural?menuStage>=2:menuStage>=11+exampleIds.Length*2,assistant_activation="Actual sphere ray click after authored PCM completion; microphone startup omitted by the Editor capture fixture",error=finishError?.ToString(),capture="Unity production rendering with scripted interactions; not headset footage"},Formatting.Indented));}catch(Exception error){RememberFinishError(error);}
            if(finishError!=null)Debug.LogException(finishError);EditorApplication.Exit(finishError==null?0:1);
        }
    }
}
#endif
