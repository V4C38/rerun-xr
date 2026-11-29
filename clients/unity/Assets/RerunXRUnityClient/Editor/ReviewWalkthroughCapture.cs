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
    /// <summary>Records production rendering: startup, the complete tour, then normal menu navigation.</summary>
    [InitializeOnLoad]
    public static class ReviewWalkthroughCapture
    {
        const string Key="rerunxr.review.capture";
        const int Width=1080,Height=810;
        static readonly List<object> frames=new List<object>();
        static readonly List<object> chapters=new List<object>();
        static readonly HashSet<TutorialStep> tutorialSteps=new HashSet<TutorialStep>();
        static readonly TutorialStep[] requiredTutorialSteps={TutorialStep.Boot,TutorialStep.Welcome,TutorialStep.Introduction,TutorialStep.Go2,TutorialStep.Robot,TutorialStep.Sees,TutorialStep.Move,TutorialStep.Scale,TutorialStep.Camera,TutorialStep.Play,TutorialStep.RobotPlayback,TutorialStep.Entities,TutorialStep.AccumulatedMap,TutorialStep.Wrist,TutorialStep.Finish,TutorialStep.Assistant,TutorialStep.Done};
        static PreferenceVerificationScope preferences;static Process encoder;static ReviewFrameEncoder encoderFrames;static BinaryWriter audio;static bool audioStarted;
        static bool finishing,finalized,encoderStarted,encoderKillRequested;static Exception finishError;static double drainDeadline,encoderExitDeadline,killDeadline;static long skippedCaptureFrames;
        static bool captureFrameAdmitted;static Exception captureAdmissionError;
        const double EncoderStallSeconds=30,EncoderDrainSeconds=30,EncoderExitSeconds=30,EncoderKillSeconds=5;
        static double RealSeconds=>Stopwatch.GetTimestamp()/(double)Stopwatch.Frequency;
        static ReviewNarrationAudit narration;
        static ReviewTrackedHandPose simulatedHand;
        static Vector3 simulatedFingertip, simulatedDirection;
        static bool simulatedHeld, haveSimulatedRay, hadInteractionPreference, preferenceOverrideActive, wristPresented;
        static int savedInteractionPreference;
        sealed class HandClick
        {
            public string Key;
            public Transform Frame;
            public Rect Bounds;
            public Vector3 LastPoint;
            public int AdmittedFrames, WaitFrames;
            public bool Wrist;
        }
        static HandClick handClick;
        static string completedClick, interactionPhase, interactionTarget;
        static int moveHoverFrames;

        static RenderTexture target;static Texture2D pixels;
        static double start,nextFrame,entered,dataShown=-1;static int index,menuStage=-1,lastLoggedFrame=-1;
        static bool initialized,dragging,dragReleased,scaling,scaledOnce;static Ray scaleRay;static Ray dragRay;static string clickedTarget;static double clickedAt;static int targetAttempts;
        static double dragStartedAt,scaleStartedAt;
        static Quaternion stepFacing;static Ray previewRay;static bool previewStarted,previewFinished;static double previewBegan;
        static int sourceNavigationStage=-1,sourceLibraryPages,mriSlicePhase;static readonly string[] exampleIds={"ur5-hanoi","nuscenes","hocap","openneuro-mri","mast3r-slam"};
        static TutorialStep observed=(TutorialStep)(-1);
        static bool Short=>Environment.GetEnvironmentVariable("RERUN_XR_SHORT_REVIEW")=="1";
        static bool tutorialCompleted,shortHomeCompleted,playPauseDemonstrated,playResumeDemonstrated;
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
        public static void RunHandPosePreflight(){Environment.SetEnvironmentVariable("RERUN_XR_REVIEW_HAND_PREFLIGHT","1");Run();}
        static void CheckHandPosePreflight(WorkspacePresenter p){
            var camera=p.view.transform;var results=new JArray();bool passed=true;
            foreach(var sample in new[]{("ordinary",new Vector3(0,0,1f),false),("Play",new Vector3(-.12f,-.54f,.49f),false),("Move",new Vector3(0,-.9f,.6f),false),("Wrist",new Vector3(-.22f,.12f,.65f),true),("Assistant",new Vector3(0,-.1f,.85f),true)}){
                camera.rotation=sample.Item1=="Play"||sample.Item1=="Move"?Quaternion.LookRotation(sample.Item2,Vector3.up):Quaternion.identity;
                handClick=sample.Item3?new HandClick{Key="tutorial:"+sample.Item1,Wrist=sample.Item1=="Wrist"}:null;
                var point=camera.position+sample.Item2;HandSample(p,new Ray(camera.position,sample.Item2.normalized),false,point);
                var wrist=simulatedHand.Hand.GetJoint(UnityEngine.XR.Hands.XRHandJointID.Wrist);if(!wrist.TryGetPose(out var pose))throw new InvalidOperationException("Preflight wrist missing");
                var world=camera.parent!=null?camera.parent.TransformPoint(pose.position):pose.position;
                var rotation=camera.parent!=null?camera.parent.rotation*pose.rotation:pose.rotation;
                var ray=TimelinePointerInput.PitchHandRay(new Ray(world,rotation*Vector3.forward),rotation*Vector3.right);var residual=Vector3.Cross(point-ray.origin,ray.direction).magnitude;
                float forward=Vector3.Dot(world-camera.position,Quaternion.Euler(0,camera.eulerAngles.y,0)*Vector3.forward),below=camera.position.y-world.y;
                bool allowed=new HandLaserExtensionState().Advance(true,forward,below,false);
                results.Add(new JObject{["target"]=sample.Item1,["ray_residual_m"]=residual,["wrist_forward_m"]=forward,["wrist_below_eyes_m"]=below,["laser_gate_allowed"]=allowed});
                passed&=residual<=.005f&&allowed;
            }
            handClick=null;File.WriteAllText(Path.Combine(Folder,"hand-pose-preflight.json"),new JObject{["result"]=passed?"passed":"failed",["samples"]=results}.ToString());if(!passed)throw new InvalidOperationException("Hand pose preflight failed: "+results);Debug.Log("RERUN_XR_REVIEW_HAND_POSE_PREFLIGHT_PASS");
        }
        // Feed the production hand subsystem and step the input router deterministically.
        static void HandSample(WorkspacePresenter p, Ray aim, bool held, Vector3? explicitTarget = null)
        {
            var camera = p.view.transform;
            var targetPoint = explicitTarget ?? aim.origin + aim.direction;
            // The wrist/sphere demonstrations deliberately extend the aiming
            // hand in the production gate's yaw-only head frame.
            bool deliberateReach = p.Onboarding.Step == TutorialStep.Wrist || handClick?.Wrist == true || handClick?.Key == "tutorial:Assistant";
            var fingertip = deliberateReach
                ? camera.position + Quaternion.Euler(0, camera.eulerAngles.y, 0) * new Vector3(.12f, -.14f, .56f)
                : camera.TransformPoint(.12f, -.14f + .25f * Mathf.Max(0, -camera.forward.y), .56f);
            if (dragging) fingertip += aim.origin - dragRay.origin;
            var direction = (targetPoint - fingertip).normalized;
            // The wrist sits behind and slightly to the right of the fingertip.
            var up = Vector3.ProjectOnPlane(camera.up, direction).normalized;
            var lateral = Vector3.Cross(up, direction).normalized;
            direction = (targetPoint - (fingertip + lateral * .029f - direction * .156f)).normalized;
            for (int iteration = 0; iteration < 8; iteration++)
            {
                simulatedHand.Update(fingertip, direction, held);
                if (!simulatedHand.Hand.GetJoint(UnityEngine.XR.Hands.XRHandJointID.Wrist).TryGetPose(out var wrist))
                    throw new InvalidOperationException("Simulated wrist pose is unavailable.");
                var wristWorld = camera.parent != null ? camera.parent.TransformPoint(wrist.position) : wrist.position;
                var handRight = wrist.rotation * Vector3.right;
                if(camera.parent!=null)handRight=camera.parent.TransformDirection(handRight);
                // The joint provider consumes raw hand aim. Solve the inverse
                // of the production pitch so its resulting laser hits the UI.
                var desired = new Ray(wristWorld,(targetPoint-wristWorld).normalized);
                direction = TimelinePointerInput.PitchHandRay(desired,-handRight).direction;
            }
            simulatedHand.Update(fingertip, direction, held);
            simulatedFingertip = fingertip;
            simulatedDirection = direction;
            simulatedHeld = held;
            haveSimulatedRay = true;
            p.GetComponent<TimelinePointerInput>().SendMessage("Update");
            p.GetComponent<TimelinePointerInput>().SendMessage("UpdateHoverPointers", SendMessageOptions.DontRequireReceiver);
        }

        static void DrawSimulatedHand(WorkspacePresenter p)
        {
            if (simulatedHand == null) return;
            if (!haveSimulatedRay && !scaling)
            {
                simulatedFingertip=p.view.transform.TransformPoint(.12f,-.14f,.56f);
                simulatedDirection=p.view.transform.forward;
                simulatedHeld=false;
            }
            if (!scaling)
                simulatedHand.Update(simulatedFingertip, simulatedDirection, simulatedHeld);
            simulatedHand.Draw();
        }

        static bool HandLaserVisible(WorkspacePresenter p)
        {
            var input=p.GetComponent<TimelinePointerInput>();
            return input.GetComponentsInChildren<LineRenderer>(true).Any(line =>
                line.name=="Right interaction laser" && line.enabled && line.gameObject.activeInHierarchy);
        }

        static bool Click(WorkspacePresenter p,Transform frame,Rect bounds,string key)
        {
            if(completedClick==key){completedClick=null;return true;}
            if(handClick!=null)return false;
            completedClick=null;
            handClick=new HandClick{Key=key,Frame=frame,Bounds=bounds,
                LastPoint=frame.TransformPoint(bounds.center),
                Wrist=p.Onboarding.Step==TutorialStep.Wrist||key=="tutorial:open-main-menu"||key.StartsWith("open-library-menu:")};
            return false;
        }

        static void AdvanceClick(WorkspacePresenter p)
        {
            interactionPhase=null;interactionTarget=null;
            if(handClick==null)
            {
                if(moveHoverFrames>0&&!dragReleased)
                {
                    interactionTarget="tutorial:Move";
                    interactionPhase=dragging?"press":"hover";
                }
                return;
            }
            var click=handClick;
            if(click.Frame!=null&&click.Frame.gameObject.activeInHierarchy)
                click.LastPoint=click.Frame.TransformPoint(click.Bounds.center);
            var normal=click.Frame!=null?click.Frame.forward:p.view.transform.forward;
            var ray=new Ray(click.LastPoint-normal*.2f,normal);
            bool held=click.AdmittedFrames>=18&&click.AdmittedFrames<24;
            HandSample(p,ray,held,click.LastPoint);
            var input=p.GetComponent<TimelinePointerInput>();
            interactionTarget=click.Key;
            interactionPhase=click.AdmittedFrames<18?"hover":held?"press":"release";
            if(click.AdmittedFrames<18)
            {
                var actual=input.LastRay;
                var nearest=input.NearestUiDistance(actual);
                if(p.Manipulator!=null&&p.Manipulator.WorkspaceRaycast(actual,out var workspaceDistance))
                    nearest=Mathf.Min(nearest,workspaceDistance);
                float allowance=click.Key=="tutorial:Assistant" ? .10f : .005f;
                float targetDistance=0;
                bool intersects=click.Frame!=null&&
                    new Plane(click.Frame.forward,click.Frame.position).Raycast(actual,out targetDistance)&&
                    targetDistance>=0&&
                    click.Bounds.Contains((Vector2)click.Frame.InverseTransformPoint(actual.GetPoint(targetDistance)));
                bool visible=HandLaserVisible(p);
                bool blocked=ButtonActivationGuard.Blocks(actual,nearest);
                if(!intersects||targetDistance>nearest+allowance||!visible||blocked)
                {
                    click.AdmittedFrames=0;
                    click.WaitFrames++;
                    if(click.WaitFrames%150==0)
                        Debug.Log("RERUN_XR_REVIEW_TARGET_WAIT target="+click.Key+
                            ", intersects="+intersects+", target distance="+targetDistance+
                            ", nearest="+nearest+", laser="+visible+", blocked="+blocked+
                            ", ray="+actual+", target point="+click.LastPoint+
                            ", last target kind="+input.LastTargetKind+", left palm="+p.NavigationMenu.LeftPalmVisible);
                    return;
                }
            }
            click.AdmittedFrames++;
            if(click.AdmittedFrames<27)return;
            if(click.Key=="tutorial:Play"){
                if(!p.TimelinePlayingIntent)playPauseDemonstrated=true;
                else if(playPauseDemonstrated)playResumeDemonstrated=true;
            }
            completedClick=click.Key;
            handClick=null;
        }

        static bool Target(WorkspacePresenter p)
        {
            var tour=p.Onboarding;
            if(narration?.NarrationComplete()!=true||!tour.SampleIntroductionOnly&&tour.HighlightSeconds<.25f)return false;
            var key="tutorial:"+tour.Step;
            if(completedClick==key){completedClick=null;clickedTarget=menuStage+":"+tour.Step;clickedAt=PresentationTime.CaptureSeconds;return true;}
            var stepKey=menuStage+":"+tour.Step;
            if(clickedTarget!=stepKey){clickedTarget=null;targetAttempts=0;}
            if(clickedTarget==stepKey)
            {
                bool playWaiting=tour.Step==TutorialStep.Play&&(!p.TimelinePlayingIntent||!playPauseDemonstrated||!playResumeDemonstrated);
                bool wristWaiting=tour.Step==TutorialStep.Wrist&&!p.ConnectionWizard.PresentationOpen;
                var fields=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
                bool transitioning=(bool)typeof(OnboardingController).GetField("LeavingHighlight",fields).GetValue(tour)||
                    typeof(OnboardingController).GetField("afterHighlight",fields).GetValue(tour)!=null||
                    typeof(OnboardingController).GetField("pendingStep",fields).GetValue(tour)!=null;
                if((!playWaiting&&!wristWaiting)||transitioning||PresentationTime.CaptureSeconds-clickedAt<2)return false;
                if(targetAttempts>=3)
                    throw new InvalidOperationException("Simulated hand could not activate tutorial "+tour.Step+" after three attempts.");
            }
            if(!tour.TryCurrentTarget(out var frame,out var bounds))return false;
            if(tour.Step==TutorialStep.Wrist&&!p.NavigationMenu.LeftPalmVisible)return false;
            if(handClick==null)targetAttempts++;
            return Click(p,frame,bounds,key);
        }

        static bool AssistantTarget(WorkspacePresenter p)
        {
            if(!p.Onboarding.AssistantIntroductionComplete||narration?.NarrationComplete()!=true)return false;
            if(!p.Onboarding.TryCurrentTarget(out var frame,out var bounds))return false;
            return Click(p,frame,bounds,"tutorial:Assistant");
        }

        static bool Control(WorkspacePresenter p,string name,bool press=true)
        {
            var key="menu:"+menuStage+":"+name;
            if(completedClick==key){completedClick=null;return true;}
            if(!p.ConnectionWizard.Interactive||!p.ConnectionWizard.TryControlRect(name,out var bounds))return false;
            if(press)return Click(p,p.ConnectionWizard.transform,bounds,key);
            var point=p.ConnectionWizard.transform.TransformPoint(bounds.center);
            HandSample(p,new Ray(point-p.ConnectionWizard.transform.forward*.2f,p.ConnectionWizard.transform.forward),false,point);
            return true;
        }
        static bool OpenExampleThroughMenu(WorkspacePresenter p,string identity)
        {
            var openKey="menu:"+menuStage+":example-open-"+identity;
            if(completedClick==openKey){completedClick=null;return true;}
            if(sourceNavigationStage!=menuStage){sourceNavigationStage=menuStage;sourceLibraryPages=0;}
            if(!p.ConnectionWizard.PresentationOpen){
                if(!p.NavigationMenu.LeftPalmVisible)return false;
                var frame=p.NavigationMenu.TutorialSurface;if(frame==null)return false;
                var bounds=new Rect(-45,-45,90,90);var point=frame.TransformPoint(bounds.center);var ray=new Ray(point-frame.forward*.2f,frame.forward);
                if(!p.NavigationMenu.RaycastDistance(ray,out _)||ButtonActivationGuard.Blocks(ray,p.GetComponent<TimelinePointerInput>().NearestUiDistance(ray)))return false;
                Click(p,frame,bounds,"open-library-menu:"+menuStage);return false;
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
            var key="menu:"+menuStage+":back";
            if(completedClick==key){completedClick=null;return p.ConnectionWizard.Page=="home";}
            if(!p.ConnectionWizard.Interactive)return false;
            var window=PanelWindowController.Windows.First(w=>w.Standalone&&w.Target==p.ConnectionWizard.transform);
            return Click(p,window.ControlFrame,window.BackRect,key);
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
            try{DrawSimulatedHand(p);if(navigation!=null)navigation.enabled=false;if(wristOutline!=null)wristOutline.gameObject.SetActive(false);if(wristLeader!=null)wristLeader.enabled=false;Canvas.ForceUpdateCanvases();camera.targetTexture=target;p.RenderForReview();camera.Render();RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,Width,Height),0,0);pixels.Apply();
                var bytes=pixels.GetRawTextureData<byte>().ToArray();if(!encoderFrames.TryEnqueue(index,bytes))throw new InvalidOperationException("A pre-admitted capture lost its encoder slot");
                var name=index.ToString("D6")+".jpg";
                if(index%15==0)File.WriteAllBytes(Path.Combine(Folder,"frames",name),pixels.EncodeToJPG(94));
                var clip=p.SpatialPresentation?.Initialized==true?(float[])new[]{p.SpatialPresentation.PresentedClip.Normal.x,p.SpatialPresentation.PresentedClip.Normal.y,p.SpatialPresentation.PresentedClip.Normal.z}:null;
                var input=p.GetComponent<TimelinePointerInput>();
                frames.Add(new{timeline_mode=p.Session?.Timeline.Current.mode,timeline_cursor=p.Session?.Timeline.Current.t.ToString(),playing_intent=p.TimelinePlayingIntent,interaction_phase=interactionPhase,interaction_target=interactionTarget,
                    hand_laser_visible=HandLaserVisible(p),router_source=input.LastSource,router_held=input.LastHeld,
                    simulated_hand_tracked=simulatedHand?.Hand.isTracked==true,simulated_hand_visible=simulatedHand?.Visible==true,prior_map_visible=PriorMapVisible(p),circle_clip_normal=clip,nontext_swoosh_count=p.GetComponentsInChildren<NarrativeBrushVolume>().Count(brush=>brush.GetComponentInParent<NarrativeScreen>()==null),file=name,seconds=index/30.0,chapter=menuStage>=0?"Main menu":observed==TutorialStep.Boot?"Startup":"Tutorial",step=observed.ToString(),example=p.ActiveExampleTitle,example_id=p.ActiveExampleId,manifest_sha256=p.LocalPackageIdentity,menu_page=p.ConnectionWizard.Page,menu_stage=menuStage,external_menu_visible=p.NavigationMenu.transform.Find("Screen menu")?.GetComponent<Canvas>()?.enabled==true,point_draws=p.points.LastDrawPairs,persistent_labels=p.GetComponentsInChildren<RecordedSubjectAnnotation>(true).Count(annotation=>annotation.IsFor(p)&&annotation.Visible),loading=p.Loading,opening_recording=p.ConnectionWizard.OpeningRecording,content_ready=p.motion.ContentReady,opening_held=p.motion.OpeningHeld,menu_suspended=p.motion.MenuSuspended,menu_visibility=p.motion.MenuVisibility,workspace_requested=p.motion.requested,workspace_scale=p.motion.targetScale,rendered_scale=p.motion.transform.localScale.x,workspace_position=p.motion.transform.position.ToString(),map_center=p.MapBase.Center.ToString(),narrator=narration.ObserveFrame()});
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
                    p.GetComponent<TimelinePointerInput>().enabled=false;
                    hadInteractionPreference=PlayerPrefs.HasKey("rerunxr.interactionMode");
                    savedInteractionPreference=PlayerPrefs.GetInt("rerunxr.interactionMode", 0);
                    preferenceOverrideActive=true;
                    InteractionModeSettings.Mode=RerunXR.Presentation.InteractionMode.HandControllerOnly;
                    simulatedHand=new ReviewTrackedHandPose(p);
                    foreach(var b in p.view.GetComponents<Behaviour>())if(b.GetType().Name.Contains("TrackedPoseDriver"))b.enabled=false;
                    p.view.transform.SetPositionAndRotation(new Vector3(0,1.3f,-2),Quaternion.identity);p.view.fieldOfView=64;p.view.aspect=Width/(float)Height;p.view.stereoTargetEye=StereoTargetEyeMask.None;WorkspacePassthrough.CaptureGradient=true;narration=new ReviewNarrationAudit(p,Folder);p.Onboarding.SendMessage("PlaceAnchor");p.Onboarding.RestartForLaunch();p.GetComponentInChildren<StartupArtwork>(true)?.Boot(0);
                    if(Environment.GetEnvironmentVariable("RERUN_XR_REVIEW_HAND_PREFLIGHT")=="1"){CheckHandPosePreflight(p);simulatedHand.Dispose();preferences.Dispose();SessionState.SetBool(Key,false);EditorApplication.Exit(0);return;}
                    target=new RenderTexture(Width,Height,24);target.Create();pixels=new Texture2D(Width,Height,TextureFormat.RGB24,false);start=0;PresentationTime.Capturing=true;PresentationTime.CaptureSeconds=0;Time.captureDeltaTime=1f/30;
                    encoder=new Process{StartInfo=new ProcessStartInfo("/opt/homebrew/bin/ffmpeg","-hide_banner -loglevel error -y -f rawvideo -pixel_format rgb24 -video_size 1080x810 -framerate 30 -i pipe:0 -vf vflip -c:v h264_videotoolbox -b:v 8000000 -pix_fmt yuv420p \""+Path.Combine(Folder,"rendered.mp4")+"\""){UseShellExecute=false,RedirectStandardInput=true}};if(!encoder.Start())throw new InvalidOperationException("Video encoder did not start");encoderStarted=true;encoderFrames=new ReviewFrameEncoder(encoder.StandardInput.BaseStream,Width*Height*3,closeInput:encoder.StandardInput.Close);audio=new BinaryWriter(File.Create(Path.Combine(Folder,"audio.f32")));audioStarted=AudioRenderer.Start();if(!audioStarted)throw new InvalidOperationException("Real Unity offline DSP capture did not start");
                    ReviewCaptureClock.Install(AdmitCaptureFrame);p.gameObject.AddComponent<ReviewCaptureFrameDriver>().CaptureTick=Tick;initialized=true;Chapter("Startup / launch screen");return;
                }
                if(captureAdmissionError!=null)throw new IOException("Review capture admission failed",captureAdmissionError);
                encoderFrames.ThrowIfFailed();
                if(encoderFrames.Inspect().pending_without_progress_ms>EncoderStallSeconds*1000)throw new TimeoutException("Review encoder made no pipe progress for "+EncoderStallSeconds+" seconds");
                var tour=p.Onboarding;
                bool openingNextExample=!Short&&!Natural&&menuStage>=11&&(menuStage-11)%2==0&&!p.ConnectionWizard.PresentationOpen;
                bool showWrist=tour.Step==TutorialStep.Wrist||tour.Step==TutorialStep.Done&&menuStage<0||openingNextExample||handClick?.Wrist==true;
                if(showWrist&&!scaling)
                {
                    var head=p.view.transform;
                    simulatedHand.UpdateLeft(head.TransformPoint(-.22f,.12f,.65f),head.up,0f);
                    wristPresented=true;
                    p.NavigationMenu.SendMessage("Update");
                    p.NavigationMenu.SendMessage("LateUpdate");
                }
                else if(wristPresented&&!scaling)
                {
                    simulatedHand.HideLeft();wristPresented=false;
                }
                narration.BeginFrame(index);
                if(tour.Step!=observed){observed=tour.Step;if(observed==TutorialStep.Scale&&dragging){dragging=false;dragReleased=true;scaleRay=dragRay;}stepFacing=p.view.transform.rotation;entered=now;previewStarted=previewFinished=false;if(observed==TutorialStep.Welcome)Chapter(Short?"Complete tutorial":"Tutorial flow");}
                if(menuStage<0)tutorialSteps.Add(observed);
                float age=(float)(now-entered);
                if (index % 300 == 0 && lastLoggedFrame != index)
                {
                    lastLoggedFrame = index;
                    Debug.Log("RERUN_XR_REVIEW_PROGRESS frame="+index+", step="+observed+
                        ", step age="+age+", menu stage="+menuStage+
                        ", timeline="+p.Session?.Timeline.Current.mode+
                        ", playing intent="+p.TimelinePlayingIntent+
                        ", highlight seconds="+tour.HighlightSeconds+
                        ", target="+tour.TryCurrentTarget(out _,out _)+
                        ", narration complete="+narration.NarrationComplete()+
                        ", active speech="+p.AssistantNarrator?.Coordinator.State.ActiveSpeech?.Id);
                }
                float stepLimit = observed==TutorialStep.Play || observed==TutorialStep.RobotPlayback || observed==TutorialStep.Wrist ? 40 : 90;
                if (menuStage<0 && age>stepLimit)
                {
                    bool targetReady=tour.TryCurrentTarget(out _,out _);
                    var speech=p.AssistantNarrator?.Coordinator.State.ActiveSpeech?.Id;
                    var pointer=p.GetComponent<TimelinePointerInput>();
                    throw new TimeoutException("Tutorial lesson stalled. step="+observed+
                        ", timeline="+p.Session?.Timeline.Current.mode+", playing intent="+p.TimelinePlayingIntent+
                        ", target="+targetReady+", highlight seconds="+tour.HighlightSeconds+
                        ", narration complete="+narration.NarrationComplete()+", active speech="+speech+
                        ", last target kind="+pointer.LastTargetKind+", last source="+pointer.LastSource+
                        ", last ray="+pointer.LastRay+", last held="+pointer.LastHeld+
                        ", robot cue="+tour.RobotPlaybackNarrationCueId+
                        ", robot narration complete="+tour.RobotPlaybackNarrationComplete+
                        ", robot narration retired="+tour.RobotPlaybackNarrationRetired);
                }
                if(Natural)p.view.transform.position=new Vector3(.018f*Mathf.Sin((float)now*.33f),1.3f+.006f*Mathf.Sin((float)now*.41f),-2+.012f*Mathf.Sin((float)now*.27f));
                if(dragging){float gestureAge=(float)(now-dragStartedAt);var ray=dragRay;ray.origin+=Vector3.right*(.10f*Mathf.SmoothStep(0,1,gestureAge/(Natural?1.3f:.8f)));bool held=gestureAge<(Natural?1.3f:.8f);HandSample(p,ray,held);if(!held){dragging=false;dragReleased=true;}}
                if(observed==TutorialStep.Scale&&!scaling&&!scaledOnce&&p.Manipulator.PointerWorkspaceCaptured)HandSample(p,scaleRay,true);
                if(scaling)
                {
                    float gestureAge=(float)(now-scaleStartedAt);
                    float separation=.08f+.12f*Mathf.SmoothStep(0,1,Mathf.Clamp01(gestureAge/1.6f));
                    var center=p.MapBase.Center;
                    var right=Vector3.ProjectOnPlane(p.view.transform.right,Vector3.up).normalized;
                    var direction=p.view.transform.forward;
                    simulatedHand.Update(center+right*separation,direction,1f);
                    simulatedHand.UpdateLeft(center-right*separation,direction,1f);
                    p.Manipulator.SendMessage("Update");
                    if(gestureAge>=1.8f)
                    {
                        simulatedHand.Update(center+right*separation,direction,0f);
                        simulatedHand.UpdateLeft(center-right*separation,direction,0f);
                        p.Manipulator.SendMessage("Update");
                        simulatedHand.HideLeft();
                        scaling=false;scaledOnce=true;haveSimulatedRay=false;
                    }
                }

                if(observed==TutorialStep.Robot&&!previewFinished&&age>2.8f&&narration.NarrationComplete()){
                    var model=p.GetComponentInChildren<ExampleHero>()?.GetComponentsInChildren<MeshRenderer>().FirstOrDefault();
                    if(model!=null){var input=p.GetComponent<TimelinePointerInput>();if(!previewStarted){previewRay=new Ray(p.view.transform.position,(model.bounds.center-p.view.transform.position).normalized);HandSample(p,previewRay,false);previewStarted=true;previewBegan=now;}
                        float previewAge=(float)(now-previewBegan);if(previewAge<.3f)HandSample(p,previewRay,false);else if(previewAge<1.1f){var moved=previewRay;moved.origin+=p.view.transform.right*((previewAge-.3f)*.12f);HandSample(p,moved,true);}else{HandSample(p,previewRay,false);previewFinished=true;}}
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
                if(captureFrameAdmitted)AdvanceClick(p);
                if(!Record(p,now))return;
                if(handClick!=null)return;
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
                        if(dragReleased)
                            throw new InvalidOperationException("Simulated hand completed the workspace drag without advancing the Move lesson.");
                        if(!dragging)
                        {
                            if(moveHoverFrames==0)
                                dragRay=new Ray(p.view.transform.position,(p.MapBase.Center-p.view.transform.position).normalized);
                            HandSample(p,dragRay,false);
                            if(!HandLaserVisible(p))break;
                            moveHoverFrames++;
                            if(moveHoverFrames<18)break;
                            HandSample(p,dragRay,true);
                            if(!p.Manipulator.PointerWorkspaceCaptured)
                                throw new InvalidOperationException("Simulated hand pinch did not capture the workspace in the Move lesson. Last target kind: "+input.LastTargetKind+", source: "+input.LastSource);
                            dragging=true;dragStartedAt=now;
                        }
                        break;
                    case TutorialStep.Scale:
                        if(scaleStartedAt>0&&now-scaleStartedAt>8)throw new InvalidOperationException("Scale gesture did not advance the tutorial");
                        if(age>(Natural?2.5f:1.5f)&&!scaledOnce&&!scaling&&!dragging)
                        {
                            if(!p.Manipulator.PointerWorkspaceCaptured)
                                throw new InvalidOperationException("Accepted workspace grab was lost before the two-hand scale lesson.");
                            // Release the distant ray grab, then present two real tracked pinches on the workspace.
                            HandSample(p,scaleRay,false);
                            var center=p.MapBase.Center;
                            var right=Vector3.ProjectOnPlane(p.view.transform.right,Vector3.up).normalized;
                            var direction=p.view.transform.forward;
                            simulatedHand.Update(center+right*.08f,direction,0f);
                            simulatedHand.UpdateLeft(center-right*.08f,direction,0f);
                            p.Manipulator.SendMessage("Update");
                            simulatedHand.Update(center+right*.08f,direction,1f);
                            simulatedHand.UpdateLeft(center-right*.08f,direction,1f);
                            p.Manipulator.SendMessage("Update");
                            if(!p.Manipulator.HandCaptured(true)||!p.Manipulator.HandCaptured(false))
                                throw new InvalidOperationException("Both simulated pinches must capture the workspace for scaling.");
                            scaling=true;scaleStartedAt=now;
                        }
                        break;
                    case TutorialStep.Play:if(age>(Natural?3:1.5f)&&tour.HighlightSeconds>.75f&&p.Timeline.Interactive)Target(p);break;
                    case TutorialStep.AccumulatedMap:if(age>(Natural?3:2))Target(p);break;
                    case TutorialStep.Wrist:if(age>(Natural?3:1.8f))Target(p);break;
                    case TutorialStep.Finish:if(age>(Natural?3:1.8f)&&p.ConnectionWizard.Interactive)Target(p);break;
                    case TutorialStep.Assistant:if(age>(Natural?3:2)&&tour.HighlightSeconds>.75f)AssistantTarget(p);break;
                    case TutorialStep.Done:
                        if(tour.Closing||tour.Narration.Visible)break;
                        if(!p.Ready)throw new InvalidOperationException("Tutorial ended before the replay was ready: "+p.ConnectionWizard.Message);
                        if(!requiredTutorialSteps.All(tutorialSteps.Contains))throw new InvalidOperationException("Walkthrough skipped tutorial steps: "+string.Join(", ",requiredTutorialSteps.Where(step=>!tutorialSteps.Contains(step))));
                        if(!p.NavigationMenu.LeftPalmVisible||p.NavigationMenu.TutorialSurface==null)break;
                        if(!Click(p,p.NavigationMenu.TutorialSurface,new Rect(-45,-45,90,90),"tutorial:open-main-menu"))break;
                        if(!p.ConnectionWizard.PresentationOpen)throw new InvalidOperationException("Simulated wrist menu interaction did not open the main menu.");
                        tutorialCompleted=true;
                        Chapter("Main menu outside tutorial");menuStage=0;entered=now;break;
                }
            }catch(Exception error){Finish(error);}
        }
        static bool EnsurePlayback(WorkspacePresenter p)
        {
            var key="example:play:"+menuStage;
            if(p.TimelinePlayingIntent)
            {
                if(completedClick==key)completedClick=null;
                return true;
            }
            if(completedClick==key)
            {
                completedClick=null;
                return false;
            }
            if(p.Timeline==null||!p.Timeline.Interactive)return false;
            return Click(p,p.Timeline.transform,TimelinePanel.PlayRect,key)&&p.TimelinePlayingIntent;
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
                case 9:
                    if(completedClick=="tutorial:Robot"){completedClick=null;advance=true;}
                    else if(p.Onboarding.SampleIntroductionOnly&&p.Onboarding.Step==TutorialStep.Robot&&p.Onboarding.StepSeconds>8)advance=Target(p);
                    break;
                case 10:if(p.Onboarding.Step==TutorialStep.Done&&p.Ready&&p.OpeningComplete){SixRecordingProof.RequireBound(p,"go2-moving");if(dataShown<0){if(!EnsurePlayback(p))break;dataShown=now;}if(now-dataShown>5){dataShown=-1;advance=true;}}break;
                default:
                    int sample=(menuStage-11)/2;
                    if(sample>=exampleIds.Length){Finish(null);return;}
                    if((menuStage-11)%2==0){advance=OpenExampleThroughMenu(p,exampleIds[sample]);if(advance)Chapter("Example: "+exampleIds[sample]);}
                    else {
                        if(p.Onboarding.Step==TutorialStep.Robot&&p.Onboarding.StepSeconds>8){Target(p);return;}
                        if(p.Onboarding.Step!=TutorialStep.Done||!p.OpeningComplete)return;
                        SixRecordingProof.RequireBound(p,exampleIds[sample]);
                        bool mri=exampleIds[sample]=="openneuro-mri";
                        if(dataShown<0){if(!mri&&!EnsurePlayback(p))break;dataShown=now;mriSlicePhase=0;}
                        if(mri&&p.TensorPanels.FirstOrDefault() is TensorPanelRenderer layer&&layer.Interactive)
                        {
                            if(mriSlicePhase==0&&now-dataShown>2&&Click(p,layer.transform,
                                new Rect(TensorPanelRenderer.SliceRect.x+TensorPanelRenderer.SliceRect.width*.95f-1,
                                    TensorPanelRenderer.SliceRect.center.y-1,2,2),"example:mri-slice:high"))mriSlicePhase=1;
                            if(mriSlicePhase==1&&now-dataShown>4&&Click(p,layer.transform,
                                new Rect(TensorPanelRenderer.SliceRect.x+TensorPanelRenderer.SliceRect.width*.33f-1,
                                    TensorPanelRenderer.SliceRect.center.y-1,2,2),"example:mri-slice:low"))mriSlicePhase=2;
                        }
                        if(now-dataShown>8&&(!mri||mriSlicePhase==2)){dataShown=-1;advance=true;}
                    }
                    break;
            }
            if(advance){menuStage++;entered=now;}
        }
        static void NaturalMenu(WorkspacePresenter p,double now)
        {
            if(now-entered<2)return;
            if(menuStage==0){if(Control(p,"example-open-ur5-hanoi")){Chapter("UR5e RGB-D manipulation");menuStage=1;entered=now;}return;}
            if(menuStage==1)
            {
                if(completedClick=="tutorial:Robot"){completedClick=null;menuStage=2;entered=now;}
                else if(p.Onboarding.Step==TutorialStep.Robot&&p.Onboarding.StepSeconds>5.5&&Target(p)){menuStage=2;entered=now;}
                return;
            }
            if(p.Onboarding.Step!=TutorialStep.Done||!p.Ready||!p.OpeningComplete)return;
            if(dataShown<0){if(!EnsurePlayback(p))return;dataShown=now;}
            // Real uninterrupted rendering, with time to read each step and explore the UR5e recording.
            if(now-dataShown>=8&&now>=90)Finish(null);
        }
        static void Finish(Exception error)
        {
            if(finishing){RememberFinishError(error);return;}
            simulatedHand?.Dispose();simulatedHand=null;
            if(preferenceOverrideActive)
            {
                if(hadInteractionPreference) PlayerPrefs.SetInt("rerunxr.interactionMode",savedInteractionPreference);
                else PlayerPrefs.DeleteKey("rerunxr.interactionMode");
                PlayerPrefs.Save();preferenceOverrideActive=false;
            }
            finishing=true;finishError=error;drainDeadline=RealSeconds+EncoderDrainSeconds;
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
            if(finishError==null&&tutorialCompleted&&(!playPauseDemonstrated||!playResumeDemonstrated))
                RememberFinishError(new InvalidOperationException("Walkthrough did not demonstrate accepted pause and resume controls."));
            // A passed receipt is published only after all admitted frames reached ffmpeg,
            // its input was closed by the worker, and the encoder exited successfully.
            try{File.WriteAllText(Path.Combine(Folder,"capture.json"),JsonConvert.SerializeObject(new{presentation_contract=2,result=finishError==null?"passed":"failed",width=Width,height=Height,audio_sample_rate=AudioSettings.outputSampleRate,capture_timing=new{skipped_capture_updates=skippedCaptureFrames,encoder_pipeline=encoderFrames?.Inspect()},frames,chapters,tutorial_completed=tutorialCompleted,play_pause_demonstrated=playPauseDemonstrated,play_resume_demonstrated=playResumeDemonstrated,tutorial_steps=tutorialSteps.Select(step=>step.ToString()).ToArray(),tutorial_shown=tutorialSteps.Contains(TutorialStep.Welcome),short_preview=Short,natural_motion=Natural,external_menu_hidden_for_capture=Short,simulated_hand_tracking=true,normal_menu_completed=Short?shortHomeCompleted:Natural?menuStage>=2:menuStage>=11+exampleIds.Length*2,assistant_activation="Actual sphere ray click after authored PCM completion; microphone startup omitted by the Editor capture fixture",error=finishError?.ToString(),capture="Unity production rendering with simulated XR hand tracking; not headset footage"},Formatting.Indented));}catch(Exception error){RememberFinishError(error);}
            if(finishError!=null)Debug.LogException(finishError);EditorApplication.Exit(finishError==null?0:1);
        }
    }
}
#endif
