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
        static PreferenceVerificationScope preferences;
        static RenderTexture target;static Texture2D pixels;
        static double start,nextFrame,entered;static int index,menuStage=-1;
        static bool initialized,dragging,dragReleased;static Ray dragRay;
        static TutorialStep observed=(TutorialStep)(-1);
        static string Folder=>Environment.GetEnvironmentVariable("RERUN_XR_REVIEW_CAPTURE");
        static ReviewWalkthroughCapture(){if(SessionState.GetBool(Key,false))preferences=new PreferenceVerificationScope();EditorApplication.update+=Update;}
        public static void Run()
        {
            if(string.IsNullOrEmpty(Folder))throw new InvalidOperationException("RERUN_XR_REVIEW_CAPTURE is required");
            Directory.CreateDirectory(Folder);Directory.CreateDirectory(Path.Combine(Folder,"frames"));
            Environment.SetEnvironmentVariable("RERUN_XR_VERIFY_ONBOARDING","1");
            Environment.SetEnvironmentVariable("RERUN_XR_TOKEN",null);Environment.SetEnvironmentVariable("RERUN_XR_CONNECT_CODE",null);
            preferences=new PreferenceVerificationScope();EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            var owner=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();owner.token="";owner.endpoint="ws://127.0.0.1:1/ws";
            SessionState.SetBool(Key,true);SessionState.SetString(Key+"deadline",DateTime.UtcNow.AddMinutes(4).Ticks.ToString());EditorApplication.isPlaying=true;
        }
        static void Click(WorkspacePresenter p,Transform frame,Rect bounds)
        {
            Vector3 point=frame.TransformPoint(bounds.center);var ray=new Ray(point-frame.forward*.2f,frame.forward);
            var input=p.GetComponent<TimelinePointerInput>();input.SubmitRay(ray,false);input.SubmitRay(ray,true);input.SubmitRay(ray,false);
        }
        static void Target(WorkspacePresenter p){if(!p.Onboarding.TryCurrentTarget(out var frame,out var bounds))throw new InvalidOperationException("Missing review target: "+p.Onboarding.Step);Click(p,frame,bounds);}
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
        static void Chapter(string title){chapters.Add(new{title,seconds=EditorApplication.timeSinceStartup-start,frame=index});}
        static void Record(WorkspacePresenter p,double now)
        {
            if(now<nextFrame)return;nextFrame=now+.05;
            var camera=p.view;var previous=camera.targetTexture;var active=RenderTexture.active;
            try{Canvas.ForceUpdateCanvases();camera.targetTexture=target;camera.Render();RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,Width,Height),0,0);pixels.Apply();
                var name=index.ToString("D6")+".jpg";File.WriteAllBytes(Path.Combine(Folder,"frames",name),pixels.EncodeToJPG(92));frames.Add(new{file=name,seconds=now-start,chapter=menuStage>=0?"Main menu":observed==TutorialStep.Boot?"Startup":"Tutorial",step=observed.ToString(),menu_page=p.ConnectionWizard.Page,menu_stage=menuStage});index++;
            }finally{camera.targetTexture=previous;RenderTexture.active=active;}
        }
        static void Update()
        {
            if(!SessionState.GetBool(Key,false)||!EditorApplication.isPlaying)return;
            try{
                double now=EditorApplication.timeSinceStartup;if(DateTime.UtcNow.Ticks>long.Parse(SessionState.GetString(Key+"deadline","0")))throw new TimeoutException("Review walkthrough timed out");
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p?.Onboarding==null)return;
                if(!initialized){
                    p.GetComponent<TimelinePointerInput>().enabled=false;foreach(var b in p.view.GetComponents<Behaviour>())if(b.GetType().Name.Contains("TrackedPoseDriver"))b.enabled=false;
                    p.view.transform.SetPositionAndRotation(new Vector3(0,1.3f,-2),Quaternion.identity);p.view.fieldOfView=64;p.view.aspect=Width/(float)Height;p.view.stereoTargetEye=StereoTargetEyeMask.None;p.Onboarding.SendMessage("PlaceAnchor");p.Onboarding.RestartForLaunch();p.GetComponentInChildren<StartupArtwork>(true)?.Boot(0);
                    target=new RenderTexture(Width,Height,24);target.Create();pixels=new Texture2D(Width,Height,TextureFormat.RGB24,false);start=now;initialized=true;Chapter("Startup / launch screen");return;
                }
                var tour=p.Onboarding;
                if(tour.Step!=observed){observed=tour.Step;entered=now;if(observed==TutorialStep.Welcome)Chapter("Tutorial flow");}
                float age=(float)(now-entered);
                if(menuStage<0){
                    Vector3? look=null;
                    if(observed==TutorialStep.Move)look=p.MapBase.Center+Vector3.up*.10f;
                    else if(observed==TutorialStep.Play||observed==TutorialStep.Camera||observed==TutorialStep.Plot||observed==TutorialStep.Costmap){if(tour.TryCurrentTarget(out var f,out var b))look=f.TransformPoint(b.center);}
                    var rotation=look.HasValue?Quaternion.LookRotation(look.Value-p.view.transform.position,Vector3.up):Quaternion.identity;
                    p.view.transform.rotation=Quaternion.Slerp(p.view.transform.rotation,rotation,1-Mathf.Exp(-Time.unscaledDeltaTime*4));
                }else p.view.transform.rotation=Quaternion.Slerp(p.view.transform.rotation,Quaternion.identity,1-Mathf.Exp(-Time.unscaledDeltaTime*4));
                Record(p,now);
                if(menuStage>=0){NormalMenu(p,now);return;}
                switch(observed){
                    case TutorialStep.Welcome:if(age>2&&p.ConnectionWizard.Interactive)Target(p);break;
                    case TutorialStep.Introduction:if(tour.StepSeconds>5)Target(p);break;
                    case TutorialStep.Go2:if(age>2&&p.ConnectionWizard.Interactive)Target(p);break;
                    case TutorialStep.Move:
                        if(age<1.5f)break;
                        var input=p.GetComponent<TimelinePointerInput>();
                        if(!dragging&&!dragReleased){dragRay=new Ray(p.view.transform.position,(p.MapBase.Center-p.view.transform.position).normalized);input.SubmitRay(dragRay,false);input.SubmitRay(dragRay,true);dragging=true;}
                        if(dragging){var ray=dragRay;ray.origin+=Vector3.right*(.10f*Mathf.Clamp01((age-1.5f)/.8f));bool held=age<2.3f;input.SubmitRay(ray,held);if(!held){dragging=false;dragReleased=true;}}break;
                    case TutorialStep.Play:if(age>1.5f&&p.Timeline.Interactive)Target(p);break;
                    case TutorialStep.Costmap:if(age>2)Target(p);break;
                    case TutorialStep.Wrist:if(age>1.8f)Target(p);break;
                    case TutorialStep.Finish:if(age>1.8f&&p.ConnectionWizard.Interactive)Target(p);break;
                    case TutorialStep.Done:
                        if(tour.Closing)break;
                        if(!p.Ready)throw new InvalidOperationException("Tutorial ended before the replay was ready: "+p.ConnectionWizard.Message);
                        Chapter("Main menu outside tutorial");menuStage=0;entered=now;p.view.transform.rotation=Quaternion.identity;p.ShowMainMenu();break;
                }
            }catch(Exception error){Finish(error);}
        }
        static void NormalMenu(WorkspacePresenter p,double now)
        {
            if(now-entered<2.8)return;bool advance=false;
            switch(menuStage){
                case 0:advance=Control(p,"carousel-right");break;
                case 1:advance=Control(p,"carousel-left");break;
                case 2:advance=Control(p,"local-library")&&p.ConnectionWizard.Page=="local-library";break;
                case 3:advance=Back(p);break;
                case 4:advance=Control(p,"connect-rerun")&&p.ConnectionWizard.Page=="connect";break;
                case 5:advance=Back(p);break;
                case 6:advance=Control(p,"preferences")&&p.ConnectionWizard.Page=="settings";break;
                case 7:advance=Back(p);break;
                case 8:Finish(null);return;
            }
            if(advance){menuStage++;entered=now;}
        }
        static void Finish(Exception error)
        {
            SessionState.SetBool(Key,false);
            File.WriteAllText(Path.Combine(Folder,"capture.json"),JsonConvert.SerializeObject(new{result=error==null?"passed":"failed",width=Width,height=Height,frames,chapters,tutorial_completed=menuStage>=0,normal_menu_completed=menuStage==8,error=error?.ToString(),capture="Unity production rendering with scripted interactions; not headset footage"},Formatting.Indented));
            preferences?.Dispose();if(target!=null){target.Release();UnityEngine.Object.DestroyImmediate(target);}if(pixels!=null)UnityEngine.Object.DestroyImmediate(pixels);
            if(error!=null)Debug.LogException(error);EditorApplication.Exit(error==null?0:1);
        }
    }
}
#endif
