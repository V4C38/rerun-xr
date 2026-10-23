using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    [InitializeOnLoad]
    public static class LocalBarVerification
    {
        const string Active="rerunxr.local.bars.verify",Deadline="rerunxr.local.bars.deadline";
        static int stage,stable,queriedVertices;static Task request;static uint view;static long cursor,scene,presented;static double[] desired;static bool initialLegend;
        static bool Host=>Environment.GetEnvironmentVariable("RERUN_XR_TEST_SWITCH")=="1";
        static string Control=>Environment.GetEnvironmentVariable("RERUN_XR_TEST_CONTROL_DIR");
        static async Task ConfigureHost(WorkspacePresenter p){await p.Session.SetViewsAsync(p.Session.Layout.Views.Keys,CancellationToken.None);await p.Session.SetPlayingAsync(false,CancellationToken.None);p.ConnectionWizard.gameObject.SetActive(false);}
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"local-bars");
        static LocalBarVerification(){EditorApplication.update+=Update;}
        public static void Run(){Directory.CreateDirectory(Output);EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();p.endpoint="ws://127.0.0.1:1/ws";p.token="";SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(5).Ticks.ToString());EditorApplication.isPlaying=true;}
        static void Require(bool ok,string why){if(!ok)throw new InvalidOperationException(why);}
        static void Press(BarChartPanelRenderer panel,int control){var ray=new Ray(panel.transform.TransformPoint(new Vector3(-338+control*76+30,182,-500)),panel.transform.forward);panel.Pointer(ray,true,true);panel.Release();}
        static void Update()
        {
            if(!SessionState.GetBool(Active,false)||!EditorApplication.isPlaying)return;
            try{
                if(DateTime.UtcNow.Ticks>long.Parse(SessionState.GetString(Deadline,"0")))throw new TimeoutException("Local bar gate deadline");
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p==null||p.points?.Residency==null)return;
                if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
                Require(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"");
                if(p.ConnectionFailure!=null)throw new InvalidOperationException("Bar host failed",p.ConnectionFailure);
                if(stage==0&&Host){File.WriteAllText(Path.Combine(Control,"host-start.request"),"");stage=100;return;}
                if(stage==100){if(!File.Exists(Path.Combine(Control,"host-ready")))return;p.endpoint=Environment.GetEnvironmentVariable("RERUN_XR_TEST_HOST_URL");p.token=Environment.GetEnvironmentVariable("RERUN_XR_TEST_HOST_TOKEN");p.Connect();stage=101;return;}
                if(stage==101){if(!p.Ready||p.Session?.Layout==null)return;request=ConfigureHost(p);stage=1;return;}
                if(stage==0){request=p.OpenLocalPackageAsync(Environment.GetEnvironmentVariable("RERUN_XR_TEST_PACKAGE"),CancellationToken.None,true);stage=1;return;}
                File.WriteAllText(Path.Combine(Output,"progress.json"),JsonConvert.SerializeObject(new{stage,p.Ready,p.Loading,p.Status,panels=p.BarPanels.Select(b=>new{b.ViewId,b.Interactive,range=b.XRange,vertices=b.TraceVertexCount,sources=b.Data?.Charts.Select(c=>c.SourceValueCount)})}));
                if(!p.Ready||p.Loading||!p.BarPanels.Any())return;
                var panel=stage==1?p.BarPanels.First(b=>b.Data.Charts.Any(c=>c.SourceValueCount>1024)):p.BarPanels.First(b=>b.ViewId==view);
                Require((p.Session.Hello!=null)==Host,"Bar source handshake differs from its mode");
                if(stage==1){
                    if(!panel.Interactive||++stable<6)return;
                    view=panel.ViewId;cursor=p.Session.Timeline.Current.t;scene=p.Session.SceneRevision;presented=p.Session.PresentedRevision;initialLegend=panel.LegendVisible;
                    Press(panel,2);Press(panel,2);desired=panel.XRange;Press(panel,5);stage=2;stable=0;return;
                }
                if(stage==2){
                    if(Host){if(panel.Data.ViewX==null||!panel.Data.ViewX.SequenceEqual(desired)||panel.Data.Legend==initialLegend)return;}
                    else{var frame=p.Session.GetLocalBarFrame(view);if(frame==null||frame["x_range"]?.Type!=JTokenType.Array||!((JArray)frame["x_range"]).Values<double>().SequenceEqual(desired)||(bool)frame["legend"]==initialLegend)return;}
                    Require(p.Session.Timeline.Current.t==cursor&&(Host||p.Session.SceneRevision==scene&&p.Session.PresentedRevision==presented),"Bar query changed recording state");
                    if(panel.TraceVertexCount<80||++stable<6)return;
                    Require(panel.Data.Charts.Any(c=>c.Bars.Any(b=>b.Width!=0&&b.Value!=0)),"Queried bars have no drawable source geometry");
                    Require(panel.XRange.SequenceEqual(desired)&&panel.LegendVisible!=initialLegend,"Bar renderer did not publish queried controls");
                    queriedVertices=panel.TraceVertexCount;Go2ReplayVerification.Capture(p,Path.Combine(Output,"queried-bars.png"));
                    request=p.Session.SeekAsync(p.Session.ActiveTimeline.name,p.Session.ActiveTimeline.Bounds.End,CancellationToken.None,false);stage=3;stable=0;return;
                }
                if(stage==3){
                    if(p.Session.PresentedRevision!=p.Session.SceneRevision||!panel.Data.Charts.Any(c=>c.SourceValueCount==3)||++stable<6)return;
                    Require(panel.XRange.SequenceEqual(desired),"Source seek discarded desired bar viewport");
                    scene=p.Session.SceneRevision;presented=p.Session.PresentedRevision;cursor=p.Session.Timeline.Current.t;Press(panel,0);stage=4;stable=0;return;
                }
                if(stage==4){
                    if(Host){if(panel.Data.ViewX!=null||panel.Data.ViewY!=null)return;}else{var frame=p.Session.GetLocalBarFrame(view);if(frame==null||frame["x_range"]?.Type!=JTokenType.Null||p.Session.GetLocalBarQueryStatus(view).Pending)return;}
                    if(++stable<6)return;
                    Require((Host||p.Session.SceneRevision==scene&&p.Session.PresentedRevision==presented)&&p.Session.Timeline.Current.t==cursor,"Fit changed recording state");
                    Require(panel.XRange.SequenceEqual(new[]{panel.Data.Charts.Min(c=>c.XRange[0]),panel.Data.Charts.Max(c=>c.XRange[1])}),"Fit did not restore source bounds");
                    Require(panel.TraceVertexCount>44,"Fitted source bars were not drawn");Go2ReplayVerification.Capture(p,Path.Combine(Output,"fitted-bars.png"));
                    File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{passed=true,mode=Host?"host":"local",source="SDK bar source corpus",package_identity=p.LocalPackageIdentity,real_pointer_controls=true,composed_zoom=true,legend=true,drawn_vertices=queriedVertices,fitted_vertices=panel.TraceVertexCount,fit=true,independent_query=!Host,seek_refresh=true,hardware_verified=false},Formatting.Indented));SessionState.SetBool(Active,false);EditorApplication.Exit(0);
                }
            }catch(Exception error){File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{passed=false,stage,error=error.ToString()},Formatting.Indented));SessionState.SetBool(Active,false);Debug.LogException(error);EditorApplication.Exit(1);}
        }
    }
}
