using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    [InitializeOnLoad]
    public static class ReplayResponsivenessVerification
    {
        const string Active="rerunxr.responsiveness.verify";
        static int stage,stable;
        static bool qualitySelected;
        static Task opening;
        static long target,stepCursor;
        static double started,deadline;
        static bool Host=>Environment.GetEnvironmentVariable("RERUN_XR_TEST_SWITCH")=="1";
        static string Control=>Environment.GetEnvironmentVariable("RERUN_XR_TEST_CONTROL_DIR");
        static string Output=>Environment.GetEnvironmentVariable("RERUN_XR_RESPONSIVENESS_OUTPUT");
        static ReplayResponsivenessVerification(){EditorApplication.update+=Update;}
        public static void Run()
        {
            Directory.CreateDirectory(Output);
            EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            var presenter=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();
            presenter.token="";presenter.endpoint="ws://127.0.0.1:1/ws";
            SessionState.SetBool(Active,true);SessionState.SetString(Active+".deadline",DateTime.UtcNow.AddMinutes(5).Ticks.ToString());
            EditorApplication.isPlaying=true;
        }
        static void Require(bool ok,string why){if(!ok)throw new InvalidOperationException(why);}
        static Ray Rail(WorkspacePresenter p,float fraction)=>p.Timeline.RayAt(new Vector2(TimelinePanel.RailRect.x+TimelinePanel.RailRect.width*fraction,TimelinePanel.RailRect.center.y));
        static void Gesture(WorkspacePresenter p,float first,float last)
        {
            var input=p.GetComponent<TimelinePointerInput>();
            input.SubmitRay(Rail(p,first),false);input.SubmitRay(Rail(p,first),true);
            for(int i=0;i<60;i++)input.SubmitRay(Rail(p,first),true);
            if(last!=first)input.SubmitRay(Rail(p,last),true);
            input.SubmitRay(Rail(p,last),false);
        }
        static async Task ConfigureHost(WorkspacePresenter p)
        {
            await p.Session.SetViewsAsync(p.Session.Layout.Views.Keys,CancellationToken.None);
            await p.Session.SetPlayingAsync(false,CancellationToken.None);
            await p.Session.SetClassRatesAsync(new System.Collections.Generic.Dictionary<string,int>{{"points",9}},CancellationToken.None);
            // This fixture connects directly to its owned loopback host, bypassing the wizard's success callback.
            p.ConnectionWizard.gameObject.SetActive(false);
        }
        static void Update()
        {
            if(!SessionState.GetBool(Active,false)||!EditorApplication.isPlaying)return;
            try{
                if(DateTime.UtcNow.Ticks>long.Parse(SessionState.GetString(Active+".deadline","0")))throw new TimeoutException("Responsiveness verification deadline");
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p==null||p.Timeline==null)return;
                if(opening!=null){if(!opening.IsCompleted)return;opening.GetAwaiter().GetResult();opening=null;}
                Require(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"");
                if(p.ConnectionFailure!=null)throw new InvalidOperationException("Host verification failed",p.ConnectionFailure);
                if(stage==0&&Host){File.WriteAllText(Path.Combine(Control,"host-start.request"),"");stage=100;return;}
                if(stage==100){
                    if(!File.Exists(Path.Combine(Control,"host-ready")))return;
                    p.endpoint=Environment.GetEnvironmentVariable("RERUN_XR_TEST_HOST_URL");p.token=Environment.GetEnvironmentVariable("RERUN_XR_TEST_HOST_TOKEN");p.Connect();stage=101;return;
                }
                if(stage==101){
                    if(!p.Ready||p.Session?.Layout==null)return;
                    opening=ConfigureHost(p);stage=1;return;
                }
                if(stage==0){opening=p.OpenLocalPackageAsync(Environment.GetEnvironmentVariable("RERUN_XR_TEST_PACKAGE"),CancellationToken.None,true);stage=1;return;}
                File.WriteAllText(Path.Combine(Output,"progress.json"),JsonConvert.SerializeObject(new{stage,p.Ready,p.Loading,p.Status,p.PresentationError,local=p.Session?.LocalReplayDiagnostics}));
                if(!p.Ready||p.Loading||p.motion.Opacity<.99f||++stable<4)return;
                if(stage==1){
                    Require(p.Session.SupportsDynamicQuality==Host,"Source quality capability differs");
                    if(Host&&(!p.Session.Scene.ClassRates.TryGetValue("points",out var cap)||cap!=9))return;
                    if(!Host){
                        if(!qualitySelected){var entity=p.Session.Scene.Representations.First(e=>e.rate!=null&&e.density!=null);p.SetSelection(entity.Key);qualitySelected=true;return;}
                        if(!p.WorkspacePanels.GetComponentsInChildren<UnityEngine.UI.Text>().Any(t=>t.text=="Fixed prepared quality"))return;
                        long generation=p.Session.QueryGeneration,revision=p.Session.SceneRevision;p.ChangeSelectedClassRate(1);
                        Require(p.Session.QueryGeneration==generation&&p.Session.SceneRevision==revision,"Local fixed quality changed source state");
                        Require(p.WorkspacePanels.GetComponentsInChildren<UnityEngine.UI.Text>().Any(t=>t.text=="Fixed prepared quality"),"Local fixed quality explanation missing");
                    }
                    ReplayTrace.Enable(true);target=p.NavigationBounds.AtFraction(.25);started=EditorApplication.timeSinceStartup;
                    Gesture(p,.25f,.25f);
                    Require(p.RequestedCursor.HasValue,"Pointer did not acknowledge target; routed kind="+p.GetComponent<TimelinePointerInput>().LastTargetKind+", interactive="+p.Timeline.Interactive);
                    Require(Math.Abs((decimal)p.RequestedCursor.Value-target)<=((decimal)p.NavigationBounds.End-p.NavigationBounds.Start)/100000,"Pointer fraction mapping exceeded UI precision");target=p.RequestedCursor.Value;p.Timeline.Refresh();
                    Require(ReplayTrace.Snapshot().Count(e=>e.Stage==ReplayStage.Input)==1,"Stationary hold repeated logical seeks");stage=2;stable=0;return;
                }
                if(stage==2){
                    if(p.Session.Scene.Cursor!=target||p.RequestedCursor.HasValue)return;
                    Require(ReplayTrace.Snapshot().Count(e=>e.Stage==ReplayStage.Dispatch)==1,"Click was duplicated or lost");
                    var old=p.NavigationBounds;long query=p.Session.QueryGeneration;
                    p.NavigateTimeline(TimelinePanel.Control.ZoomIn);Require(p.NavigationBounds.End-p.NavigationBounds.Start<=((decimal)old.End-old.Start)/2+1,"Zoom did not narrow timeline");
                    p.NavigateTimeline(TimelinePanel.Control.PanRight);p.NavigateTimeline(TimelinePanel.Control.FitActivity);p.NavigateTimeline(TimelinePanel.Control.FullRange);
                    Require(p.Session.QueryGeneration==query&&p.NavigationBounds.Start==old.Start&&p.NavigationBounds.End==old.End,"Viewport navigation issued replay commands or lost full range");
                    ReplayTrace.Enable(true);target=p.NavigationBounds.AtFraction((double).8f);Gesture(p,.2f,.8f);
                    Require(p.RequestedCursor.HasValue,"Final drag target was not acknowledged");target=p.RequestedCursor.Value;stage=3;stable=0;return;
                }
                if(stage==3){
                    if(p.Session.Scene.Cursor!=target||p.RequestedCursor.HasValue)return;
                    Require(ReplayTrace.Snapshot().Count(e=>e.Stage==ReplayStage.Dispatch)==1,"Coalesced release queued obsolete targets");
                    Gesture(p,.1f,.1f);Require(p.TimelineSeekPending,"Play-during-seek target missing");
                    p.TogglePlayback();Require(p.TimelinePlayingIntent,"Play intent lost during pending seek");stage=4;stable=0;return;
                }
                if(stage==4){
                    if(p.TimelineSeekPending||p.Session.Timeline.Current.mode!="playing")return;
                    Gesture(p,.2f,.2f);Require(p.TimelinePlayingIntent,"Seek discarded pre-gesture playing intent");stage=5;stable=0;return;
                }
                if(stage==5){
                    if(p.TimelineSeekPending||p.Session.Timeline.Current.mode!="playing")return;
                    Gesture(p,.3f,.3f);p.TogglePlayback();Require(!p.TimelinePlayingIntent,"Pause during pending seek lost");stage=6;stable=0;return;
                }
                if(stage==6){
                    if(p.TimelineSeekPending||p.Session.Timeline.Current.mode!="paused")return;
                    stepCursor=p.Session.Timeline.Current.t;Gesture(p,.4f,.4f);p.TogglePlayback();p.Scrub(1);
                    Require(!p.TimelineSeekPending&&!p.TimelinePlayingIntent,"Source step retained pending seek/play intent");stage=7;stable=0;return;
                }
                if(stage==7){
                    if(p.Session.Scene.Cursor<=stepCursor||p.Session.Timeline.Current.mode!="paused")return;
                    p.TogglePlayback();stage=8;stable=0;return;
                }
                if(stage==8){
                    if(p.Session.Timeline.Current.mode!="playing")return;
                    p.NextTimeline();Require(!p.TimelinePlayingIntent,"Timeline switch inherited playing gesture intent");stage=9;stable=0;return;
                }
                if(stage==9){
                    if(p.TimelineSeekPending||p.Session.Timeline.Current.mode!="paused"||p.Session.Timeline.Current.t!=p.Session.ActiveTimeline.Bounds.Start)return;
                    File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="passed",mode=Host?"host":"local",checks=new[]{"real pointer router","immediate requested cursor","stationary hold dedup","exact click presentation","viewport does not seek","exact final drag release","bounded dispatch","source quality capability and controls","play during pending seek","preserve playing gesture intent","pause during pending seek","source step cancels pending seek and resume","timeline switch starts paused at range minimum"},seconds=EditorApplication.timeSinceStartup-started,hardware_verified=false},Formatting.Indented));
                    SessionState.SetBool(Active,false);ReplayTrace.Enable(false);EditorApplication.Exit(0);
                }
            }catch(Exception error){File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="failed",stage,error=error.ToString()},Formatting.Indented));SessionState.SetBool(Active,false);Debug.LogException(error);EditorApplication.Exit(1);}
        }
    }
}
