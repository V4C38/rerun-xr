using System;
using System.IO;
using System.Linq;
using System.Reflection;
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
    public static class LocalPlotVerification
    {
        const string Active="rerunxr.local.plots.verify",Deadline="rerunxr.local.plots.deadline";
        static int stage,stable;static Task request;static uint view;static long cursor,scene,presented,start,end;
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"local-plots");
        static LocalPlotVerification(){EditorApplication.update+=Update;}
        public static void Run()
        {
            Environment.SetEnvironmentVariable("RERUN_XR_TOKEN",null);Environment.SetEnvironmentVariable("RERUN_XR_CONNECT_CODE",null);
            EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();p.token="";p.endpoint="ws://127.0.0.1:1/ws";
            Directory.CreateDirectory(Output);SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(5).Ticks.ToString());EditorApplication.isPlaying=true;
        }
        static void Require(bool value,string message){if(!value)throw new InvalidOperationException("Local plot verification: "+message);}
        static void Update()
        {
            if(!SessionState.GetBool(Active,false))return;
            try
            {
                Require(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0")),"deadline stage "+stage);
                if(!EditorApplication.isPlaying)return;var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();
                if(p?.points?.Residency==null)return;
                if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
                Require(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation error");
                if(stage==0){request=p.OpenLocalPackageAsync(Environment.GetEnvironmentVariable("RERUN_XR_TEST_PACKAGE"),CancellationToken.None,true);stage=1;return;}
                if(!p.Ready||p.Loading||!p.PlotPanels.Any())return;
                var panel=p.PlotPanels.First();
                if(stage==1)
                {
                    if(!panel.Interactive||++stable<8)return;
                    cursor=p.Session.Timeline.Current.t;scene=p.Session.SceneRevision;presented=p.Session.PresentedRevision;view=panel.ViewId;
                    Require(panel.DeferredWindowCommit,"local plot controls are not transactional");
                    long oldStart=panel.Window.Start,oldEnd=panel.Window.End;
                    var expected=new PlotWindow(oldStart,oldEnd);expected.Zoom(.5);expected.Zoom(.5);start=expected.Start;end=expected.End;
                    // Two actual zoom presses compose against desired state while retaining the committed frame.
                    var ray=new Ray(panel.transform.TransformPoint(new Vector3(SeriesPanelRenderer.NavigationRect(2).center.x,SeriesPanelRenderer.NavigationRect(2).center.y,-500)),panel.transform.forward);
                    panel.Pointer(ray,true,true);panel.Release();panel.Pointer(ray,true,true);panel.Release();
                    Require(panel.Window.Start==oldStart&&panel.Window.End==oldEnd,"plot controls published an unqueried window");
                    stage=2;stable=0;return;
                }
                if(stage==2)
                {
                    var frame=p.Session.GetLocalPlotFrame(view);if(frame==null||frame.Start!=start||frame.End!=end)return;
                    Require(p.Session.Timeline.Current.t==cursor&&p.Session.SceneRevision==scene&&p.Session.PresentedRevision==presented,"plot query changed the presented geometry cursor");
                    Require(panel.Window.Start==start&&panel.Window.End==end,"production plot renderer retained an old window");
                    var tile=(SeriesTile)typeof(SeriesPanelRenderer).GetField("tile",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(panel);
                    Require(tile.Header.BlobId==frame.ToTile().Header.BlobId&&panel.SampleCount>0&&panel.TraceVertexCount>0&&panel.AllTracesPopulated,"renderer did not display the queried source data");
                    if(++stable<8)return;
                    Go2ReplayVerification.Capture(p,Path.Combine(Output,"queried-plots.png"));
                    request=p.Session.SeekAsync(p.Session.ActiveTimeline.name,p.Session.ActiveTimeline.Bounds.End,CancellationToken.None,false);stage=3;stable=0;return;
                }
                if(stage==3)
                {
                    if(p.Session.PresentedRevision!=p.Session.SceneRevision||p.Session.Timeline.Current.t!=p.Session.ActiveTimeline.Bounds.End||++stable<8)return;
                    Require(panel.Window.Start==start&&panel.Window.End==end&&p.Session.GetLocalPlotFrame(view)!=null,"geometry seek discarded the independent plot window");
                    File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{passed=true,source="SDK-generated rich panel corpus",package_identity=p.LocalPackageIdentity,query_window=new[]{start.ToString(),end.ToString()},independent_plot_publication=true,geometry_cursor_unchanged_by_query=true,plot_window_survives_seek=true,drawn_vertices=panel.TraceVertexCount,hardware_verified=false},Formatting.Indented));
                    SessionState.SetBool(Active,false);EditorApplication.Exit(0);
                }
            }
            catch(Exception error){Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"failure.txt"),error.ToString());SessionState.SetBool(Active,false);Debug.LogException(error);EditorApplication.Exit(1);}
        }
    }
}
