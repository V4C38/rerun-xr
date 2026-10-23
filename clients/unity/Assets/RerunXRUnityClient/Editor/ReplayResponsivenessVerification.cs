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
        static Task opening;
        static long target;
        static double started,deadline;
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
        static void Update()
        {
            if(!SessionState.GetBool(Active,false)||!EditorApplication.isPlaying)return;
            try{
                if(DateTime.UtcNow.Ticks>long.Parse(SessionState.GetString(Active+".deadline","0")))throw new TimeoutException("Responsiveness verification deadline");
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p==null||p.Timeline==null)return;
                if(opening!=null){if(!opening.IsCompleted)return;opening.GetAwaiter().GetResult();opening=null;}
                Require(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"");
                if(stage==0){opening=p.OpenLocalPackageAsync(Environment.GetEnvironmentVariable("RERUN_XR_TEST_PACKAGE"),CancellationToken.None,true);stage=1;return;}
                File.WriteAllText(Path.Combine(Output,"progress.json"),JsonConvert.SerializeObject(new{stage,p.Ready,p.Loading,p.Status,p.PresentationError,local=p.Session?.LocalReplayDiagnostics}));
                if(!p.Ready||p.Loading||p.motion.Opacity<.99f||++stable<4)return;
                if(stage==1){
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
                    File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="passed",checks=new[]{"real pointer router","immediate requested cursor","stationary hold dedup","exact click presentation","viewport does not seek","exact final drag release","bounded dispatch"},seconds=EditorApplication.timeSinceStartup-started,hardware_verified=false},Formatting.Indented));
                    SessionState.SetBool(Active,false);ReplayTrace.Enable(false);EditorApplication.Exit(0);
                }
            }catch(Exception error){File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="failed",stage,error=error.ToString()},Formatting.Indented));SessionState.SetBool(Active,false);Debug.LogException(error);EditorApplication.Exit(1);}
        }
    }
}
