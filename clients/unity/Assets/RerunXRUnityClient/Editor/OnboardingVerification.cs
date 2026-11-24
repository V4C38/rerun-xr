#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;
using InteractionMode = RerunXR.Presentation.InteractionMode;
namespace RerunXR.Spikes.Editor
{
    [InitializeOnLoad]
    public static class OnboardingVerification
    {
        const string Key="rerunxr.onboarding.verify";static int stage;static double entered;static float hoverSimulation;static int hoverFrame;static Ray hoverRay;static Material hoverMaterial;static TutorialStep observed=(TutorialStep)(-1);static int deferred;static bool advanced,pauseTested,introAdvanced,bootMenuTested,bootMenuOpened,assistantClicked;
        static object Inspect(OnboardingController tour,string name)=>InspectObject(tour,name);
        static object InspectObject(object target,string name)=>target?.GetType().GetField(name,System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)?.GetValue(target);
        static string TaskState(object target,string name)=>(InspectObject(target,name) as Task)?.Status.ToString();
        static bool loadedMenuOpened,loadedMenuClosed,loadedMenuResumed;static double loadedMenuInteractiveAt=-1;
        static bool concurrentTextAndSpatial,acceptedGrabPreserved,reopenedTitleInterrupted,earlyBootSkipVerified,skipInterruptVerified;
        static string skippedCue,interruptedMapCue;
        static bool offlineAudio;
        static Task reopenTask,focusedPlaybackTask;static long reopenDeadline,focusedDeadline,focusedPlaybackCursor,focusedRenderStart;static bool focusedSetupFinished;static double focusedPlaybackStarted;static readonly JArray focusedMotionReceipts=new JArray();static double reopenStarted;static int reopenIndex;static long titleRevision,transitionRevision,completionBefore;
        static readonly string[] reopenSources={"go2-moving","go2-moving","ur5-hanoi","nuscenes","hocap","openneuro-mri","mast3r-slam","go2-moving"};static readonly JArray reopenReceipts=new JArray();
        static string ScreenCue(NarrativeScreen screen,long revision)=>"screen:"+screen.GetInstanceID()+":"+revision;
        static bool StaticFocusedSource(WorkspacePresenter presenter){var timeline=presenter.Session.ActiveTimeline;return timeline.IsNavigation||timeline.Bounds.Start==timeline.Bounds.End;}
        static async Task PrepareFocusedPlayback(WorkspacePresenter presenter){await presenter.Session.SetPlayingAsync(false,CancellationToken.None);if(StaticFocusedSource(presenter))return;await presenter.Session.SeekAsync(presenter.Session.ActiveTimeline.name,presenter.Session.ActiveTimeline.Bounds.AtFraction(.25),CancellationToken.None,false);await presenter.Session.SetPlayingAsync(true,CancellationToken.None);}
        static void StopAudio(){if(offlineAudio){UnityEngine.AudioRenderer.Stop();offlineAudio=false;}Time.captureDeltaTime=0;}
        static JObject initialGo2Presentation;static int go2ParityOpenings;
        static float scaleStepReference;static bool skipPlaybackRearmed;static double skipInterruptDeadline;static long skipPlaybackRevision;
        static bool simulatedHandGrab, savedInteractionModePresent;
        static int savedInteractionMode;
        static TimelinePointerInput.SimulatedPointer grabHand;
        static void BeginHandLaserGrab(WorkspacePresenter owner, Ray ray)
        {
            savedInteractionModePresent=PlayerPrefs.HasKey("rerunxr.interactionMode");
            savedInteractionMode=PlayerPrefs.GetInt("rerunxr.interactionMode",0);
            InteractionModeSettings.Mode=InteractionMode.Both;
            var input=owner.GetComponent<TimelinePointerInput>();
            grabHand=new TimelinePointerInput.SimulatedPointer {
                Tracked=true, HasTip=true, Ray=ray, Position=ray.origin, Tip=ray.origin
            };
            simulatedHandGrab=true;
            input.SimulatePointerFrame(grabHand,default,true,ray);
            grabHand.Held=true;
            input.SimulatePointerFrame(grabHand,default,true,ray);
        }
        static void EndHandLaserGrab(WorkspacePresenter owner, Ray eye)
        {
            if(!simulatedHandGrab)return;
            var input=owner.GetComponent<TimelinePointerInput>();
            grabHand.Held=false;
            input.SimulatePointerFrame(grabHand,default,true,eye);
            input.EndSimulatedPointerFrames();
            RestoreHandLaserPreference();
        }
        static void RestoreHandLaserPreference()
        {
            if(!simulatedHandGrab)return;
            simulatedHandGrab=false;
            if(savedInteractionModePresent)PlayerPrefs.SetInt("rerunxr.interactionMode",savedInteractionMode);
            else PlayerPrefs.DeleteKey("rerunxr.interactionMode");
            PlayerPrefs.Save();
        }

