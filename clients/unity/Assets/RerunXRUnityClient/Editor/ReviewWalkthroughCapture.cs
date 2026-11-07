#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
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
        const int Width=1440,Height=1080;
        static readonly List<object> frames=new List<object>();
        static readonly List<object> chapters=new List<object>();
        static PreferenceVerificationScope preferences;static Process encoder;static BinaryWriter audio;static bool audioStarted;
        static RenderTexture target;static Texture2D pixels;
        static double start,nextFrame,entered,dataShown=-1;static int index,menuStage=-1;
        static bool initialized,dragging,dragReleased;static Ray dragRay;static string clickedTarget;
        static TutorialStep observed=(TutorialStep)(-1);
        static string Folder=>Environment.GetEnvironmentVariable("RERUN_XR_REVIEW_CAPTURE");
        static ReviewWalkthroughCapture(){if(SessionState.GetBool(Key,false))preferences=new PreferenceVerificationScope();EditorApplication.update+=Bootstrap;}
        public static void Run()
        {
            if(string.IsNullOrEmpty(Folder))throw new InvalidOperationException("RERUN_XR_REVIEW_CAPTURE is required");
            Directory.CreateDirectory(Folder);Directory.CreateDirectory(Path.Combine(Folder,"frames"));
            Environment.SetEnvironmentVariable("RERUN_XR_VERIFY_ONBOARDING","1");
            Environment.SetEnvironmentVariable("RERUN_XR_TOKEN",null);Environment.SetEnvironmentVariable("RERUN_XR_CONNECT_CODE",null);
            preferences=new PreferenceVerificationScope();EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            var owner=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();owner.token="";owner.endpoint="ws://127.0.0.1:1/ws";
            SessionState.SetBool(Key,true);SessionState.SetString(Key+"deadline",DateTime.UtcNow.AddMinutes(30).Ticks.ToString());EditorApplication.isPlaying=true;
        }
        static void Click(WorkspacePresenter p,Transform frame,Rect bounds)
        {
            Vector3 point=frame.TransformPoint(bounds.center);var ray=new Ray(point-frame.forward*.2f,frame.forward);
            var input=p.GetComponent<TimelinePointerInput>();input.SubmitRay(ray,false);input.SubmitRay(ray,true);input.SubmitRay(ray,false);
        }
        static void Target(WorkspacePresenter p){if(!p.Onboarding.SampleIntroductionOnly&&p.Onboarding.HighlightSeconds<.25f)return;var key=menuStage+":"+p.Onboarding.Step;if(clickedTarget==key||!p.Onboarding.TryCurrentTarget(out var frame,out var bounds))return;clickedTarget=key;Click(p,frame,bounds);}
        static bool Control(WorkspacePresenter p,string name,bool press=true)
        {
            if(!p.ConnectionWizard.Interactive||!p.ConnectionWizard.TryControlRect(name,out var bounds))return false;
            if(press)Click(p,p.ConnectionWizard.transform,bounds);
            else{var point=p.ConnectionWizard.transform.TransformPoint(bounds.center);p.GetComponent<TimelinePointerInput>().SubmitRay(new Ray(point-p.ConnectionWizard.transform.forward*.2f,p.ConnectionWizard.transform.forward),false);}
            return true;
        }
        static bool Back(WorkspacePresenter p)
        {
            if(!p.ConnectionWizard.Interactive)return false;
            var window=PanelWindowController.Windows.First(w=>w.Standalone&&w.Target==p.ConnectionWizard.transform);
            Click(p,window.ControlFrame,window.BackRect);return p.ConnectionWizard.Page=="home";
        }
        static void Chapter(string title){chapters.Add(new{title,seconds=index/30.0,frame=index});}
        static void Bootstrap(){if(!initialized)Update();}
        public static void Tick(){if(initialized)Update();}
        static void Record(WorkspacePresenter p,double now)
        {
            var camera=p.view;var previous=camera.targetTexture;var active=RenderTexture.active;
            try{Canvas.ForceUpdateCanvases();camera.targetTexture=target;p.RenderForReview();camera.Render();RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,Width,Height),0,0);pixels.Apply();
                var bytes=pixels.GetRawTextureData<byte>().ToArray();encoder.StandardInput.BaseStream.Write(bytes,0,bytes.Length);
                var name=index.ToString("D6")+".jpg";
                if(index%15==0)File.WriteAllBytes(Path.Combine(Folder,"frames",name),pixels.EncodeToJPG(94));
                frames.Add(new{file=name,seconds=index/30.0,chapter=menuStage>=0?"Main menu":observed==TutorialStep.Boot?"Startup":"Tutorial",step=observed.ToString(),menu_page=p.ConnectionWizard.Page,menu_stage=menuStage,point_draws=p.points.LastDrawPairs});
                if(audioStarted){int count=AudioRenderer.GetSampleCountForCaptureFrame();using(var samples=new NativeArray<float>(count*2,Allocator.Temp)){if(AudioRenderer.Render(samples))foreach(float sample in samples)audio.Write(sample);}}
                index++;PresentationTime.CaptureSeconds=index/30.0;
            }finally{camera.targetTexture=previous;RenderTexture.active=active;}
        }
        static void Update()
        {
            if(!SessionState.GetBool(Key,false)||!EditorApplication.isPlaying)return;
            try{
                double now=index/30.0;if(DateTime.UtcNow.Ticks>long.Parse(SessionState.GetString(Key+"deadline","0")))throw new TimeoutException("Review walkthrough timed out");
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p?.Onboarding==null)return;
                if(!initialized){
                    p.GetComponent<TimelinePointerInput>().enabled=false;foreach(var b in p.view.GetComponents<Behaviour>())if(b.GetType().Name.Contains("TrackedPoseDriver"))b.enabled=false;
                    p.view.transform.SetPositionAndRotation(new Vector3(0,1.3f,-2),Quaternion.identity);p.view.fieldOfView=64;p.view.aspect=Width/(float)Height;p.view.stereoTargetEye=StereoTargetEyeMask.None;p.Onboarding.SendMessage("PlaceAnchor");p.Onboarding.RestartForLaunch();p.GetComponentInChildren<StartupArtwork>(true)?.Boot(0);
                    target=new RenderTexture(Width,Height,24);target.Create();pixels=new Texture2D(Width,Height,TextureFormat.RGB24,false);start=0;PresentationTime.Capturing=true;PresentationTime.CaptureSeconds=0;Time.captureDeltaTime=1f/30;
                    encoder=new Process{StartInfo=new ProcessStartInfo("/opt/homebrew/bin/ffmpeg","-hide_banner -loglevel error -y -f rawvideo -pixel_format rgb24 -video_size 1440x1080 -framerate 30 -i pipe:0 -vf vflip -c:v h264_videotoolbox -b:v 8000000 -pix_fmt yuv420p \""+Path.Combine(Folder,"rendered.mp4")+"\""){UseShellExecute=false,RedirectStandardInput=true}};encoder.Start();audio=new BinaryWriter(File.Create(Path.Combine(Folder,"audio.f32")));audioStarted=AudioRenderer.Start();
                    p.gameObject.AddComponent<ReviewCaptureFrameDriver>().CaptureTick=Tick;initialized=true;Chapter("Startup / launch screen");return;
                }
                var tour=p.Onboarding;
                if(tour.Step!=observed){observed=tour.Step;entered=now;if(observed==TutorialStep.Welcome)Chapter("Tutorial flow");}
                float age=(float)(now-entered);
                if(menuStage<0){
                    Vector3? look=null;
                    if(observed==TutorialStep.Robot)look=p.view.transform.position+Vector3.forward*.85f-Vector3.up*.15f;
                    else if(observed==TutorialStep.Move||observed==TutorialStep.Scale)look=p.MapBase.Center+Vector3.up*.10f;
                    else if(observed==TutorialStep.LocateRobot||observed==TutorialStep.Play||observed==TutorialStep.Camera||observed==TutorialStep.Entities||observed==TutorialStep.Costmap){if(tour.TryCurrentTarget(out var f,out var b))look=f.TransformPoint(b.center);}
                    var rotation=look.HasValue?Quaternion.LookRotation(look.Value-p.view.transform.position,Vector3.up):Quaternion.identity;
                    p.view.transform.rotation=Quaternion.Slerp(p.view.transform.rotation,rotation,1-Mathf.Exp(-PresentationTime.DeltaTime*4));
                }else {var desired=tour.SampleIntroductionOnly&&tour.Step==TutorialStep.Robot?Quaternion.Euler(10,0,0):menuStage==10&&tour.Step==TutorialStep.Done&&p.Ready?Quaternion.LookRotation(p.MapBase.Center+Vector3.up*.10f-p.view.transform.position,Vector3.up):Quaternion.identity;p.view.transform.rotation=Quaternion.Slerp(p.view.transform.rotation,desired,1-Mathf.Exp(-PresentationTime.DeltaTime*4));}
                Record(p,now);
                if(menuStage>=0){NormalMenu(p,now);return;}
                switch(observed){
                    case TutorialStep.Welcome:if(age>2&&tour.Narration.Interactive&&tour.HighlightSeconds>.5f)Target(p);break;
                    case TutorialStep.Introduction:if(tour.StepSeconds>5)Target(p);break;
                    case TutorialStep.Go2:if(age>2&&p.ConnectionWizard.Interactive)Target(p);break;
                    case TutorialStep.Robot:if(age>4&&tour.HighlightSeconds>1)Target(p);break;
                    case TutorialStep.Move:
                        if(age<1.5f)break;
                        var input=p.GetComponent<TimelinePointerInput>();
                        if(!dragging&&!dragReleased){dragRay=new Ray(p.view.transform.position,(p.MapBase.Center-p.view.transform.position).normalized);input.SubmitRay(dragRay,false);input.SubmitRay(dragRay,true);dragging=true;}
                        if(dragging){var ray=dragRay;ray.origin+=Vector3.right*(.10f*Mathf.Clamp01((age-1.5f)/.8f));bool held=age<2.3f;input.SubmitRay(ray,held);if(!held){dragging=false;dragReleased=true;}}break;
                    case TutorialStep.Scale:
                        if(age>1.5f&&age<2.5f){var scaleRay=new Ray(p.view.transform.position,(p.MapBase.Center-p.view.transform.position).normalized);var scaleInput=p.GetComponent<TimelinePointerInput>();scaleInput.SubmitRay(scaleRay,false);scaleInput.SubmitRay(scaleRay,true);p.Manipulator.ScalePointerWorkspace(PresentationTime.DeltaTime*.25f);scaleInput.SubmitRay(scaleRay,false);}break;
                    case TutorialStep.Play:if(age>1.5f&&tour.HighlightSeconds>.75f&&p.Timeline.Interactive)Target(p);break;
                    case TutorialStep.Costmap:if(age>2)Target(p);break;
                    case TutorialStep.Wrist:if(age>1.8f)Target(p);break;
                    case TutorialStep.Finish:if(age>1.8f&&p.ConnectionWizard.Interactive)Target(p);break;
                    case TutorialStep.Explore:if(age>2&&tour.Narration.Interactive)Target(p);break;
                    case TutorialStep.Done:
                        if(tour.Closing)break;
                        if(!p.Ready)throw new InvalidOperationException("Tutorial ended before the replay was ready: "+p.ConnectionWizard.Message);
                        Chapter("Main menu outside tutorial");menuStage=0;entered=now;p.view.transform.rotation=Quaternion.identity;p.ShowMainMenu();break;
                }
            }catch(Exception error){Finish(error);}
        }
        static void NormalMenu(WorkspacePresenter p,double now)
        {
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
                case 8:advance=Control(p,"example-open-go2-moving");break;
                case 9:if(p.Onboarding.SampleIntroductionOnly&&p.Onboarding.Step==TutorialStep.Robot&&p.Onboarding.StepSeconds>3){var skip=p.GetComponentsInChildren<RectTransform>(true).First(t=>t.name=="Skip tutorial");Click(p,skip,skip.rect);advance=true;}break;
                case 10:if(p.Onboarding.Step==TutorialStep.Done&&p.Ready){if(dataShown<0)dataShown=now;if(now-dataShown>4)Finish(null);}return;
                case 11:advance=Control(p,"example-open-go2-moving");break;
                case 12:if(p.Onboarding.SampleIntroductionOnly&&p.Onboarding.Step==TutorialStep.Robot){var skip=p.GetComponentsInChildren<RectTransform>(true).First(t=>t.name=="Skip tutorial");Click(p,skip,skip.rect);advance=true;}break;
                case 13:if(p.Onboarding.Step==TutorialStep.Done&&p.Ready)Finish(null);return;
            }
            if(advance){menuStage++;entered=now;}
        }
        static void Finish(Exception error)
        {
            SessionState.SetBool(Key,false);PresentationTime.Capturing=false;Time.captureDeltaTime=0;if(audioStarted)AudioRenderer.Stop();audio?.Dispose();if(encoder!=null){encoder.StandardInput.Close();encoder.WaitForExit();if(encoder.ExitCode!=0&&error==null)error=new Exception("Video encoder failed");}
            File.WriteAllText(Path.Combine(Folder,"capture.json"),JsonConvert.SerializeObject(new{result=error==null?"passed":"failed",width=Width,height=Height,audio_sample_rate=AudioSettings.outputSampleRate,frames,chapters,tutorial_completed=menuStage>=0,normal_menu_completed=menuStage==10,error=error?.ToString(),capture="Unity production rendering with scripted interactions; not headset footage"},Formatting.Indented));
            preferences?.Dispose();if(target!=null){target.Release();UnityEngine.Object.DestroyImmediate(target);}if(pixels!=null)UnityEngine.Object.DestroyImmediate(pixels);
            if(error!=null)Debug.LogException(error);EditorApplication.Exit(error==null?0:1);
        }
    }
}
#endif
