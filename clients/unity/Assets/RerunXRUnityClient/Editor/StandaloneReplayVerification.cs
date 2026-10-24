using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    [InitializeOnLoad]
    public static class StandaloneReplayVerification
    {
        const string Active = "rerunxr.standalone.verify", Deadline = "rerunxr.standalone.deadline";
        static int stage, stable;
        static bool hostConfigured;
        static Task request;
        static ulong[] firstIds;
        static long first, last;
        static string localIdentity;
        static string Control => Environment.GetEnvironmentVariable("RERUN_XR_TEST_CONTROL_DIR");
        static bool Switches => Environment.GetEnvironmentVariable("RERUN_XR_TEST_SWITCH") == "1";
        static double playStarted, diagnosticAt;
        static string Output => Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"), "standalone-unity");
        static StandaloneReplayVerification() { EditorApplication.update += Update; }
        public static void Run()
        {
            var package = Environment.GetEnvironmentVariable("RERUN_XR_TEST_PACKAGE");
            if (string.IsNullOrEmpty(package) || !File.Exists(Path.Combine(package,"manifest.json"))) throw new InvalidOperationException("Explicit prepared package required");
            Environment.SetEnvironmentVariable("RERUN_XR_TOKEN", null);
            Environment.SetEnvironmentVariable("RERUN_XR_CONNECT_CODE", null);
            EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            var presenter = UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();
            presenter.token = ""; presenter.endpoint = "ws://127.0.0.1:1/ws";
            Directory.CreateDirectory(Output);
            File.WriteAllText(Path.Combine(Output,"verification.json"),"{\"result\":\"running\",\"hardware_verified\":false}");
            SessionState.SetBool(Active,true); SessionState.SetString(Deadline, DateTime.UtcNow.AddMinutes(10).Ticks.ToString());
            EditorApplication.isPlaying = true;
        }
        static void Require(bool value, string message) { if(!value)throw new InvalidOperationException("Standalone replay: "+message); }
        static bool Settled(WorkspacePresenter p) => p.Ready && !p.Loading && p.motion.ContentReady && p.Session.PresentedRevision == p.Session.SceneRevision && p.motion.Opacity > .99f;
        static ulong[] Ids(WorkspacePresenter p) => p.Session.Scene.Representations.SelectMany(e=>e.blob_ids.Concat(e.resource_blob_ids)).Distinct().OrderBy(id=>id).ToArray();
        static void Verify(WorkspacePresenter p)
        {
            Require(p.Session.IsLocal && p.Session.Hello == null,"local source fabricated a host handshake");
            Require(p.Session.LocalPresentationCoversCursor,"presented epoch does not cover the playback cursor: "+p.Session.LocalReplayDiagnostics);
            var transport = typeof(RerunXRSession).GetField("hostTransport",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(p.Session);
            Require(transport.GetType().GetField("socket",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(transport)==null,"local source created network transport");
            var reps = p.Session.Scene.Representations;
            var camera = reps.Single(e=>e.kind=="image"&&e.view_id==0&&(string)e.Parameters["entity_path"]=="/world/color_image");
            Require(p.images.PlaneVisible(camera),"calibrated camera plane missing");
            Require(BinaryHeader.Read(p.Session.Blobs.Get(camera.blob_ids[0])).EntityIndex==0,"image asset ownership was not canonical");
            var costmap = reps.Single(e=>e.kind=="mesh"&&(string)e.Parameters["entity_path"]=="/world/global_costmap");
            Require(costmap.resource_blob_ids.Length==1 && p.images.Get(costmap.resource_blob_ids[0])!=null,"costmap texture missing");
            Require(p.points.Residency.PointResidentCount>0 && p.instances.Visible.Count>0,"points or recorded coordinate arrows missing");
            Require(reps.Where(e=>e.kind=="series").SelectMany(e=>e.blob_ids).Select(id=>new SeriesTile(p.Session.Blobs.Get(id))).Sum(tile=>tile.Series.Length)==4,"four source scalar channels missing");
            Require(p.Session.Blobs.Bytes<=256L*1024*1024&&p.images.StagingBytes<=16L*1024*1024&&p.images.ResidentPixels<=16777216,"resource admission exceeded");
        }
        static void Finish(WorkspacePresenter p,bool switches)
        {
            File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="passed",package_identity=localIdentity,interval=new[]{first.ToString(),last.ToString()},offline_no_host_dependency=true,local_host_handshake=false,canonical_images=true,camera_plane=true,costmap_texture=true,scalar_channels=4,reverse_seek=true,app_pause_resume=true,missed_lookahead_recovered=true,coherent_revisions=true,source_switches=switches?new[]{"local","host","local","host"}:new[]{"local"},hardware_verified=false},Formatting.Indented));
            SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_STANDALONE_PASS");EditorApplication.Exit(0);
        }
        static async Task ExerciseLocalLifecycle(WorkspacePresenter p)
        {
            await p.Session.SetPlayingAsync(true,CancellationToken.None);
            p.SendMessage("OnApplicationPause",true);
            long frozen=p.Session.Timeline.Current.t;
            Require(p.Session.LocalSuspended&&p.Session.LocalPlayingIntent,"application pause lost local play intent");
            await Task.Delay(300);
            Require(p.Session.Timeline.Current.t==frozen,"application pause included background elapsed time");
            p.SendMessage("OnApplicationPause",false);
            Require(!p.Session.LocalSuspended,"application resume left local playback suspended");
            await p.Session.SetPlayingAsync(false,CancellationToken.None);
            await p.Session.SeekAsync(p.Session.ActiveTimeline.name,first,CancellationToken.None,false);
            await p.Session.SetPlayingAsync(true,CancellationToken.None);
            // Stall the real presentation thread past the next source boundary before
            // its Update can admit lookahead. Recovery must come from the presenter loop.
            Thread.Sleep(250);
            p.Session.PumpLocalClock();
            Require(p.Session.LocalBuffering,"test did not induce a missed lookahead deadline");
        }
        static async Task ConfigureHost(WorkspacePresenter p)
        {
            await p.Session.SetViewsAsync(p.Session.Layout.Views.Keys,CancellationToken.None);
            await p.Session.SeekAsync("log_time",first,CancellationToken.None,false);
        }
        static void AdvanceSwitch(WorkspacePresenter p)
        {
            if(p.ConnectionFailure!=null && !(stage==7 && p.ConnectionFailure is EndOfStreamException))throw new InvalidOperationException("Switch transport failed",p.ConnectionFailure);
            if(stage==5||stage==9)
            {
                if(!File.Exists(Path.Combine(Control,"host-ready")))return;
                p.endpoint=Environment.GetEnvironmentVariable("RERUN_XR_TEST_HOST_URL");p.token=Environment.GetEnvironmentVariable("RERUN_XR_TEST_HOST_TOKEN");
                p.Connect();hostConfigured=false;stage++;stable=0;return;
            }
            if(stage==7)
            {
                if(!File.Exists(Path.Combine(Control,"host-stopped")))return;
                request=p.OpenLocalPackageAsync(Environment.GetEnvironmentVariable("RERUN_XR_TEST_PACKAGE"),CancellationToken.None,true);stage=8;stable=0;return;
            }
            if((stage==6||stage==10)&&!hostConfigured)
            {
                if(!p.Ready||p.Session?.IsLocal!=false||p.Session.Layout==null)return;
                File.WriteAllText(Path.Combine(Output,"host-initial-state.json"),JsonConvert.SerializeObject(new{timeline=p.Session.Timeline.Current.timeline,cursor=p.Session.Timeline.Current.t,views=p.Session.SubscribedViews,scene=p.Session.Scene.Representations},Formatting.Indented));
                request=ConfigureHost(p);hostConfigured=true;stable=0;return;
            }
            if(!Settled(p)||++stable<8)return;
            if(stage==8)
            {
                Verify(p);Require(firstIds.SequenceEqual(Ids(p)),"host→local retained old source resource identity");
                File.WriteAllText(Path.Combine(Control,"host-start.request"),"");stage=9;return;
            }
            Require(!p.Session.IsLocal&&p.Session.Hello!=null&&p.LocalPackageIdentity==null,"local→host retained a local backend");
            if(p.Session.Timeline.Current.timeline!="log_time"||p.Session.Timeline.Current.t!=first)return;
            var camera=p.Session.Scene.Representations.FirstOrDefault(e=>e.kind=="image"&&e.view_id==0&&(string)e.Parameters["entity_path"]=="/world/color_image");
            Require(camera!=null,"host camera missing after explicit timeline/views; "+string.Join(",",p.Session.Scene.Representations.Select(e=>e.kind+"@"+e.view_id+":"+e.Parameters["entity_path"])));
            Require(p.images.PlaneVisible(camera)&&p.Session.Scene.Representations.Any(e=>e.kind=="mesh"&&(string)e.Parameters["entity_path"]=="/world/global_costmap"),"host did not restore camera/map presentation");
            if(stage==6){Go2ReplayVerification.Capture(p,Path.Combine(Output,"host-between.png"),true);File.WriteAllText(Path.Combine(Control,"host-stop.request"),"");stage=7;return;}
            Require(stage==10,"unexpected switch stage");Finish(p,true);
        }
        static void Update()
        {
            if(!SessionState.GetBool(Active,false))return;
            try
            {
                Require(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0")),"deadline stage "+stage);
                if(!EditorApplication.isPlaying)return;
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();
                if(p==null||p.points?.Residency==null)return;
                if(EditorApplication.timeSinceStartup-diagnosticAt>1){diagnosticAt=EditorApplication.timeSinceStartup;File.WriteAllText(Path.Combine(Output,"progress.json"),JsonConvert.SerializeObject(new{stage,ready=p.Ready,loading=p.Loading,status=p.Status,error=p.PresentationError,connection_failure=p.ConnectionFailure?.ToString(),recovery=p.RecoveryState.ToString(),recovery_status=p.RecoveryStatus,request=request?.Status.ToString(),local=p.Session?.IsLocal,timeline=p.Session?.Timeline.Current.timeline,cursor=p.Session?.Timeline.Current.t,scene_cursor=p.Session?.Scene.Cursor,scene_revision=p.Session?.SceneRevision,presented_revision=p.Session?.PresentedRevision,local_state=p.Session?.LocalReplayDiagnostics},Formatting.Indented));}
                if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
                Require(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation failed");
                if(stage==0){Require(p.ConnectionWizard!=null,"source chooser missing");p.ConnectionWizard.Reopen();Require(p.ConnectionWizard.TryControlRect("local-library",out var localButton),"Open recording action missing");Require(p.ConnectionWizard.TryControlRect("connect-rerun",out var hostButton)&&!localButton.Overlaps(hostButton),"source actions overlap");p.ConnectionWizard.ShowLocalLibrary();Require(p.ConnectionWizard.Page=="local-library","offline library page missing");request=p.OpenLocalPackageAsync(Environment.GetEnvironmentVariable("RERUN_XR_TEST_PACKAGE"),CancellationToken.None,true);stage=1;return;}
                if(stage>=5){AdvanceSwitch(p);return;}
                // Editor callbacks can run between presentation ticks. Sample the local
                // clock's admission deadline before checking its published time facts.
                if(stage==4)p.Session.PumpLocalClock();
                if(stage==4)Require(EditorApplication.timeSinceStartup-playStarted<120,"local playback did not recover from missed lookahead: "+p.Session.LocalReplayDiagnostics);
                if(!Settled(p)||++stable<8)return;
                Verify(p);
                if(stage==1)
                {
                    p.ShowConnectionWizard();p.ConnectionWizard.ShowSettings();
                    Require(p.ConnectionWizard.TryControlRect("return-recording",out var dismiss),"local settings have no return to recording");
                    var hit=p.ConnectionWizard.transform.TransformPoint(new Vector3(dismiss.center.x,dismiss.center.y,0));
                    var ray=new Ray(hit-p.ConnectionWizard.transform.forward*.5f,p.ConnectionWizard.transform.forward);
                    p.ConnectionWizard.Pointer(ray,true,true);p.ConnectionWizard.Pointer(ray,false,false);
                    Require(!p.ConnectionWizard.Interactive&&p.Ready&&p.Session.IsLocal,"return to recording left a connection modal or replaced local playback");
                    first=p.Session.ActiveTimeline.Bounds.Start;last=p.Session.ActiveTimeline.Bounds.End;firstIds=Ids(p);localIdentity=p.LocalPackageIdentity;
                    Go2ReplayVerification.Capture(p,Path.Combine(Output,"local-paused.png"));
                    Go2ReplayVerification.Capture(p,Path.Combine(Output,"local-spatial.png"),true);
                    request=p.Session.SeekAsync(p.Session.ActiveTimeline.name,last,CancellationToken.None,false);stage=2;stable=0;return;
                }
                if(stage==2){Require(p.Session.Timeline.Current.t==last,"forward seek missed original target");request=p.Session.SeekAsync(p.Session.ActiveTimeline.name,first,CancellationToken.None,false);stage=3;stable=0;return;}
                if(stage==3)
                {
                    Require(firstIds.SequenceEqual(Ids(p)),"A→B→A changed resource identity");
                    request=ExerciseLocalLifecycle(p);playStarted=EditorApplication.timeSinceStartup;stage=4;stable=0;return;
                }
                if(stage==4)
                {
                    if(p.Session.Timeline.Current.t!=last||p.Session.Timeline.Current.mode!="paused") {
                        Require(EditorApplication.timeSinceStartup-playStarted<120,"local playback did not pause at interval end: "+p.Session.LocalReplayDiagnostics);return;
                    }
                    Go2ReplayVerification.Capture(p,Path.Combine(Output,"local-playback-end.png"));
                    if(Switches){Directory.CreateDirectory(Control);File.WriteAllText(Path.Combine(Control,"host-start.request"),"");stage=5;stable=0;return;}
                    Finish(p,false);
                }
            }
            catch(Exception error)
            {
                SessionState.SetBool(Active,false);Directory.CreateDirectory(Output);
                File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="failed",stage,error=error.ToString(),hardware_verified=false},Formatting.Indented));
                Debug.LogException(error);EditorApplication.Exit(1);
            }
        }
    }
}