        static bool AllSourcesScenario=>Environment.GetEnvironmentVariable("RERUN_XR_ONBOARDING_SCENARIO")=="repeat-all";
        public static void RunAllSources(){Environment.SetEnvironmentVariable("RERUN_XR_ONBOARDING_SCENARIO","repeat-all");Run();}
        static bool MriSwitchScenario=>Environment.GetEnvironmentVariable("RERUN_XR_ONBOARDING_SCENARIO")=="repeat-mri";
        public static void RunMriSourceSwitch(){Environment.SetEnvironmentVariable("RERUN_XR_ONBOARDING_SCENARIO","repeat-mri");Run();}
        static bool FocusedScenario=>RepeatSourceScenario||AllSourcesScenario||MriSwitchScenario;
        static bool RepeatSourceScenario=>Environment.GetEnvironmentVariable("RERUN_XR_ONBOARDING_SCENARIO")=="repeat-source";
        public static void RunRepeatSource(){Environment.SetEnvironmentVariable("RERUN_XR_ONBOARDING_SCENARIO","repeat-source");Run();}
        static int ReopenCount=>RepeatSourceScenario||MriSwitchScenario?3:reopenSources.Length;
        static string ReopenSourceAt(int index)=>RepeatSourceScenario?"go2-moving":MriSwitchScenario?(index==1?"go2-moving":"openneuro-mri"):reopenSources[Math.Min(index,reopenSources.Length-1)];
        static bool HandJoinScenario=>Environment.GetEnvironmentVariable("RERUN_XR_ONBOARDING_SCENARIO")=="hand-join";
        public static void RunHandJoin(){Environment.SetEnvironmentVariable("RERUN_XR_ONBOARDING_SCENARIO","hand-join");Run();}
        static bool SmallScaleScenario=>Environment.GetEnvironmentVariable("RERUN_XR_ONBOARDING_SCENARIO")=="small-scale";
        public static void RunSmallScale(){Environment.SetEnvironmentVariable("RERUN_XR_ONBOARDING_SCENARIO","small-scale");Run();}
        static object retainedSession;static string retainedIdentity;static WristMenuPoseFixture wristPose;
        static bool SkipScenario=>Environment.GetEnvironmentVariable("RERUN_XR_ONBOARDING_SCENARIO")=="skip";
        public static void RunSkip(){Environment.SetEnvironmentVariable("RERUN_XR_ONBOARDING_SCENARIO","skip");Run();}static PreferenceVerificationScope preferences;
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"ui-audit",MriSwitchScenario?"onboarding-mri-switch":AllSourcesScenario?"onboarding-all-sources":RepeatSourceScenario?"onboarding-repeat-source":HandJoinScenario?"onboarding-hand-join":SmallScaleScenario?"onboarding-small-scale":SkipScenario?"onboarding-skip":"onboarding");
        static OnboardingVerification(){EditorApplication.update+=Update;EditorApplication.quitting+=StopAudio;}
        public static void Run(){RecordedLabelsVerification.Verify();Directory.CreateDirectory(Output);File.Delete(Path.Combine(Output,"verification.json"));File.Delete(Path.Combine(Output,"skip-verification.json"));Environment.SetEnvironmentVariable("RERUN_XR_VERIFY_ONBOARDING","1");Environment.SetEnvironmentVariable("RERUN_XR_TOKEN",null);Environment.SetEnvironmentVariable("RERUN_XR_CONNECT_CODE",null);preferences=new PreferenceVerificationScope();EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();p.endpoint="ws://127.0.0.1:1/ws";VerificationRenderPump.Install(p);SessionState.SetBool(Key,true);SessionState.SetString(Key+"deadline",DateTime.UtcNow.AddMinutes(12).Ticks.ToString());EditorApplication.isPlaying=true;}
        static void Need(bool condition,string reason){if(!condition)throw new InvalidOperationException("Onboarding: "+reason);}
        static Ray RayAt(Transform frame,Rect rect){var p=frame.TransformPoint(rect.center);return new Ray(p-frame.forward*.2f,frame.forward);}
        static void Click(WorkspacePresenter p,Transform frame,Rect rect){var ray=RayAt(frame,rect);var input=p.GetComponent<TimelinePointerInput>();input.SubmitRay(ray,false);input.SubmitRay(ray,true);input.SubmitRay(ray,false);}
        static void ClickTarget(WorkspacePresenter p){Need(p.Onboarding.TryCurrentTarget(out var f,out var b),"missing target at "+p.Onboarding.Step);Click(p,f,b);}
        // Focused branches deliberately omit the welcome/library explanation.
        // They still open the actual Go2 card and retain normal source admission,
        // source prior-map defaults, introduction and routed button/gesture input.
        static void StartFocusedGo2(WorkspacePresenter p){
            Need(p.Onboarding.Step==TutorialStep.Done&&!p.Onboarding.Closing,"focused setup must finish the prior lifecycle");
            deferred=0;p.Onboarding.QueueConnection(()=>deferred++);
            typeof(OnboardingController).GetMethod("EnterNow",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).Invoke(p.Onboarding,new object[]{TutorialStep.Go2});
            SessionState.SetString(Key+"deadline",DateTime.UtcNow.AddMinutes(3).Ticks.ToString());
            stage=3;observed=(TutorialStep)(-1);
        }
        static JArray Coordinates(Vector3 value)=>new JArray(value.x,value.y,value.z);
        static void CheckGo2PresentationParity(WorkspacePresenter p,string phase){
            if(p.ActiveExampleId!="go2-moving")return;
            var spatial=p.motion.SpatialPresentation;Need(spatial?.Initialized==true,"Go2 parity has no initialized spatial presentation");
            var heading=Quaternion.Euler(0,spatial.PlatformYaw,0);
            var clip=spatial.PresentedClip;
            float floorGap=p.points.SceneMatrixFor(p.points.SpatialViews?.HeroView??0).MultiplyPoint3x4(new Vector3(0,0,-.1f)).y-clip.Center.y;
            if(phase=="tutorial-before-first-grab"||phase.StartsWith("outside-shown",StringComparison.Ordinal)){
                Need(clip.Enabled&&Mathf.Abs(clip.Radius-spatial.DefaultRadius)<.00001f,"shown Go2 cylinder does not match its source-bound default");
                Need(Mathf.Abs(floorGap)<.002f,"shown Go2 authored floor does not meet the circle: "+floorGap);
            }
            var state=new JObject{["phase"]=phase,["manifest_sha256"]=p.LocalPackageIdentity,["cursor"]=p.Session.Timeline.Current.t.ToString(),
                ["content_scale"]=spatial.ContentScale,["circle_radius"]=spatial.DefaultRadius,["presented_circle_radius"]=clip.Radius,["clip_enabled"]=clip.Enabled,["authored_floor_gap"]=floorGap,["radius_multiplier"]=spatial.RadiusMultiplier,
                ["bottom_pivot"]=Coordinates(spatial.BottomPivot),["content_offset"]=Coordinates(spatial.ContentOffset),["content_yaw"]=spatial.ContentYaw,
                ["circle_from_head"]=Coordinates(Quaternion.Inverse(heading)*(spatial.PlatformCenter-p.view.transform.position)),
                ["recording_center"]=Coordinates(p.points.recordingCenter),["subject_pinned"]=spatial.SubjectPinned,
                ["prior_map_visible"]=p.Session.Scene.Representations.Where(e=>(string)e.Parameters["entity_path"]=="/world/prior_map").All(e=>p.WorkspacePanels.SourceVisible(e.entity_idx))};
            Need(!(bool)state["prior_map_visible"],"Go2 prior map must start disabled on every source load");
            if(initialGo2Presentation==null)initialGo2Presentation=(JObject)state.DeepClone();
            else {
                foreach(var field in new[]{"content_scale","circle_radius","radius_multiplier","content_yaw"})Need(Mathf.Abs((float)state[field]-(float)initialGo2Presentation[field])<.00001f,"Go2 initial tutorial/reopen presentation differs: "+field+" baseline="+initialGo2Presentation[field]+" current="+state[field]);
                foreach(var field in new[]{"bottom_pivot","content_offset","circle_from_head","recording_center"})for(int axis=0;axis<3;axis++)Need(Mathf.Abs((float)state[field][axis]-(float)initialGo2Presentation[field][axis])<.0001f,"Go2 initial tutorial/reopen presentation differs: "+field+" axis "+axis);
                Need((bool)state["subject_pinned"]==(bool)initialGo2Presentation["subject_pinned"],"Go2 default PIN differs between tutorial and reopen");
            }
            go2ParityOpenings++;
            File.WriteAllText(Path.Combine(Output,"go2-presentation-parity-"+go2ParityOpenings+".json"),new JObject{["result"]="passed",["scope"]="actual initialized source presentation before accepted data manipulation; prior visibility intentionally excluded",["baseline"]=initialGo2Presentation.DeepClone(),["current"]=state}.ToString());
        }
        static void Capture(WorkspacePresenter p,string name){
            Canvas.ForceUpdateCanvases();
            var tour=p.Onboarding;var overlay=(Transform)Inspect(tour,"overlay");
            if(overlay.gameObject.activeInHierarchy&&tour.Narration.TryContentBounds(out var screen,out var composition)){
                tour.SendMessage("UpdateOverlay");
                var skipFrame=(RectTransform)Inspect(tour,"skipFrame");var corners=new Vector3[4];skipFrame.GetWorldCorners(corners);
                float bottom=corners.Min(point=>screen.InverseTransformPoint(point).y);
                Need(bottom>=composition.yMax+32,"Skip overlaps reserved narration composition in "+name);
                var protectedUi=new System.Collections.Generic.List<RectTransform>();tour.Narration.CollectNarrationProtectedUi(protectedUi);
                foreach(var item in protectedUi){item.GetWorldCorners(corners);Need(bottom>corners.Max(point=>screen.InverseTransformPoint(point).y),"Skip overlaps actual narration glyph/control in "+name);}
            }
            Go2ReplayVerification.Capture(p,Path.Combine(Output,name+".png"));
        }
        static void Update(){if(!SessionState.GetBool(Key,false)||!EditorApplication.isPlaying)return;
            try{
                if(!offlineAudio){Time.captureDeltaTime=1f/60;offlineAudio=UnityEngine.AudioRenderer.Start();Need(offlineAudio,"offline Unity DSP did not start");}
                using(var samples=new Unity.Collections.NativeArray<float>(UnityEngine.AudioRenderer.GetSampleCountForCaptureFrame()*2,Unity.Collections.Allocator.Temp))Need(UnityEngine.AudioRenderer.Render(samples),"offline Unity DSP did not render");
                Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Key+"deadline","0")),"deadline, stage "+stage);
                Need(stage!=17||DateTime.UtcNow.Ticks<reopenDeadline,"reopened source did not reach its hero within90wallseconds; see runtime-state.json");
                Need(stage<41||stage>43||DateTime.UtcNow.Ticks<focusedDeadline,"focused moving-frame setup timed out; see runtime-state.json");
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p?.Onboarding==null)return;var tour=p.Onboarding;Need(p.GetComponentsInChildren<NarrativeBrushVolume>(true).All(brush=>brush.GetComponentInParent<NarrativeScreen>()!=null),"decorative swoosh exists outside floating narrative text (startup, Skip or general UI)");Need(tour.Narration.GetComponentsInChildren<NarrativeBrushVolume>(true).Length==1,"tutorial must retain only its floating-text swoosh");if(tour.Step!=TutorialStep.Wrist&&wristPose!=null){wristPose.Dispose();wristPose=null;}File.WriteAllText(Path.Combine(Output,"runtime-state.json"),new JObject{["step"]=tour.Step.ToString(),["controller_step"]=Convert.ToString(Inspect(tour,"tutorialStep")),["silhouette_entity"]=p.GetComponent<TutorialSilhouette>()?.SourceEntity,["silhouette_clip_enabled"]=p.motion.SpatialPresentation?.PresentedClip.Enabled,["camera_panels"]=new JArray(PanelWindowController.Windows.Where(w=>!w.Standalone&&w.Target!=null&&ReferenceEquals(InspectObject(w.Target.GetComponent<PanelGrabAnchor>(),"workspace"),p.motion)).Take(64).Select(w=>new JObject{["target"]=w.Target.name,["seat"]=w.Target.GetComponent<PanelGrabAnchor>().Seat.ToString(),["role"]=Convert.ToString(InspectObject(w.Target.GetComponent<PanelGrabAnchor>(),"ContentRole")),["interactive"]=w.ContentInteractive,["source_visible"]=w.SourceContentVisible,["canvas_enabled"]=w.Target.GetComponent<Canvas>()?.enabled,["motion"]=w.Target.GetComponent<MotionSystem>()?.Visibility.ToString()})),["paused"]=tour.Paused,["highlight"]=tour.HighlightSeconds,["seconds"]=tour.StepSeconds,["narration_visible"]=tour.Narration.Visible,["narration_interactive"]=tour.Narration.Interactive,["text"]=tour.Narration.Text,["target"]=tour.TryCurrentTarget(out var debugTarget,out _)?debugTarget.name:"none",["guidance_cue"]=(string)Inspect(tour,"guidanceCue"),["guidance_attempted"]=(bool)Inspect(tour,"guidanceAttempted"),["pending_step"]=Inspect(tour,"pendingStep")?.ToString(),["active_cue"]=p.AssistantNarrator.Coordinator.State.ActiveSpeech?.Id,["spoken_cues"]=new JArray(p.AssistantNarrator.Coordinator.State.SpokenCueIds),["voice_frames"]=p.AssistantNarrator.VoicePlaybackFrames,["voice_total"]=p.AssistantNarrator.VoicePlaybackFramesTotal,["voice_phase"]=p.AssistantNarrator.Coordinator.Phase.ToString(),["voice_status"]=p.AssistantNarrator.SpeechStatus,["ready"]=p.Ready,["loading"]=p.Loading,["content_ready"]=p.motion.ContentReady,["status"]=p.Status,["opening_complete"]=p.OpeningComplete,["opening_progress"]=p.ConnectionWizard.OpeningFraction,["source_request"]=Convert.ToString(InspectObject(p,"sourcePresentationRequest")),["source_generation"]=p.Session?.SourceGeneration,["session_local"]=p.Session?.IsLocal,["session_suspended"]=p.Session?.LocalSuspended,["reopen_index"]=reopenIndex,["reopen_wall_seconds"]=reopenDeadline>0?Math.Max(0,90-(reopenDeadline-DateTime.UtcNow.Ticks)/(double)TimeSpan.TicksPerSecond):0,["reopen_source"]=ReopenSourceAt(reopenIndex),["reopen_task"]=reopenTask?.Status.ToString(),["local_preparation_task"]=TaskState(p,"localPreparationTask"),["graceful_stop_task"]=TaskState(p,"gracefulStopTask"),["recovery_task"]=TaskState(p,"recoveryTask"),["preparing_owner_current"]=ReferenceEquals(p.Session,InspectObject(Inspect(tour,"exampleIntroduction"),"preparingOwner")),["preparing_generation"]=Convert.ToString(InspectObject(Inspect(tour,"exampleIntroduction"),"preparingGeneration")),["intro_phase"]=Convert.ToString(InspectObject(Inspect(tour,"exampleIntroduction"),"phase")),["intro_request"]=Convert.ToString(InspectObject(Inspect(tour,"exampleIntroduction"),"request")),["rendered_frames"]=p.GetComponent<VerificationRenderPump>()?.RenderedFrames,["focused_setup_task"]=focusedPlaybackTask?.Status.ToString(),["focused_setup_finished"]=focusedSetupFinished,["focused_static_source"]=p.Session?.ActiveTimeline==null?(bool?)null:StaticFocusedSource(p),["pending_local_frame"]=p.Session?.PendingLocalFrame!=null,["stopping_recovery"]=(bool?)InspectObject(p,"stoppingRecovery"),["local_presentation_failed"]=(bool?)InspectObject(p,"localPresentationFailed"),["local_scene_apply"]=InspectObject(p,"localSceneApply")!=null,["scene_apply_has_prepared"]=InspectObject(InspectObject(p,"localSceneApply"),"prepared")!=null,["scene_apply_prepared_ready"]=(bool?)InspectObject(InspectObject(p,"localSceneApply"),"preparedReady"),["stage_calls"]=Convert.ToString(InspectObject(p,"localSceneApply")?.GetType().GetProperty("StageCallCount")?.GetValue(InspectObject(p,"localSceneApply"))),["stage_blockers"]=Convert.ToString(InspectObject(p,"localSceneApply")?.GetType().GetProperty("LastBlockers")?.GetValue(InspectObject(p,"localSceneApply"))),["local_replay"]=p.Session?.IsLocal==true?p.Session.LocalReplayDiagnostics:null,["recorded_subject"]=p.RecordedSubjectDiagnostics,["source_scene_reps"]=p.Session?.Scene.Representations.Count(),["scene_revision"]=p.Session?.SceneRevision,["presented_revision"]=p.Session?.PresentedRevision,["package_identity"]=p.LocalPackageIdentity,["menu_visible"]=p.ConnectionWizard.Visible,["menu_open"]=p.ConnectionWizard.PresentationOpen,["wizard_interactive"]=p.ConnectionWizard.Interactive,["boot_menu_opened"]=bootMenuOpened,["boot_menu_verified"]=bootMenuTested,["menu_controls_opacity"]=PanelWindowController.Windows.FirstOrDefault(window=>window.Standalone&&window.Target==p.ConnectionWizard.transform)?.ControlsOpacity}.ToString());Need(p.NavigationMenu.gameObject.activeInHierarchy,"wrist menu disabled during "+tour.Step);Need(tour.Step!=TutorialStep.Done||stage>=9||tour.Closing,"tour ended early: "+p.ConnectionWizard.Message+" "+p.ConnectionWizard.LastFailure);double now=EditorApplication.timeSinceStartup;if(tour.Step==TutorialStep.RobotPlayback)File.WriteAllText(Path.Combine(Output,"playback-wait.json"),new JObject{["highlight"]=tour.HighlightSeconds,["elapsed"]=tour.StepSeconds,["mode"]=p.Session?.Timeline.Current.mode,["ready"]=p.Ready,["opening"]=p.OpeningComplete,["rest"]=p.motion.PoseAtRest,["panels"]=p.motion.PanelsReady,["wizard"]=p.ConnectionWizard.Visible,["error"]=p.PresentationError}.ToString());
                if(tour.Step==TutorialStep.Loading){if(!p.motion.PanelsReady)Need(!p.TimelineRevealComplete,"timeline preceded 3D opening");if(!p.TimelineRevealComplete)Need(!PanelWindowController.Windows.Any(w=>!w.Standalone&&w.Target!=null&&w.Target.gameObject.activeInHierarchy&&w.Target.GetComponent<MotionSystem>() is MotionSystem d&&d.role==MotionRole.Panel&&d.requested),"panels preceded timeline opening: "+string.Join(",",PanelWindowController.Windows.Where(w=>!w.Standalone&&w.Target!=null&&w.Target.gameObject.activeInHierarchy&&(w.Target.GetComponent<MotionSystem>()?.requested??false)).Select(w=>w.Title+":"+w.Target.name)));}
                if(tour.Step!=observed){observed=tour.Step;entered=now;advanced=false;File.WriteAllText(Path.Combine(Output,"progress.json"),new JObject{["stage"]=stage,["step"]=tour.Step.ToString(),["status"]=p.Status,["error"]=p.PresentationError}.ToString());}
                if(stage==0){p.GetComponent<TimelinePointerInput>().enabled=false;foreach(var b in p.view.GetComponents<Behaviour>())if(b.GetType().Name.Contains("TrackedPoseDriver"))b.enabled=false;p.view.transform.SetPositionAndRotation(new Vector3(0,1.3f,-2),Quaternion.identity);if(SkipScenario)tour.RestartForLaunch();tour.SendMessage("PlaceAnchor");tour.QueueConnection(()=>deferred++);if(FocusedScenario){tour.Skip();stage=40;}else if(SmallScaleScenario){tour.Skip();stage=50;}else stage=SkipScenario?21:1;return;}
                if(stage==21)Need(tour.Step==TutorialStep.Boot,"early Boot skip observer missed the restarted launch: "+tour.Step+" at "+tour.StepSeconds.ToString("R")+" seconds");
                if(stage==40){if(tour.Step!=TutorialStep.Done||tour.Closing)return;stage=16;return;}
                if(stage==50){if(tour.Step!=TutorialStep.Done||tour.Closing)return;StartFocusedGo2(p);return;}
                if(stage==22&&tour.Step==TutorialStep.Done&&!tour.Closing){
                    var bootArtwork=p.GetComponentInChildren<StartupArtwork>(true);Need(!bootArtwork.transform.Find("Rerun XR startup").gameObject.activeInHierarchy,"startup logo/cloud/backdrop survived Boot skip");Need(!bootArtwork.GetComponent<AudioSource>().isPlaying,"startup sound survived Boot skip");Need(WorkspacePassthrough.StartupOpacity==0,"startup passthrough opacity survived Boot skip");if(!p.ConnectionWizard.Interactive)return;Capture(p,"boot-skip-menu");earlyBootSkipVerified=true;StartFocusedGo2(p);return;
                }
                if(tour.Step==TutorialStep.Boot){
                    if(SkipScenario&&stage==21){if(tour.StepSeconds<.8f)return;Capture(p,"boot-before-skip");typeof(OnboardingController).GetField("applicationPaused",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).SetValue(tour,true);typeof(OnboardingController).GetField("highlightAge",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).SetValue(tour,1f);tour.Skip();Need(tour.Step==TutorialStep.Done&&!tour.Closing&&!tour.HoldTutorialPanels,"Boot skip was deferred by paused animation or scale correction");typeof(OnboardingController).GetField("applicationPaused",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).SetValue(tour,false);stage=22;return;}
                    if(!bootMenuTested&&now-entered>.6){
                        Need(now-entered<20,"startup menu did not accept normal open/close input within20seconds");
                        if(!bootMenuOpened){typeof(AppNavigationPanel).GetMethod("Activate",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).Invoke(p.NavigationMenu,null);Need(p.ConnectionWizard.PresentationOpen&&tour.Paused,"controller menu unavailable during startup");bootMenuOpened=true;return;}
                        if(bootMenuOpened){Need(now-entered<20,"startup menu did not accept normal hover/close within20seconds");if(!p.ConnectionWizard.Interactive)return;var startupMenuWindow=PanelWindowController.Windows.Single(window=>window.Standalone&&window.Target==p.ConnectionWizard.transform);var startupCloseRay=RayAt(startupMenuWindow.ControlFrame,startupMenuWindow.CloseRect);var startupInput=p.GetComponent<TimelinePointerInput>();startupInput.SubmitRay(startupCloseRay,false);if(startupMenuWindow.ControlsOpacity<.99f||ButtonActivationGuard.Blocks(startupCloseRay,startupInput.NearestUiDistance(startupCloseRay)))return;Need(tour.Paused&&p.ConnectionWizard.PresentationOpen,"startup modal ownership lost before close");Click(p,startupMenuWindow.ControlFrame,startupMenuWindow.CloseRect);Need(!p.ConnectionWizard.PresentationOpen,"actual window close failed during startup");bootMenuTested=true;return;}
                    }
                    if(now-entered>.9&&!advanced){Capture(p,"boot");advanced=true;}return;}
                if(tour.Step==TutorialStep.Welcome&&stage==1){if(now-entered<1)return;Need(p.Timeline.transform.Find("Play pause").GetComponent<RadialHoverFeedback>()!=null,"timeline hover is not shared");Need(p.NavigationMenu.GetComponentsInChildren<RadialHoverFeedback>(true).Length==2,"both wrists must share hover feedback");if(!pauseTested){p.ShowMainMenu();Need(tour.Paused,"wrist menu did not pause");Need(p.ConnectionWizard.TryControlRect("preferences",out _),"paused menu lacks settings");p.ConnectionWizard.CloseMenu();pauseTested=true;return;}if(tour.Paused||!tour.Narration.Interactive||tour.HighlightSeconds<.5f)return;Capture(p,"welcome");Need(!p.ConnectionWizard.Visible,"invitation reused the menu");Need(deferred==0,"link ran before dismissal");ClickTarget(p);stage=2;return;}
                if(tour.Step==TutorialStep.Introduction&&stage==2){if(now-entered<1.5)return;Need(NarrativeBackdropFeature.Copied>0&&NarrativeBackdropFeature.Drawn>0,"narrative scene-color refraction did not render");if(!advanced){Capture(p,"intro");var debug=new JArray(UnityEngine.Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None).Where(m=>m.name.Contains("source excerpt")).Select(m=>new JObject{["name"]=m.name,["position"]=m.transform.position.ToString(),["bounds"]=m.bounds.ToString(),["vertices"]=m.GetComponent<MeshFilter>().sharedMesh?.vertexCount,["shader"]=m.sharedMaterial.shader.name,["opacity"]=m.sharedMaterial.GetFloat("_Opacity"),["radius"]=m.sharedMaterial.GetFloat("_PointRadius"),["visible"]=m.isVisible,["viewport"]=p.view.WorldToViewportPoint(m.bounds.center).ToString()}));File.WriteAllText(Path.Combine(Output,"intro-geometry.json"),debug.ToString());advanced=true;}if(tour.StepSeconds>=7&&!introAdvanced){Capture(p,"intro-continue");Need(p.transform.Find("Tutorial target outline").gameObject.activeInHierarchy,"Continue highlight missing: age="+tour.StepSeconds+" highlight="+tour.HighlightSeconds+" actual="+((GameObject)typeof(OnboardingController).GetField("outlineRoot",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(tour)).activeInHierarchy+" target="+(tour.TryCurrentTarget(out var debugFrame,out _)?debugFrame.gameObject.activeInHierarchy.ToString():"none"));Need(tour.Step==TutorialStep.Introduction,"intro advanced without Continue");Need(p.GetComponentsInChildren<MeshRenderer>(true).Any(m=>m.name=="go2-moving source excerpt"&&m.bounds.size.x>3),"LiDAR intro lost metre scale");introAdvanced=true;ClickTarget(p);};return;}
                if(tour.Step==TutorialStep.Library&&stage==2){if(now-entered<1)return;Capture(p,"local-replays-highlight");var old=p.motion.targetPosition;p.Manipulator.ApplyTrackedHands(Vector3.zero,true,Vector3.right,false);Need(p.motion.targetPosition==old,"blocked workspace moved");p.Manipulator.Release();ClickTarget(p);stage=3;return;}
                if(tour.Step==TutorialStep.Go2&&(stage==2||stage==3)){if(now-entered<1)return;Need(tour.TryCurrentTarget(out var go2Frame,out var go2Bounds),"Go2 highlight target missing");var go2Depth=p.view.WorldToViewportPoint(go2Frame.TransformPoint(go2Bounds.center)).z;var labelDepth=p.view.WorldToViewportPoint(p.transform.Find("Tutorial annotation").position).z;Need(go2Depth-labelDepth>.075f,"Go2 label is flat on its highlighted card");Capture(p,"go2-highlight");Need(p.ConnectionWizard.TryControlRect("example-open-go2-moving",out _),"Go2 card missing");ClickTarget(p);stage=4;return;}
                if(SkipScenario&&stage==4&&tour.Step==TutorialStep.Robot){
                    var narrator=p.AssistantNarrator;
                    var skip=(RectTransform)Inspect(tour,"skipFrame");var skipRay=RayAt(skip,skip.rect);var input=p.GetComponent<TimelinePointerInput>();input.SubmitRay(skipRay,false);
                    if(skipPlaybackRearmed)Need(now<skipInterruptDeadline,"rearmed authored Skip playback failed to become interruptible");
                    if(!tour.Narration.Interactive||ButtonActivationGuard.Blocks(skipRay,input.NearestUiDistance(skipRay)))return;
                    // Establish playback only after the real Skip button's admission.
                    // The initial short title can finish while setup/rendering is busy.
                    if(!skipPlaybackRearmed){
                        tour.Narration.ShowAuthored(ExampleIntroduction.For(p.ActiveExampleId).TitleNarrationId,UiLocalization.Text("Continue"),tour.Continue,withHero:true);
                        skipPlaybackRevision=tour.Narration.NarrationRevision;skipInterruptDeadline=now+15;skipPlaybackRearmed=true;return;
                    }
                    var active=narrator.Coordinator.State.ActiveSpeech;
                    if(active==null||active.Id!=ScreenCue(tour.Narration,skipPlaybackRevision)||narrator.VoicePlaybackFrames<=0||narrator.VoicePlaybackFrames>=narrator.VoicePlaybackFramesTotal)return;
                    skippedCue=active.Id;var receipt=narrator.VoicePlaybackCompletionReceipt;Click(p,skip,skip.rect);
                    Need(tour.Closing||tour.Step==TutorialStep.Done,"Skip press was not accepted during speech");Need(narrator.Coordinator.State.ActiveSpeech?.Id!=skippedCue,"Skip retained the active authored cue until visual exit");Need(!narrator.Coordinator.State.SpokenCueIds.Contains(skippedCue)&&narrator.VoicePlaybackCompletionReceipt==receipt,"Skip fabricated a completed speech receipt");skipInterruptVerified=true;stage=20;return;
                }
                if(tour.Step==TutorialStep.Robot&&stage==4&&!SkipScenario){File.WriteAllText(Path.Combine(Output,"robot-state.json"),new JObject{["highlight"]=tour.HighlightSeconds,["target"]=tour.TryCurrentTarget(out var targetFrame,out _)?targetFrame.name:"none",["narration_visible"]=tour.Narration.Visible,["narration_text"]=tour.Narration.Text,["narration_complete"]=tour.Narration.NarrationComplete,["voice_text"]=p.AssistantNarrator.VoicePlaybackText,["voice_frames"]=p.AssistantNarrator.VoicePlaybackFrames,["voice_total"]=p.AssistantNarrator.VoicePlaybackFramesTotal,["menu"]=p.ConnectionWizard.Visible,["menu_open"]=p.ConnectionWizard.PresentationOpen}.ToString());if(tour.HighlightSeconds<1)return;Need(p.motion.OpeningHeld&&p.motion.Visibility==WorkspaceVisibility.Hidden,"robot introduction did not hide the workspace");p.view.transform.rotation=Quaternion.Euler(10,0,0);Capture(p,"robot-sensors");ClickTarget(p);p.view.transform.rotation=Quaternion.identity;return;}
                if(tour.Step==TutorialStep.Sees){Need(!p.motion.OpeningHeld,"second narration still blocks 3D reveal");if(tour.Narration.Visible&&p.motion.Opacity>.05f)concurrentTextAndSpatial=true;Need(tour.HoldTutorialPanels,"panels released while transition text remains visible");if(stage==4)return;}
                if(stage==20&&tour.Step==TutorialStep.Done&&!tour.Closing){if(!p.ConnectionWizard.Interactive)return;Need(!p.Ready&&p.Session==null,"skip retained a source");Need(p.ConnectionWizard.Interactive&&p.ConnectionWizard.Page=="home","skip did not return Home");Need(!tour.HoldTutorialPanels&&!p.motion.OpeningHeld&&!p.GetComponent<ExampleIntroductionController>().HoldsPanels,"skip retained introduction ownership");Need(deferred==1,"skip did not release link exactly once");Need(earlyBootSkipVerified,"early Boot skip regression did not run");Need(skipInterruptVerified&&!p.AssistantNarrator.Coordinator.State.SpokenCueIds.Contains(skippedCue),"Skip cancellation became a completed cue");File.WriteAllText(Path.Combine(Output,"skip-verification.json"),new JObject{["result"]="passed",["source_disposed"]=true,["early_boot_skip_clears_all_artwork_and_sound"]=earlyBootSkipVerified,["skip_works_with_paused_animation"]=true,["skip_retires_intro_owner"]=true,["accepted_skip_cancels_speech_immediately"]=skipInterruptVerified,["complete_production_input_tour"]=false,["setup_skips_welcome_and_library_explanation"]=true,["authored_playback_rearmed_after_button_admission"]=skipPlaybackRearmed,["interrupted_screen_revision"]=skipPlaybackRevision,["deferred_once"]=true,["pause_resume"]=pauseTested}.ToString());SessionState.SetBool(Key,false);preferences?.Dispose();Debug.Log("RERUN_XR_ONBOARDING_SKIP_PASS");EditorApplication.Exit(0);return;}
                if(tour.HoldTutorialPanels&&p.motion.PanelsReady){Need(!p.TimelineRevealComplete,"tutorial timeline appeared before scale completion");Need(!PanelWindowController.Windows.Any(w=>!w.Standalone&&w.Target!=null&&w.Target.GetComponent<MotionSystem>() is MotionSystem d&&d.role==MotionRole.Panel&&d.Interactive),"tutorial panels appeared before scale completion");}
                if(tour.Step==TutorialStep.LocateRobot||tour.Step==TutorialStep.RobotPlayback){Need(p.GetComponentsInChildren<RecordedSubjectAnnotation>(true).Count(annotation=>annotation.IsFor(p))==1,"robot must have exactly one permanent annotation");Need(!p.transform.Find("Tutorial annotation").gameObject.activeInHierarchy,"duplicate robot tutorial label is visible");}

                if(tour.Step==TutorialStep.Explore&&stage==9){if(!tour.Narration.Interactive)return;Capture(p,"explore-freely");ClickTarget(p);return;}
                if(tour.Step==TutorialStep.Assistant&&stage==9){
                    if(tour.HighlightSeconds<.75f||!tour.AssistantIntroductionComplete)return;
                    var narrator=p.AssistantNarrator;Need(!tour.Narration.Visible,"final assistant instruction still has a screen/button");Need(!narrator.VoiceActivationAllowed&&narrator.SphereInteractionAllowed,"final sphere did not retain the tutorial voice lock");
                    Need(narrator.VoicePlaybackAssetId==AuthoredNarrationCatalogue.Current.Get("tour.assistant").Id&&narrator.VoicePlaybackFramesTotal>0&&narrator.VoicePlaybackFrames==narrator.VoicePlaybackFramesTotal&&narrator.VoicePlaybackCompletionReceipt>0,"final sphere instruction lacks complete authored PCM playback");
                    // This UI fixture deliberately has no private cloud resource: the real click cannot start capture or an API request.
                    Need(!narrator.SpeechReady,"onboarding UI qualification must not load private cloud credentials");Capture(p,"assistant-instruction");var ray=new Ray(p.view.transform.position,(narrator.SpherePosition-p.view.transform.position).normalized);Need(narrator.Raycast(ray,out _),"actual final sphere is not reachable");
                    var input=p.GetComponent<TimelinePointerInput>();input.SubmitRay(ray,false);input.SubmitRay(ray,true);input.SubmitRay(ray,false);
                    Need(tour.Step==TutorialStep.Done&&narrator.VoiceActivationAllowed,"actual sphere click did not finish the tour and unlock voice");Need(!narrator.Coordinator.State.Listening,"UI fixture unexpectedly began microphone capture");narrator.UserInteraction();assistantClicked=true;return;
                }
                if(HandJoinScenario&&tour.Step==TutorialStep.Move&&stage==4){
                    if(!p.motion.PanelsReady||!p.motion.PoseAtRest||tour.HighlightSeconds<.6f)return;
                    var ray=new Ray(p.view.transform.position,(p.MapBase.Center-p.view.transform.position).normalized);
                    var center=p.MapBase.Center;
                    var direction=(center-p.view.transform.position).normalized;
                    using(var hands=new ReviewTrackedHandPose(p))
                    {
                        var leftTip=center+Vector3.left*.08f;
                        var rightTip=center+Vector3.right*.08f;
                        hands.UpdateLeft(leftTip,direction,1f);
                        hands.Update(rightTip,direction,1f);
                        BeginHandLaserGrab(p,ray);
                        Need(tour.Step==TutorialStep.Scale&&p.Manipulator.PointerWorkspaceCaptured,
                            "hand laser did not start the tutorial workspace grab");
                        var spatial=p.motion.EnsureSpatialPresentation();
                        var beforeOffset=spatial.ContentOffset;
                        var beforeCenter=spatial.PlatformCenter;
                        int released=0,started=0;
                        p.Manipulator.Released+=()=>released++;
                        p.Manipulator.GrabStarted+=()=>started++;
                        p.Manipulator.SendMessage("Update");
                        Need(p.Manipulator.PointerWorkspaceCaptured&&!p.Manipulator.Scaling,
                            "opposite hand already pinched was admitted without release");
                        hands.Update(rightTip,direction,0f);
                        p.Manipulator.SendMessage("Update");
                        Need(p.Manipulator.PointerWorkspaceCaptured&&
                            (bool)typeof(WorkspaceManipulator).GetField("pointerSecondHandReady",
                                System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(p.Manipulator),
                            "released partner was not marked ready while laser capture remained active");
                        hands.Update(rightTip,direction,1f);
                        p.Manipulator.SendMessage("Update");
                        if(!p.Manipulator.Scaling||!p.Manipulator.HandCaptured(true)||!p.Manipulator.HandCaptured(false))
                        {
                            var streams=new System.Collections.Generic.List<UnityEngine.XR.Hands.XRHandSubsystem>();
                            UnityEngine.SubsystemManager.GetSubsystems(streams);
                            var running=streams.First(value=>value.running);
                            var input=p.GetComponent<TimelinePointerInput>();
                            var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
                            object Field(string name)=>typeof(WorkspaceManipulator).GetField(name,flags)?.GetValue(p.Manipulator);
                            running.rightHand.GetJoint(UnityEngine.XR.Hands.XRHandJointID.Wrist).TryGetPose(out var wrist);
                            var trackingOrigin=p.view.transform.parent;
                            var position=trackingOrigin!=null?trackingOrigin.TransformPoint(wrist.position):wrist.position;
                            var directionWorld=trackingOrigin!=null?trackingOrigin.TransformDirection(wrist.rotation*Vector3.forward):wrist.rotation*Vector3.forward;
                            var otherRay=new Ray(position,directionWorld);
                            var uiDistance=input.NearestUiDistance(otherRay);
                            bool hitsWorkspace=p.Manipulator.WorkspaceRaycast(otherRay,out var workspaceDistance);
                            throw new InvalidOperationException("Fresh second pinch did not join laser grab: "+
                                "pointer="+p.Manipulator.PointerWorkspaceCaptured+", scaling="+p.Manipulator.Scaling+
                                ", left="+p.Manipulator.HandCaptured(true)+", right="+p.Manipulator.HandCaptured(false)+
                                ", leftTracked="+running.leftHand.isTracked+", rightTracked="+running.rightHand.isTracked+
                                ", leftPinch="+input.IsPinching(running.leftHand,false)+", rightPinch="+input.IsPinching(running.rightHand,false)+
                                ", source="+Field("pointerWorkspaceSource")+", ownerLeft="+Field("pointerHandLeft")+
                                ", partnerReady="+Field("pointerSecondHandReady")+", ui="+uiDistance+
                                ", workspace="+hitsWorkspace+"/"+workspaceDistance+
                                ", ready="+p.Ready+", requested="+p.motion.requested+
                                ", contentReady="+p.motion.ContentReady+", interactive="+p.motion.Interactive+
                                ", menuSuspended="+p.motion.MenuSuspended+", menuVisibility="+p.motion.MenuVisibility+
                                ", one="+Field("one")+", blockedL="+Field("blockedL")+", blockedR="+Field("blockedR")+
                                ", routerFence="+input.WaitingForInputRelease);
                        }
                        Need(Vector3.Distance(beforeOffset,spatial.ContentOffset)<.003f&&
                            Vector3.Distance(beforeCenter,spatial.PlatformCenter)<.003f&&released==0&&started==0,
                            "second-hand handoff jumped or emitted a release/new grab");
                        var providers=new System.Collections.Generic.List<UnityEngine.XR.Hands.XRHandSubsystem>();
                        UnityEngine.SubsystemManager.GetSubsystems(providers);
                        var subsystem=providers.First(value=>value.running);
                        Vector3 Pinch(UnityEngine.XR.Hands.XRHand hand)
                        {
                            if(!hand.GetJoint(UnityEngine.XR.Hands.XRHandJointID.IndexTip).TryGetPose(out var index) ||
                               !hand.GetJoint(UnityEngine.XR.Hands.XRHandJointID.ThumbTip).TryGetPose(out var thumb))
                                throw new InvalidOperationException("Joined hand lost fingertip tracking.");
                            var midpoint=(index.position+thumb.position)*.5f;
                            return p.view.transform.parent!=null?p.view.transform.parent.TransformPoint(midpoint):midpoint;
                        }
                        var left=Pinch(subsystem.leftHand);
                        var right=Pinch(subsystem.rightHand);
                        var midpoint=(left+right)*.5f;
                        var half=(right-left)*.5f;
                        var beforeScale=spatial.ContentScale;
                        var beforeRadius=spatial.RadiusMultiplier;
                        p.Manipulator.ApplyTrackedHands(midpoint-half*2,true,midpoint+half*2,true);
                        Need(spatial.ContentScale>beforeScale||spatial.RadiusMultiplier>beforeRadius,
                            "joined hands did not scale the captured workspace");
                        p.Manipulator.ApplyTrackedHands(midpoint-half*2,false,midpoint+half*2,false);
                        Need(!p.Manipulator.Scaling&&!p.Manipulator.Grabbed,
                            "two-hand release retained the workspace capture");
                        EndHandLaserGrab(p,ray);
                    }
                    SessionState.SetBool(Key,false);preferences?.Dispose();
                    Debug.Log("RERUN_XR_HAND_LASER_JOIN_PASS");
                    EditorApplication.Exit(0);return;
                }
                if(SmallScaleScenario&&tour.Step==TutorialStep.Move&&stage==4){
                    if(!p.motion.PanelsReady||!p.motion.PoseAtRest||tour.HighlightSeconds<.6f)return;
                    if(initialGo2Presentation==null)CheckGo2PresentationParity(p,"tutorial-before-first-grab");
                    var live=p.Session.Scene.Representations.FirstOrDefault(e=>(string)e.Parameters["entity_path"]=="/world/instantaneous_lidar");
                    Need(live!=null&&p.GetComponent<TutorialSilhouette>().SourceEntity==live.entity_idx,"focused scale lacks actual live LiDAR");
                    Need(p.Session.Scene.Representations.Where(e=>(string)e.Parameters["entity_path"]=="/world/prior_map").All(e=>!p.WorkspacePanels.SourceVisible(e.entity_idx)),"focused tutorial prior map was not hidden at source admission");
                    SixRecordingProof.RequireBound(p,"go2-moving");
                    var ray=new Ray(p.view.transform.position,(p.MapBase.Center-p.view.transform.position).normalized);var input=p.GetComponent<TimelinePointerInput>();
                    var spatial=p.motion.EnsureSpatialPresentation();
                    var beforeContentOffset=spatial.ContentOffset;
                    var beforePlatformCenter=spatial.PlatformCenter;
                    BeginHandLaserGrab(p,ray);
                    Need(tour.Step==TutorialStep.Scale&&p.Manipulator.PointerWorkspaceCaptured,"hand laser grab did not advance Move to Scale with capture retained");
                    var movement=Vector3.right*.08f;
                    grabHand.Position+=movement;grabHand.Tip+=movement;
                    grabHand.Ray=new Ray(ray.origin+movement,ray.direction);
                    input.SimulatePointerFrame(grabHand,default,true,ray);
                    Need(p.Manipulator.PointerWorkspaceCaptured&&
                        (Vector3.Distance(spatial.ContentOffset,beforeContentOffset)>.02f||
                         Vector3.Distance(spatial.PlatformCenter,beforePlatformCenter)>.02f),
                        "hand laser capture did not move the workspace while eye gaze remained on it");
                    acceptedGrabPreserved=true;stage=5;return;
                }
                if(tour.Step==TutorialStep.Move&&stage==4){
                    if(initialGo2Presentation==null)CheckGo2PresentationParity(p,"tutorial-before-first-grab");
                    var skipOverlay=(Transform)Inspect(tour,"overlay");
                    var liveSource=p.Session.Scene.Representations.FirstOrDefault(e=>(string)e.Parameters["entity_path"]=="/world/instantaneous_lidar");
                    Need(liveSource!=null&&p.GetComponent<TutorialSilhouette>().SourceEntity==liveSource.entity_idx,"tutorial silhouette is not bound to the actual live LiDAR source");
                    if(!loadedMenuOpened){
                        Need(p.Session.Scene.Representations.Where(e=>(string)e.Parameters["entity_path"]=="/world/prior_map").All(e=>!p.WorkspacePanels.SourceVisible(e.entity_idx)),"tutorial prior map was visible before its enable lesson");
                        Need(Vector3.Dot(skipOverlay.up,Vector3.up)>.999f,"Skip follows camera roll instead of gravity");
                        p.ShowMainMenu();tour.SendMessage("UpdateOverlay");
                        Need(tour.Paused&&!skipOverlay.gameObject.activeInHierarchy,"paused tour retained a dead Skip overlay");
                        loadedMenuOpened=true;return;
                    }
                    if(!loadedMenuClosed){
                        Need(tour.Paused&&!skipOverlay.gameObject.activeInHierarchy,"Skip overlay reappeared while the menu owns input");
                        if(!p.ConnectionWizard.Interactive)return;
                        if(loadedMenuInteractiveAt<0){loadedMenuInteractiveAt=now;return;}
                        if(now-loadedMenuInteractiveAt<.6)return;
                        var loadedMenuWindow=PanelWindowController.Windows.Single(window=>window.Standalone&&window.Target==p.ConnectionWizard.transform);
                        var loadedCloseRay=RayAt(loadedMenuWindow.ControlFrame,loadedMenuWindow.CloseRect);var loadedInput=p.GetComponent<TimelinePointerInput>();
                        loadedInput.SubmitRay(loadedCloseRay,false);
                        if(loadedMenuWindow.ControlsOpacity<.99f||ButtonActivationGuard.Blocks(loadedCloseRay,loadedInput.NearestUiDistance(loadedCloseRay)))return;
                        Capture(p,"loaded-map-menu-recovery");Click(p,loadedMenuWindow.ControlFrame,loadedMenuWindow.CloseRect);
                        Need(!p.ConnectionWizard.PresentationOpen,"actual window close did not release loaded-map menu");
                        loadedMenuClosed=true;return;
                    }
                    if(tour.Paused||!p.motion.PanelsReady||!p.motion.PoseAtRest||tour.HighlightSeconds<.6f)return;
                    Need(skipOverlay.gameObject.activeInHierarchy,"Skip did not return after resuming the loaded map");loadedMenuResumed=true;
                    p.view.transform.rotation=Quaternion.identity;if(now-entered<1.3)return;Need(concurrentTextAndSpatial,"second text and actual 3D content never overlapped");Capture(p,"spatial-silhouette");var mask=p.GetComponent<TutorialSilhouette>().MaskTexture;var priorTarget=RenderTexture.active;RenderTexture.active=mask;var maskPixels=new Texture2D(mask.width,mask.height,TextureFormat.RGBA32,false);maskPixels.ReadPixels(new Rect(0,0,mask.width,mask.height),0,0);maskPixels.Apply();File.WriteAllBytes(Path.Combine(Output,"silhouette-mask.png"),maskPixels.EncodeToPNG());Need(maskPixels.GetPixels32().Any(pixel=>pixel.r>0),"empty silhouette mask");UnityEngine.Object.DestroyImmediate(maskPixels);RenderTexture.active=priorTarget;
                    float initialContent=p.Manipulator.ContentScale,initialTargetScale=p.motion.targetScale;bool initialModel=p.motion.SpatialPresentation?.Initialized==true;var position=p.MapBase.Center;var ray=new Ray(p.view.transform.position,(position-p.view.transform.position).normalized);var input=p.GetComponent<TimelinePointerInput>();input.SubmitRay(ray,false);input.SubmitRay(ray,true);
                    Need(tour.Step==TutorialStep.Scale,"accepted grab did not complete immediately");Need(p.Manipulator.PointerWorkspaceCaptured,"grab capture was released between Move and Scale");File.WriteAllText(Path.Combine(Output,"accepted-grab-scale.json"),new JObject{["before_content_scale"]=initialContent,["after_content_scale"]=p.Manipulator.ContentScale,["before_target_scale"]=initialTargetScale,["after_target_scale"]=p.motion.targetScale,["model_initialized_before"]=initialModel,["model_initialized_after"]=p.motion.SpatialPresentation?.Initialized==true,["captured_region"]=p.Manipulator.CapturedRegion.ToString(),["step"]=tour.Step.ToString()}.ToString());Need(Mathf.Approximately(p.Manipulator.ContentScale,initialContent),"grab alone changed content scale: "+initialContent.ToString("R")+" -> "+p.Manipulator.ContentScale.ToString("R")+"; motion target "+initialTargetScale.ToString("R")+" -> "+p.motion.targetScale.ToString("R")+"; model initialized "+initialModel+" -> "+(p.motion.SpatialPresentation?.Initialized==true));acceptedGrabPreserved=true;stage=5;return;
                }
                if(tour.Step==TutorialStep.Scale){var fields=typeof(MotionSystem).GetFields(System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);var springs=new JObject();foreach(var field in fields.Where(value=>value.FieldType.Name=="Spring")){var spring=field.GetValue(p.motion);springs[field.Name]=JObject.FromObject(spring);}File.WriteAllText(Path.Combine(Output,"scale-diagnostic.json"),new JObject{["target"]=p.motion.targetScale,["presented"]=p.motion.PresentedScale,["rest"]=p.motion.PoseAtRest,["pointer"]=p.Manipulator.PointerWorkspaceCaptured,["grabbed"]=p.Manipulator.Grabbed,["manipulating"]=p.motion.manipulating,["springs"]=springs}.ToString());}
                if(tour.Step==TutorialStep.Scale&&stage==5){if(now-entered<1.3)return;if(!advanced){Capture(p,"scale-highlight");float before=p.Manipulator.ContentScale;scaleStepReference=before;Need(acceptedGrabPreserved&&p.Manipulator.PointerWorkspaceCaptured,"scaling required another grab or release");var ray=new Ray(p.view.transform.position,(p.MapBase.Center-p.view.transform.position).normalized);var input=p.GetComponent<TimelinePointerInput>();float scaleDelta=SmallScaleScenario?-.45f:.45f;p.Manipulator.ScalePointerWorkspace(scaleDelta);p.Manipulator.ScalePointerWorkspace(scaleDelta);tour.SendMessage("UpdateTarget");Need(tour.HighlightSeconds>0&&p.transform.Find("Tutorial grab circle outline").GetComponent<LineRenderer>().enabled,"scale guidance vanished during manipulation");if(simulatedHandGrab)EndHandLaserGrab(p,ray);else input.SubmitRay(ray,false);Need(Mathf.Abs(p.Manipulator.ContentScale/before-1)>=.1f,"production scaling did not change scale");advanced=true;}return;}
                if(tour.Step==TutorialStep.Camera&&stage==5){if(tour.HoldTutorialPanels)return;Need(Mathf.Approximately(p.Manipulator.ContentScale,scaleStepReference*Mathf.Exp(SmallScaleScenario?-.9f:.9f)),"tutorial changed the gesture scale on release: actual="+p.Manipulator.ContentScale.ToString("R")+", reference="+scaleStepReference.ToString("R")+", multiplier="+(SmallScaleScenario?.5f:1.5f));if(SmallScaleScenario){
                    if(!p.motion.PoseAtRest||p.motion.manipulating||!p.OpeningComplete||!tour.TryCurrentTarget(out var scaleCamera,out _))return;
                    Need(p.Manipulator.ContentScale<scaleStepReference,"focused negative scale did not shrink data");
                    Need(!p.Manipulator.PointerWorkspaceCaptured&&!p.Manipulator.Grabbed,"focused negative scale retained capture after physical release");
                    Capture(p,"small-scale-released");
                    File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="passed",["scope"]="focused negative data-scale gesture and release through production pointer routing after real Go2 source admission",["complete_production_input_tour"]=false,["setup_skips_welcome_and_library_explanation"]=true,["manifest_sha256"]=p.LocalPackageIdentity,["reference_scale"]=scaleStepReference,["released_scale"]=p.Manipulator.ContentScale,["expected_multiplier"]=Mathf.Exp(-.9f),["capture_released"]=true,["camera_target"]=scaleCamera.name,["hardware_verified"]=false}.ToString());
                    SessionState.SetBool(Key,false);preferences?.Dispose();Debug.Log("RERUN_XR_ONBOARDING_SMALL_SCALE_PASS");EditorApplication.Exit(0);return;
                }if(tour.TryCurrentTarget(out var cameraFrame,out var cameraBounds))p.view.transform.rotation=Quaternion.LookRotation(cameraFrame.TransformPoint(cameraBounds.center)-p.view.transform.position);return;}
                if(tour.Step==TutorialStep.RobotPlayback&&now-entered>.3)Need(p.GetComponentsInChildren<RecordedSubjectAnnotation>(true).Single(annotation=>annotation.IsFor(p)).Visible,"playing hid the permanent robot label");
                if(tour.Step==TutorialStep.RobotPlayback){File.WriteAllText(Path.Combine(Output,"playback-focus.json"),new JObject{["age"]=tour.StepSeconds,["highlight"]=tour.HighlightSeconds,["mode"]=p.Session?.Timeline.Current.mode,["loading"]=p.Loading,["playing_intent"]=p.TimelinePlayingIntent}.ToString());}
                if(tour.Step==TutorialStep.Play&&stage==5){if(now-entered<1||tour.HighlightSeconds<1)return;Need(p.Timeline.Pointer(new Ray(p.view.transform.position,Vector3.up),true,true)==TimelinePanel.Control.None,"rejected play pointer reported acceptance");p.Timeline.Release();Need(tour.Step==TutorialStep.Play,"play tutorial advanced without an accepted press");Capture(p,"play-highlight");var readme=p.TextPanels.FirstOrDefault(t=>t.IsReadme)?.transform??p.GetComponent<WorkspaceOverview>().Surface;Need(readme!=null&&readme.GetComponentInChildren<IllustratedDocument>().ImageCount>0,"Go2 README has no robot illustration");ReviewPanelCapture.Save(readme,readme.GetComponent<RerunPanelChrome>().PanelSize,Path.Combine(Output,"go2-readme.png"));Need(p.RecordedCanvases.CanvasCount==1,"Hong Kong RGB camera missing");SixRecordingProof.RequireBound(p,"go2-moving");ClickTarget(p);Need(p.SubjectPinEnabled,"accepted tutorial Play did not restore Go2 follow after scaling");stage=6;return;}
                if((tour.Step==TutorialStep.Camera||tour.Step==TutorialStep.Entities)&&stage==6){if(tour.HighlightSeconds>3.5&&!advanced){if(tour.Step==TutorialStep.Entities)ReviewPanelCapture.Save(p.WorkspacePanels.Chrome.transform,p.WorkspacePanels.Chrome.PanelSize,Path.Combine(Output,"recorded-entities.png"));File.WriteAllText(Path.Combine(Output,"windows-"+tour.Step+".json"),new JArray(PanelWindowController.Windows.Select(w=>new JObject{["title"]=w.Title,["target"]=w.Target?.name,["interactive"]=w.ContentInteractive,["canvas"]=w.Target?.GetComponent<Canvas>()?.enabled})).ToString());Capture(p,tour.Step.ToString().ToLower()+"-highlight");Need(p.transform.Find("Tutorial target outline").gameObject.activeInHierarchy,"visible tutorial panel lacks outline at "+tour.Step);if(tour.TryCurrentTarget(out var frame,out var bounds)){var drivers=frame.GetComponentsInParent<MotionSystem>();File.WriteAllText(Path.Combine(Output,"target-"+tour.Step+".json"),new JObject{["target"]=frame.name,["bounds"]=bounds.ToString(),["drivers"]=new JArray(drivers.Select(d=>new JObject{["name"]=d.name,["role"]=d.role.ToString(),["requested"]=d.requested,["interactive"]=d.Interactive,["visibility"]=d.Visibility.ToString()}))}.ToString());}advanced=true;}if(advanced&&tour.TryCurrentTarget(out var gazeFrame,out var gazeBounds))p.view.transform.rotation=Quaternion.LookRotation(gazeFrame.TransformPoint(gazeBounds.center)-p.view.transform.position);return;}
                if(tour.Step==TutorialStep.AccumulatedMap&&stage==6){p.view.transform.rotation=Quaternion.identity;var narrator=p.AssistantNarrator;var cue=(string)Inspect(tour,"guidanceCue");if(cue==null||narrator.Coordinator.State.ActiveSpeech?.Id!=cue||narrator.VoicePlaybackFrames<=0||narrator.VoicePlaybackFrames>=narrator.VoicePlaybackFramesTotal)return;Capture(p,"accumulated-map-highlight");interruptedMapCue=cue;var receipt=narrator.VoicePlaybackCompletionReceipt;ClickTarget(p);Need((bool)Inspect(tour,"LeavingHighlight"),"map press during speech did not start its accepted action");Need(narrator.Coordinator.State.ActiveSpeech?.Id!=cue,"accepted map press retained active guidance");Need(!narrator.Coordinator.State.SpokenCueIds.Contains(cue)&&narrator.VoicePlaybackCompletionReceipt==receipt,"map press fabricated a completed guidance cue");stage=7;return;}
                if(tour.Step==TutorialStep.Wrist&&stage==7){Need(!p.transform.Find("Tutorial annotation").gameObject.activeInHierarchy&&!p.transform.Find("Tutorial annotation").GetComponent<LineRenderer>().enabled,"wrist lesson rendered text or leader instead of outline only");if(wristPose==null)wristPose=new WristMenuPoseFixture(p.NavigationMenu);if(!wristPose.Present(p.view)||now-entered<1||tour.HighlightSeconds<1)return;Need(interruptedMapCue!=null&&!p.AssistantNarrator.Coordinator.State.SpokenCueIds.Contains(interruptedMapCue),"canceled map guidance became a completed cue");Need(p.Session.Scene.Representations.Any(e=>(string)e.Parameters["entity_path"]=="/world/instantaneous_lidar")&&p.Session.Scene.Representations.Where(e=>(string)e.Parameters["entity_path"]=="/world/instantaneous_lidar").All(e=>p.WorkspacePanels.VisibleViews.Contains(e.view_id)),"enabling prior map hid the shared spatial view");Capture(p,"wrist-highlight");ClickTarget(p);stage=8;return;}
                if(tour.Step==TutorialStep.Finish&&stage==8){if(now-entered<1)return;Need(p.GetComponentsInChildren<RecordedSubjectAnnotation>(true).All(label=>label.GetComponentsInChildren<Canvas>().Length==0),"recording label remained visible under the main menu");Capture(p,"finish-highlight");foreach(var image in p.ConnectionWizard.GetComponentsInChildren<MenuSpatialImage>()){var material=image.GetComponent<RawImage>().material;Need(material.GetFloat("_Depth")>0,"menu relief absent during tutorial");Need(Mathf.Abs(material.GetVector("_ReferenceEye").z)<10000,"image reference captured from collapsed menu");}var closeWindow=PanelWindowController.Windows.Single(window=>window.Standalone&&window.Target==p.ConnectionWizard.transform);Click(p,closeWindow.ControlFrame,closeWindow.CloseRect);Need(!p.ConnectionWizard.PresentationOpen,"actual close did not close the tutorial menu");stage=9;return;}
                if(tour.Step==TutorialStep.Explore&&now-entered>1){Need(!p.motion.MenuSuspended&&p.motion.MenuVisibility>.999f,"recording did not reappear after tutorial menu close");Need(p.motion.transform.localScale.x>=p.motion.PresentedScale*.99f,"3D content remained collapsed after tutorial menu close");}
                if(tour.Step==TutorialStep.Done&&stage==9){Need(assistantClicked,"tour skipped the final sphere activation");SixRecordingProof.RequireBound(p,"go2-moving");Need(p.Ready&&deferred==1,"completion did not retain replay and release pending link exactly once");Capture(p,"completed");p.ShowMainMenu();p.ConnectionWizard.ShowSettings();stage=10;entered=now;hoverSimulation=Time.unscaledTime;hoverFrame=Time.frameCount;return;}
                if(stage==10){if(Time.unscaledTime-hoverSimulation<.4f||Time.frameCount-hoverFrame<3||!p.ConnectionWizard.Interactive)return;Capture(p,"settings");foreach(var removed in new[]{"dominant-hand","reduced-motion","saved-hosts","reset-current"})Need(!p.ConnectionWizard.TryControlRect(removed,out _),"obsolete setting "+removed);Need(p.ConnectionWizard.TryControlRect("reset-all",out _),"global reset removed");
                    Need(p.ConnectionWizard.TryControlRect("resource-cache",out var hoverRect),"hover target missing");var point=p.ConnectionWizard.transform.TransformPoint(new Vector3(hoverRect.x+hoverRect.width*.2f,hoverRect.y+hoverRect.height*.8f,0));hoverRay=new Ray(point-p.ConnectionWizard.transform.forward*.2f,p.ConnectionWizard.transform.forward);hoverMaterial=p.ConnectionWizard.ContentFrame.Find("resource-cache").GetComponent<UnityEngine.UI.Graphic>().material;p.GetComponent<TimelinePointerInput>().SubmitRay(hoverRay,false);stage=11;entered=now;hoverSimulation=Time.unscaledTime;hoverFrame=Time.frameCount;return;}
                if(stage==11){p.GetComponent<TimelinePointerInput>().SubmitRay(hoverRay,false);if(Time.unscaledTime-hoverSimulation<.09f||Time.frameCount-hoverFrame<2)return;Need(!hoverMaterial.HasProperty("_Origin")&&!hoverMaterial.HasProperty("_Aspect"),"hover still depends on gaze position or radial extent");Need(hoverMaterial.GetFloat("_Reveal")>0,"whole-button hover failed to fade in");Capture(p,"hover-fading-in");stage=12;entered=now;hoverSimulation=Time.unscaledTime;hoverFrame=Time.frameCount;return;}
                if(stage==12){p.GetComponent<TimelinePointerInput>().SubmitRay(hoverRay,false);if(Time.unscaledTime-hoverSimulation<.5f||Time.frameCount-hoverFrame<4)return;Need(hoverMaterial.GetFloat("_Reveal")>.99f,"whole-button hover failed to reach full intensity");Capture(p,"hover-filled");stage=13;entered=now;hoverSimulation=Time.unscaledTime;hoverFrame=Time.frameCount;return;}
                if(stage==13){p.GetComponent<TimelinePointerInput>().SubmitRay(new Ray(p.view.transform.position,Vector3.up),false);if(Time.unscaledTime-hoverSimulation<.5f||Time.frameCount-hoverFrame<4)return;if(hoverMaterial.GetFloat("_Reveal")>=.01f&&now-entered<3)return;Need(hoverMaterial.GetFloat("_Reveal")<.01f,"whole-button hover did not fade out: "+hoverMaterial.GetFloat("_Reveal")+" frames="+(Time.frameCount-hoverFrame));Capture(p,"hover-retracted");
                    retainedSession=p.Session;retainedIdentity=p.LocalPackageIdentity;tour.RestartForLaunch();stage=14;entered=now;return;}
                if(stage==14&&tour.Step==TutorialStep.Welcome){if(now-entered<1)return;Need(ReferenceEquals(p.Session,retainedSession)&&p.LocalPackageIdentity==retainedIdentity,"launcher restart disposed the retained replay");Need(!p.TimelinePlayingIntent,"retained replay is still playing");Capture(p,"relaunch-welcome");tour.Skip();stage=15;entered=now;return;}
                if(stage==15&&tour.Step==TutorialStep.Done&&!tour.Closing){Need(ReferenceEquals(p.Session,retainedSession)&&p.Ready,"skip lost the retained replay");Need(p.ConnectionWizard.Page=="home","relaunch skip did not return gallery");stage=SmallScaleScenario?30:16;return;}
                if(stage==16){reopenStarted=now;reopenDeadline=DateTime.UtcNow.AddSeconds(90).Ticks;p.ConnectionWizard.CloseMenu();completionBefore=p.AssistantNarrator.VoicePlaybackCompletionReceipt;titleRevision=transitionRevision=0;reopenTask=p.OpenBundledRecordingAsync(p.BundledRecordings.Single(example=>example.Id==ReopenSourceAt(reopenIndex)),CancellationToken.None);stage=17;return;}
                if(stage==17){Need(now-reopenStarted<90,"reopened source did not prepare within90seconds; see runtime-state.json");if(!reopenTask.IsCompleted)return;reopenTask.GetAwaiter().GetResult();if(tour.Step!=TutorialStep.Robot)return;if(ReopenSourceAt(reopenIndex)=="go2-moving")CheckGo2PresentationParity(p,"outside-tutorial-reopen-"+reopenIndex);Need(tour.SampleIntroductionOnly,"reopened recording skipped standalone introduction");Need(tour.Narration.AuthoredLineId==ExampleIntroduction.For(ReopenSourceAt(reopenIndex)).TitleNarrationId,"wrong reopened introduction");titleRevision=tour.Narration.NarrationRevision;reopenedTitleInterrupted=!tour.Narration.NarrationComplete;Need(tour.Narration.TryPrimary(out var primaryFrame,out var primaryBounds),"reopened intro primary absent");Click(p,primaryFrame,primaryBounds);stage=18;return;}
                if(stage==18){if(tour.Step!=TutorialStep.Sees)return;if(reopenedTitleInterrupted)Need(!p.AssistantNarrator.Coordinator.State.SpokenCueIds.Contains(ScreenCue(tour.Narration,titleRevision)),"interrupted reopened title was falsely completed");Need(!p.motion.OpeningHeld,"Continue did not start 3D with second text");transitionRevision=tour.Narration.NarrationRevision;Need(tour.Narration.AuthoredLineId==ExampleIntroduction.For(ReopenSourceAt(reopenIndex)).TransitionNarrationId,"wrong reopened transition");stage=19;return;}
                if(stage==19){if(tour.Step!=TutorialStep.Done||!p.OpeningComplete)return;if(ReopenSourceAt(reopenIndex)=="go2-moving")CheckGo2PresentationParity(p,"outside-shown-"+reopenIndex);SixRecordingProof.RequireBound(p,ReopenSourceAt(reopenIndex));var spoken=p.AssistantNarrator.Coordinator.State.SpokenCueIds;Need(spoken.Contains(ScreenCue(tour.Narration,transitionRevision)),"automatic transition lacks exact complete PCM");if(reopenedTitleInterrupted)Need(!spoken.Contains(ScreenCue(tour.Narration,titleRevision)),"user interruption became a false completion");Need(p.AssistantNarrator.VoicePlaybackCompletionReceipt>=completionBefore+(reopenedTitleInterrupted?1:2),"reopened introduction lacks actual noninterrupted playback completions");reopenReceipts.Add(new JObject{["source"]=ReopenSourceAt(reopenIndex),["manifest_sha256"]=p.LocalPackageIdentity,["title_revision"]=titleRevision,["title_user_interrupted"]=reopenedTitleInterrupted,["transition_revision"]=transitionRevision,["completed_pcm_receipts"]=p.AssistantNarrator.VoicePlaybackCompletionReceipt-completionBefore});if(FocusedScenario&&reopenIndex+1<ReopenCount){focusedDeadline=DateTime.UtcNow.AddSeconds(60).Ticks;stage=41;}else{reopenIndex++;stage=reopenIndex<ReopenCount?16:30;}return;}
                if(stage==41){
                    p.CancelOpeningAutoplay();p.DiscardMenuPlaybackResume();
                    focusedSetupFinished=false;focusedPlaybackTask=PrepareFocusedPlayback(p);stage=42;return;
                }
                if(stage==42){
                    if(focusedPlaybackTask!=null){if(!focusedPlaybackTask.IsCompleted)return;focusedPlaybackTask.GetAwaiter().GetResult();focusedPlaybackTask=null;focusedSetupFinished=true;focusedPlaybackCursor=p.Session.Timeline.Current.t;focusedPlaybackStarted=now;focusedRenderStart=p.GetComponent<VerificationRenderPump>().RenderedFrames;}
                    bool staticScene=StaticFocusedSource(p);
                    if(now-focusedPlaybackStarted<1.25||p.GetComponent<VerificationRenderPump>().RenderedFrames<=focusedRenderStart||!staticScene&&p.Session.Timeline.Current.t<=focusedPlaybackCursor)return;
                    var identity=ReopenSourceAt(reopenIndex);int expectedCameras=identity=="go2-moving"?1:identity=="ur5-hanoi"||identity=="mast3r-slam"?2:identity=="openneuro-mri"?0:3;
                    Need(p.Ready&&p.motion.ContentReady&&p.RecordedCanvases.CanvasCount==expectedCameras,"focused replay did not deliver its expected camera panels: "+identity);
                    if(identity=="go2-moving")Need(p.Session.Scene.Representations.Any(e=>(string)e.Parameters["entity_path"]=="/world/instantaneous_lidar"),"focused playback has no current LiDAR");
                    if(identity=="openneuro-mri")Need(p.TensorPanels.Count()==3&&p.volumes.Visible.Count()==1,"focused MRI did not stage its original volume and three slices");
                    if(identity!="ur5-hanoi"&&identity!="openneuro-mri"&&p.points.LastDrawPairs<=0)return;
                    SixRecordingProof.RequireBound(p,identity);Capture(p,"repeat-moving-"+reopenIndex);
                    bool hidMap=false;
                    if(identity=="go2-moving"){
                        Need(p.WorkspacePanels.TutorialSourceControl("/world/prior_map",out var mapFrame,out var mapBounds,out var mapSource),"focused map control unavailable");
                        Need(!p.WorkspacePanels.SourceVisible(mapSource),"normal Go2 load did not apply prior-map default off");
                        var mapRay=RayAt(mapFrame,mapBounds);p.WorkspacePanels.Pointer(mapRay,true,true);p.WorkspacePanels.Pointer(mapRay,false,false);
                        Need(p.WorkspacePanels.SourceVisible(mapSource),"focused map visibility handler did not enable the initially hidden map");
                        p.WorkspacePanels.Pointer(mapRay,true,true);p.WorkspacePanels.Pointer(mapRay,false,false);
                        Need(!p.WorkspacePanels.SourceVisible(mapSource),"focused map visibility handler did not hide the map after enabling it");hidMap=true;
                    }
                    focusedMotionReceipts.Add(new JObject{["opening"]=reopenIndex,["id"]=identity,["manifest_sha256"]=p.LocalPackageIdentity,["playback_exercised"]=!staticScene,["playback_start"]=focusedPlaybackCursor.ToString(),["presented_cursor"]=p.Session.Scene.Cursor.ToString(),["playback_cursor"]=p.Session.Timeline.Current.t.ToString(),["point_draw_pairs"]=p.points.LastDrawPairs,["rgb_panels"]=p.RecordedCanvases.CanvasCount,["actual_render_frames"]=p.GetComponent<VerificationRenderPump>().RenderedFrames,["prior_map_hidden_through_actual_control"]=hidMap});
                    p.ShowMainMenu();stage=43;return;
                }
                if(stage==43){
                    if(!p.ConnectionWizard.PresentationOpen||!p.ConnectionWizard.Interactive||!p.motion.MenuSuspended)return;
                    Capture(p,"repeat-menu-hidden-"+reopenIndex);reopenIndex++;stage=16;return;
                }
                if(stage==30)WristMotionVerification.Check(p,Output);
                if(stage==30&&FocusedScenario){
                    File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="passed",["scenario"]=MriSwitchScenario?"mri-go2-mri-with-static-volume-and-moving-source-switching":AllSourcesScenario?"all-six-standalone-introductions-with-actual-replay-and-source-switching":"three-go2-openings-with-moving-rgb-lidar-hidden-map-and-menu",["complete_production_input_tour"]=false,["moving_frame_setup"]=focusedMotionReceipts,["repeated_recording_introductions"]=reopenReceipts,["hardware_verified"]=false}.ToString());SessionState.SetBool(Key,false);preferences?.Dispose();Debug.Log("RERUN_XR_REPEAT_SOURCE_PASS");EditorApplication.Exit(0);return;
                }
                if(stage==30){
                    File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="passed",["real_bundled_go2"]=true,["complete_production_input_tour"]=true,["manual_introduction"]=true,["map_auto_enters_grab"]=acceptedGrabPreserved,["loaded_map_menu_hides_skip_and_resumes_grab"]=loadedMenuOpened&&loadedMenuClosed&&loadedMenuResumed&&acceptedGrabPreserved,["grab_immediate_preserves_capture"]=acceptedGrabPreserved,["active_map_guidance_interrupted_without_completion"]=interruptedMapCue!=null,["second_text_and_spatial_concurrent"]=concurrentTextAndSpatial,["deferred_link_once"]=true,["final_assistant_authored_pcm_and_actual_sphere_click"]=assistantClicked,["private_cloud_credentials_loaded"]=false,["gaze_origin_hover_spread_and_retraction"]=true,["pause_resume"]=pauseTested,["repeated_launch_retains_paused_replay"]=true,["repeated_recording_introductions"]=reopenReceipts,["hardware_verified"]=false}.ToString());SessionState.SetBool(Key,false);preferences?.Dispose();Debug.Log("RERUN_XR_ONBOARDING_PASS");EditorApplication.Exit(0);}

            }catch(Exception error){RestoreHandLaserPreference();wristPose?.Dispose();wristPose=null;SessionState.SetBool(Key,false);File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="failed",["stage"]=stage,["error"]=error.ToString()}.ToString());Debug.LogException(error);EditorApplication.Exit(1);}
        }
    }
}
#endif
