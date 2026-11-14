#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Actual production app scene, pinned host, camera worker and native-fixture journey; no headset claim.</summary>
    [InitializeOnLoad]
    public static class Go2LiveVerification
    {
        const string Key="rerunxr.go2.live.verification";
        static PreferenceVerificationScope preferences;
        static WorkspacePresenter owner;static Go2DemoReviewSequence sequence;
        static bool started,finished,skipRequested,menuCaptured;
        static double entered,stageEntered,visualReadySince=-1,nextProgress;static int observedStage=-1,screenshotIndex;
        static string pendingStageName;
        static RenderTexture framePumpTarget;static bool renderingPump;static long pumpedFrames,completedPumpFrames;
        static readonly JArray screenshots=new JArray(),chapters=new JArray();
        static readonly HashSet<int> capturedStages=new HashSet<int>();
        static string Output=>Environment.GetEnvironmentVariable("RERUN_XR_GO2_OUTPUT")??throw new InvalidOperationException("RERUN_XR_GO2_OUTPUT is required");
        static double Now=>Time.realtimeSinceStartupAsDouble;
        static Go2LiveVerification()
        {
            if(SessionState.GetBool(Key,false))preferences=new PreferenceVerificationScope();
            EditorApplication.update+=Bootstrap;
            EditorApplication.quitting+=()=>{ReleaseFramePump();preferences?.Dispose();};
        }
        public static void Run()
        {
            if(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RERUN_XR_GO2_REVIEW_CODE")))throw new InvalidOperationException("Live Go2 verification requires the owned host fixture and paired code");
            Directory.CreateDirectory(Output);File.Delete(Path.Combine(Output,"go2-live-verification.json"));
            Environment.SetEnvironmentVariable("RERUN_XR_VERIFY_ONBOARDING","1");
            Environment.SetEnvironmentVariable("RERUN_XR_TOKEN",null);Environment.SetEnvironmentVariable("RERUN_XR_CONNECT_CODE",null);
            preferences=new PreferenceVerificationScope();EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            var presenter=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();
            if(presenter==null)throw new InvalidOperationException("Production app scene has no workspace presenter");
            presenter.token="";presenter.endpoint="ws://127.0.0.1:1/ws";
            SessionState.SetBool(Key,true);SessionState.SetString(Key+"deadline",DateTime.UtcNow.AddMinutes(12).Ticks.ToString());
            EditorApplication.isPlaying=true;
        }
        static void Bootstrap()
        {
            if(!SessionState.GetBool(Key,false)||!EditorApplication.isPlaying||started)return;
            try
            {
                owner=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(owner?.Onboarding==null||owner.NavigationMenu==null||owner.view==null)return;
                owner.GetComponent<TimelinePointerInput>().enabled=false;
                foreach(var behaviour in owner.view.GetComponents<Behaviour>())if(behaviour.GetType().Name.Contains("TrackedPoseDriver"))behaviour.enabled=false;
                owner.view.transform.SetPositionAndRotation(new Vector3(0,1.3f,-2),Quaternion.identity);
                owner.view.fieldOfView=64;owner.view.aspect=4f/3;owner.view.stereoTargetEye=StereoTargetEyeMask.None;
                WorkspacePassthrough.CaptureGradient=true;
                framePumpTarget=new RenderTexture(1440,1080,24){name="Go2 live verification frame pump"};
                if(!framePumpTarget.Create())throw new InvalidOperationException("Could not create the production Go2 render-pump target");
                RenderPipelineManager.endCameraRendering+=CameraCompleted;
                entered=Now;started=true;
                owner.gameObject.AddComponent<ReviewCaptureFrameDriver>().CaptureTick=Tick;
            }
            catch(Exception error){Finish(error);}
        }
        static void Tick()
        {
            if(finished||!SessionState.GetBool(Key,false))return;
            try
            {
                if(DateTime.UtcNow.Ticks>long.Parse(SessionState.GetString(Key+"deadline","0")))throw new TimeoutException("Production Go2 Unity journey exceeded its12-minute software gate");
                // Batch mode may not render a Game camera by itself. Complete actual
                // production camera work every frame, including before resource readiness.
                // This lets renderer GPU fences retire without manufacturing a receipt.
                PumpProductionFrame();
                if(!skipRequested)
                {
                    if(Now-entered<.6)return;Capture("startup","Normal production startup before the public Skip tour action");
                    owner.Onboarding.Skip();skipRequested=true;entered=Now;return;
                }
                if(!menuCaptured)
                {
                    if(owner.Onboarding.Closing||owner.Onboarding.Step!=TutorialStep.Done||owner.ConnectionWizard?.Page!="home"||!owner.ConnectionWizard.Interactive)return;
                    if(Now-entered<1)return;
                    Capture("main-menu","Normal main menu after the public Skip tour action");menuCaptured=true;
                    owner.ConnectionWizard.CloseMenu();
                    sequence=new Go2DemoReviewSequence(owner,title=>chapters.Add(new JObject{["title"]=title,["realtime"]=Now}));return;
                }
                bool complete=sequence.Tick();int stage=sequence.Stage;
                if(stage!=observedStage){observedStage=stage;stageEntered=Now;visualReadySince=-1;pendingStageName=sequence.StageName;}
                bool outlineStage=pendingStageName=="outline"||pendingStageName=="reacquired";
                bool visualReady=(pendingStageName!="resume"||owner.Session?.Go2Demo.SafetyStopped==true)&&(!outlineStage||owner.Go2Outline?.Eligible==true)
                    &&(pendingStageName!="confirm"||owner.Session?.Go2Demo.Phase==RerunXR.Client.Go2CandidatePhase.Frozen)
                    &&(pendingStageName!="moving"||owner.Session?.Go2Demo.Phase==RerunXR.Client.Go2CandidatePhase.Executing);
                if(!visualReady)visualReadySince=-1;else if(visualReadySince<0)visualReadySince=Now;
                if(!capturedStages.Contains(stage)&&visualReady&&Now-stageEntered>=.55&&Now-visualReadySince>=(outlineStage ? .75 : .25))
                {
                    Capture("stage-"+stage.ToString("D2")+"-"+pendingStageName,"Production live Go2 journey: "+pendingStageName);
                    capturedStages.Add(stage);
                }
                // A growing wire trace is captured once at completion. Serializing it
                // every render frame can itself starve camera freshness and control IO.
                if(Now>=nextProgress){nextProgress=Now+1;
                    File.WriteAllText(Path.Combine(Output,"go2-live-progress.json"),new JObject{["stage"]=stage,["stage_name"]=sequence.StageName,["ready"]=owner.Ready,["status"]=owner.Status,["motion_phase"]=owner.Session?.Go2Demo.MotionPhase,["camera"]=owner.GetComponentInChildren<Go2CameraClient>(true)?.Status,["render_pump_frames"]=pumpedFrames,["completed_camera_frames"]=completedPumpFrames,["diagnostics"]=sequence.RuntimeDiagnostics}.ToString(Formatting.None));}
                if(complete){if(pumpedFrames==0||completedPumpFrames<pumpedFrames)throw new InvalidOperationException("Production frame pump did not complete actual camera renders");if(owner.Go2Outline?.Eligible!=true)throw new InvalidOperationException("Final live capture requires a currently fresh qualified outline");Capture("complete-reacquired","Fresh detector outline after completed movement and confirmed Stop");Finish(null);}
            }
            catch(Exception error){Finish(error);}
        }
        static void CameraCompleted(ScriptableRenderContext context,Camera camera)
        {if(renderingPump&&owner!=null&&camera==owner.view)completedPumpFrames++;}
        static void PumpProductionFrame()
        {
            var camera=owner.view;var previous=camera.targetTexture;var active=RenderTexture.active;long before=completedPumpFrames;
            try
            {
                camera.targetTexture=framePumpTarget;Canvas.ForceUpdateCanvases();
                // This callback runs after production LateUpdates. They already queued
                // normal draws; only the existing review clock requires explicit draws.
                if(PresentationTime.Capturing)owner.RenderForReview();
                renderingPump=true;camera.Render();pumpedFrames++;
                if(completedPumpFrames<=before)throw new InvalidOperationException("Production camera.Render did not emit its real endCameraRendering receipt");
            }
            finally{renderingPump=false;camera.targetTexture=previous;RenderTexture.active=active;}
        }
        static void ReleaseFramePump()
        {
            RenderPipelineManager.endCameraRendering-=CameraCompleted;
            if(framePumpTarget!=null){framePumpTarget.Release();UnityEngine.Object.DestroyImmediate(framePumpTarget);framePumpTarget=null;}
        }
        static void Capture(string name,string caption)
        {
            if(framePumpTarget==null||pumpedFrames==0||completedPumpFrames<pumpedFrames)throw new InvalidOperationException("A screenshot requires the completed production frame pump");
            int width=framePumpTarget.width,height=framePumpTarget.height;
            var image=new Texture2D(width,height,TextureFormat.RGB24,false);var active=RenderTexture.active;
            try
            {
                // Read the one actual camera render already completed this frame.
                // A second camera.Render could reuse GPU reads after the pump's fence;
                // resubmitting RenderForReview would instead double the queued draws.
                RenderTexture.active=framePumpTarget;image.ReadPixels(new Rect(0,0,width,height),0,0);image.Apply();
                var filename=(screenshotIndex++).ToString("D2")+"-"+name+".png";File.WriteAllBytes(Path.Combine(Output,filename),image.EncodeToPNG());
                screenshots.Add(new JObject{["file"]=filename,["caption"]=caption,["realtime"]=Now,["render_receipt"]=completedPumpFrames,["pixel_width"]=width,["pixel_height"]=height,["source"]=owner.Session?.Go2Demo.SourceGeneration??0,["physical_headset_recording"]=false});
            }
            finally{RenderTexture.active=active;UnityEngine.Object.DestroyImmediate(image);}
        }
        static void Finish(Exception failure)
        {
            if(finished)return;finished=true;
            var report=new JObject{["result"]=failure==null?"passed":"failed",["go2_demo_completed"]=failure==null&&sequence?.Completed==true,
                ["public_tutorial_skip"]=skipRequested,["normal_main_menu"]=menuCaptured,["production_rendering"]=screenshots.Count>0,["render_pump_frames"]=pumpedFrames,["completed_camera_frames"]=completedPumpFrames,
                ["actual_pinned_host_camera_worker_path"]=sequence?.Completed==true,["physical_headset_verified"]=false,["physical_stopping_verified"]=false,
                ["connection_failure"]=owner?.ConnectionFailure?.ToString(),["connection_failure_type"]=owner?.ConnectionFailure?.GetType().FullName,["diagnostics"]=sequence?.RuntimeDiagnostics,["proof"]=sequence?.Proof,["chapters"]=chapters,["screenshots"]=screenshots};
            if(failure!=null){report["error"]=failure.ToString();Debug.LogException(failure);}
            try{Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"go2-live-verification.json"),report.ToString(Formatting.Indented));}
            finally{SessionState.SetBool(Key,false);ReleaseFramePump();preferences?.Dispose();preferences=null;Debug.Log(failure==null?"RERUN_XR_GO2_LIVE_PASS":"RERUN_XR_GO2_LIVE_FAIL");EditorApplication.Exit(failure==null?0:1);}
        }
    }
}
#endif
