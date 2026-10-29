using System;
using System.Collections.Generic;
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
    /// <summary>Actual prepared Go2 camera/map/geometry/plots through the production renderer.</summary>
    [InitializeOnLoad]
    public static class ActualGo2ReplayVerification
    {
        const string Active="rerunxr.actual.go2.replay",Deadline="rerunxr.actual.go2.deadline";
        static int stage,stable;static Task work;static long first,last,initialUploads;static double playStarted,diagnosticAt;
        static Vector3 robotStart;static uint robotIndex;static float robotMovement;static bool endRestart;static long restartUploads;static long restartCursor;
        static string[] populatedPaths=Array.Empty<string>(),emptyPaths=Array.Empty<string>();
        static ulong[] initialIds;static string identity;static readonly HashSet<ulong> shownCamera=new HashSet<ulong>();
        static long plotCursor,plotScene,plotEnd;static bool queriedPlots,immediateLookahead;
        static long peakStaging,peakPixels,peakFramed,playCompletedUploads;static double playElapsed,playSampleAt,bufferingSeconds,suspendedSeconds,actualSpeed;static bool menuFlow;
        static string Output=>Environment.GetEnvironmentVariable("RERUN_XR_GO2_OUTPUT")??Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"standalone-unity");
        static string Control=>Environment.GetEnvironmentVariable("RERUN_XR_TEST_CONTROL_DIR");
        static bool Switches=>Environment.GetEnvironmentVariable("RERUN_XR_TEST_SWITCH")=="1";
        static ActualGo2ReplayVerification(){EditorApplication.update+=Update;}
        public static void Run()
        {
            Directory.CreateDirectory(Output);Environment.SetEnvironmentVariable("RERUN_XR_TOKEN",null);Environment.SetEnvironmentVariable("RERUN_XR_CONNECT_CODE",null);
            EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();p.token="";p.endpoint="ws://127.0.0.1:1/ws";
            SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(8).Ticks.ToString());EditorApplication.isPlaying=true;
        }
        static void Need(bool value,string why){if(!value)throw new InvalidOperationException("Actual Go2 replay: "+why);}
        static SceneEntity Camera(WorkspacePresenter p)=>p.Session.Scene.Representations.Single(e=>e.kind=="image"&&e.view_id==0&&(string)e.Parameters["entity_path"]=="/world/color_image");
        static ulong[] Ids(WorkspacePresenter p)=>p.Session.Scene.Representations.SelectMany(e=>e.blob_ids.Concat(e.resource_blob_ids)).Distinct().OrderBy(id=>id).ToArray();
        static bool Settled(WorkspacePresenter p)=>p.Ready&&!p.Loading&&p.motion.ContentReady&&p.Session.PresentedRevision==p.Session.SceneRevision&&p.motion.Opacity>.99f;
        static void CheckRendering(WorkspacePresenter p,bool local)
        {
            Need(p.Session.IsLocal==local,"source mode differs");
            var reps=p.Session.Scene.Representations;var image=Camera(p);var resource=p.images.Get(image.blob_ids[0]);
            Need(p.images.PlaneVisible(image)&&p.images.PresentedBlobId(image.Key)==image.blob_ids[0]&&resource?.Texture!=null&&resource.Texture.IsCreated(),"original camera did not reach its production texture/plane");
            var costmap=reps.Single(e=>e.kind=="mesh"&&(string)e.Parameters["entity_path"]=="/world/global_costmap");
            Need(costmap.resource_blob_ids.Length==1&&p.images.Get(costmap.resource_blob_ids[0])?.Texture!=null,"original textured costmap missing");
            Need(p.points.Residency.PointResidentCount>0&&p.instances.Visible.Count>0,"original points/coordinate axes missing");
            Need(reps.Where(e=>e.kind=="series").SelectMany(e=>e.blob_ids).Select(id=>new SeriesTile(p.Session.Blobs.Get(id))).Sum(t=>t.Series.Length)==4,"four original scalar channels missing");
            if(local)
            {
                Need(p.Session.Hello==null&&p.Session.LocalPresentationCoversCursor,"local front does not cover authoritative time");
                var transport=typeof(RerunXRSession).GetField("hostTransport",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(p.Session);
                Need(transport.GetType().GetField("socket",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(transport)==null,"offline rendering created a network socket");
            }
            Need(p.Session.Blobs.Bytes<=256L*1024*1024&&p.images.StagingBytes<=16L*1024*1024&&p.images.ResidentPixels<=16777216,"render resources exceeded existing limits");
        }
        static void Click(WorkspacePresenter p,string name)
        {
            Need(p.ConnectionWizard.TryControlRect(name,out var rect),"missing navigation action "+name);
            var hit=p.ConnectionWizard.transform.TransformPoint(rect.center);var ray=new Ray(hit-p.ConnectionWizard.transform.forward*.5f,p.ConnectionWizard.transform.forward);
            p.ConnectionWizard.Pointer(ray,true,true);p.ConnectionWizard.Pointer(ray,false,false);
        }
        static async Task ConfigureHost(WorkspacePresenter p)
        {
            await p.Session.SetViewsAsync(p.Session.Layout.Views.Keys,CancellationToken.None);
            await p.Session.SeekAsync("log_time",first,CancellationToken.None,false);
            p.ConnectionWizard?.gameObject.SetActive(false);
        }
        static async Task RewindAfterSchedulingRegression(WorkspacePresenter p)
        {
            await p.Session.SetPlayingAsync(false,CancellationToken.None);await p.Session.SeekAsync(p.Session.ActiveTimeline.name,first,CancellationToken.None,false);
        }
        static async Task StartPlayback(WorkspacePresenter p)
        {
            await p.Session.SetSpeedAsync(1,CancellationToken.None);Need(p.Session.Timeline.Current.speed==1,"1x playback speed was not applied");actualSpeed=p.Session.Timeline.Current.speed;
            playStarted=playSampleAt=EditorApplication.timeSinceStartup;await p.Session.SetPlayingAsync(true,CancellationToken.None);
        }
        static void Finish(WorkspacePresenter p)
        {
            File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="passed",source="unchanged authentic Go2 recording",package_identity=identity,interval=new[]{first.ToString(),last.ToString()},offline_no_host_dependency=true,camera_production_texture_and_plane=true,textured_costmap=true,points_and_coordinate_axes=true,source_scalar_channels=4,forward_reverse_identity=true,completed_image_uploads_during_local_playback=playCompletedUploads,presented_camera_identities=shownCamera.Count,source_playback_seconds=(last-first)/1e9,wall_playback_seconds=playElapsed,requested_speed=1.0,actual_speed=actualSpeed,buffering_wall_seconds=bufferingSeconds,suspended_wall_seconds=suspendedSeconds,peak_framed_bytes=peakFramed,peak_staging_bytes=peakStaging,peak_resident_pixels=peakPixels,covered_presented_cursor=true,same_update_bounded_lookahead=immediateLookahead,basic_application_navigation=menuFlow,normalized_plot_query_rendered=queriedPlots,normalized_populated_source_paths=populatedPaths,normalized_source_empty_paths=emptyPaths,rendered_robot_source_movement_metres=robotMovement,play_at_end_restarts=endRestart,source_switches=Switches?new[]{"local","host","local"}:new[]{"local"},hardware_verified=false},Formatting.Indented));
            SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_ACTUAL_GO2_REPLAY_PASS");EditorApplication.Exit(0);
        }
        static void Update()
        {
            if(!SessionState.GetBool(Active,false)||!EditorApplication.isPlaying)return;
            try
            {
                Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0")),"deadline at stage "+stage);
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p?.points?.Residency==null)return;
                if(EditorApplication.timeSinceStartup>=diagnosticAt){diagnosticAt=EditorApplication.timeSinceStartup+1;File.WriteAllText(Path.Combine(Output,"progress.json"),JsonConvert.SerializeObject(new{stage,playing_intent=p.TimelinePlayingIntent,seek_pending=p.TimelineSeekPending,requested=p.RequestedCursor,p.Ready,p.Loading,p.Status,p.PresentationError,work=work?.Status.ToString(),local=p.Session?.LocalReplayDiagnostics,cursor=p.Session?.Timeline.Current.t,presented_cursor=p.TimelinePresentedCursor,camera_frames=shownCamera.Count,completed_images=p.images.CompletedUploadCount}));}
                if(work!=null){if(!work.IsCompleted)return;work.GetAwaiter().GetResult();work=null;}
                Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation failed");
                if(stage==0)
                {
                    p.ConnectionWizard.Reopen();Need(p.ConnectionWizard.Page=="home"&&p.ConnectionWizard.TryControlRect("connect-rerun",out var connect)&&p.ConnectionWizard.TryControlRect("local-library",out var local)&&!connect.Overlaps(local),"startup must offer one compact local/server choice");
                    Click(p,"connect-rerun");Need(p.ConnectionWizard.Page=="connect","server branch unreachable");Click(p,"back");Click(p,"local-library");Need(p.ConnectionWizard.Page=="local-library","local branch unreachable");
                    work=p.OpenLocalPackageAsync(Environment.GetEnvironmentVariable("RERUN_XR_TEST_PACKAGE"),CancellationToken.None,true);stage=1;return;
                }
                if(stage==4)
                {
                    Need(EditorApplication.timeSinceStartup-playStarted<120,"five-second local replay stalled");
                    double sampleNow=EditorApplication.timeSinceStartup,delta=sampleNow-playSampleAt;playSampleAt=sampleNow;if(p.Session.LocalBuffering)bufferingSeconds+=delta;if(p.Session.LocalSuspended)suspendedSeconds+=delta;Need(p.Session.Timeline.Current.speed==1,"playback speed changed during proof");
                    peakStaging=Math.Max(peakStaging,p.images.StagingBytes);peakPixels=Math.Max(peakPixels,p.images.ResidentPixels);peakFramed=Math.Max(peakFramed,Math.Max(p.Session.Blobs.Bytes,(long?)p.Session.LocalReplayDiagnostics["retained_framed_bytes"]??0));
                    var camera=p.Session.Scene.Representations.FirstOrDefault(e=>e.kind=="image"&&e.view_id==0&&(string)e.Parameters["entity_path"]=="/world/color_image");
                    if(camera!=null){ulong id=p.images.PresentedBlobId(camera.Key);if(id!=0)shownCamera.Add(id);}
                }
                if(stage==12)
                {
                    Need(EditorApplication.timeSinceStartup-playStarted<120,"immediate lookahead regression was not exercised");
                    var due=p.Session.PendingLocalFrame;
                    if(due!=null&&p.Session.LocalCandidateDue&&due.NextCursor.HasValue)
                    {
                        long presented=p.Session.PresentedRevision,revision=p.Session.SceneRevision,query=p.Session.QueryGeneration;
                        typeof(WorkspacePresenter).GetMethod("UpdateLocalReplay",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(p,null);
                        if(p.Session.PresentedRevision!=presented)
                        {
                            Need(p.Session.PresentedRevision==revision&&p.Session.Scene.Cursor==due.Cursor,"owner published a stale or future candidate");
                            Need(p.Session.QueryGeneration==query,"Coherent playback unnecessarily restarted preparation generation");var futureStates=(int)p.Session.LocalReplayDiagnostics["future_states"];Need(futureStates>=1&&futureStates<=2,"Coherent commit did not retain bounded preparation ahead");
                            Need(p.Session.PendingLocalFrame==null||p.Session.PendingLocalFrame.Cursor>=due.NextCursor,"lookahead skipped the next source boundary");immediateLookahead=true;
                        }
                    }
                    if(immediateLookahead){work=RewindAfterSchedulingRegression(p);stage=3;stable=0;}return;
                }
                if(stage==5){if(!File.Exists(Path.Combine(Control,"host-ready")))return;p.endpoint=Environment.GetEnvironmentVariable("RERUN_XR_TEST_HOST_URL");p.token=Environment.GetEnvironmentVariable("RERUN_XR_TEST_HOST_TOKEN");p.Connect();stage=6;return;}
                if(stage==6){if(!p.Ready||p.Session?.IsLocal!=false||p.Session.Layout==null)return;work=ConfigureHost(p);stage=7;stable=0;return;}
                if(stage==8){if(!File.Exists(Path.Combine(Control,"host-stopped")))return;work=p.OpenLocalPackageAsync(Environment.GetEnvironmentVariable("RERUN_XR_TEST_PACKAGE"),CancellationToken.None,true);stage=9;stable=0;return;}
                if(stage==13){if(p.Session.Timeline.Current.t>=last||p.Session.Timeline.Current.mode!="playing"||p.Session.Scene.Cursor<=restartCursor||p.images.CompletedUploadCount<=restartUploads+1)return;endRestart=true;work=RewindAfterSchedulingRegression(p);stage=14;stable=0;return;}
                if(!Settled(p)||++stable<4)return;
                if(stage==1)
                {
                    CheckRendering(p,true);first=p.Session.ActiveTimeline.Bounds.Start;last=p.Session.ActiveTimeline.Bounds.End;initialIds=Ids(p);identity=p.LocalPackageIdentity;
                    var robot=p.Session.Scene.Representations.First(e=>e.kind=="instances"&&(string)e.Parameters["entity_path"]=="/world/tf/world/base_link");robotIndex=robot.entity_idx;Need(p.instances.TryRootBounds(robotIndex,out var robotBounds),"rendered robot source bounds missing");robotStart=robotBounds.center;
                    var owner=p.Session;long cursor=owner.Timeline.Current.t;
                    Need(p.NavigationMenu?.Interactive==true,"compact menu unavailable during replay");
                    var dock=p.NavigationMenu;var ray=new Ray(dock.transform.position-dock.transform.forward*.5f,dock.transform.forward);var input=p.GetComponent<TimelinePointerInput>();input.SubmitRay(ray,false);input.SubmitRay(ray,true);Need(input.LastTargetKind==21&&p.ConnectionWizard.Page=="home","persistent menu did not open");input.SubmitRay(ray,false);p.ConnectionWizard.CloseMenu();Need(!p.ConnectionWizard.Interactive&&p.Session==owner&&owner.Timeline.Current.t==cursor,"opening/closing navigation changed the recording");menuFlow=true;
                    Go2ReplayVerification.Capture(p,Path.Combine(Output,"actual-local-start.png"));Go2ReplayVerification.Capture(p,Path.Combine(Output,"actual-local-spatial.png"),true);
                    if(Environment.GetEnvironmentVariable("RERUN_XR_TEST_PLOTS")=="1")
                    {
                        plotCursor=p.Session.Timeline.Current.t;plotScene=p.Session.SceneRevision;plotEnd=first+(last-first)/2;
                        work=Task.WhenAll(p.PlotPanels.Select(panel=>p.Session.RequestPlotWindowAsync(panel.ViewId,first,plotEnd,640,CancellationToken.None)));stage=10;stable=0;return;
                    }
                    work=p.Session.SeekAsync(p.Session.ActiveTimeline.name,last,CancellationToken.None,false);stage=2;stable=0;return;
                }
                if(stage==10)
                {
                    var panels=p.PlotPanels.ToArray();var paths=new HashSet<string>();int empty=0;
                    if(panels.Any(panel=>panel.Window.Start!=first||panel.Window.End!=plotEnd))return;
                    Need(p.Session.Timeline.Current.t==plotCursor&&p.Session.SceneRevision==plotScene,"plot query changed geometry time");
                    foreach(var panel in panels)
                    {
                        var frame=p.Session.GetLocalPlotFrame(panel.ViewId);Need(frame!=null,"query frame missing");
                        if(frame.Series.Length==0){Need(panel.SampleCount==0,"source-empty query fabricated samples");empty++;continue;}
                        Need(panel.AllTracesPopulated&&panel.TraceVertexCount>0,"queried original odometry traces were not drawn");
                        foreach(var channel in frame.Channels)paths.Add((string)channel["entity_path"]);
                    }
                    var authored=new HashSet<string>(p.Session.Scene.Representations.Where(e=>e.kind=="series").SelectMany(e=>e.Parameters["channels"].Children()).Select(channel=>(string)channel["entity_path"]));
                    var absent=new HashSet<string>(authored.Except(paths));
                    Need(paths.Contains("/plots/odom/x")&&paths.Contains("/plots/odom/y")&&paths.IsSubsetOf(authored),"queried source paths differ from authored recording");populatedPaths=paths.OrderBy(v=>v).ToArray();emptyPaths=absent.OrderBy(v=>v).ToArray();queriedPlots=true;
                    Go2ReplayVerification.Capture(p,Path.Combine(Output,"actual-queried-plots.png"));
                    work=Task.WhenAll(p.PlotPanels.Select(panel=>p.Session.RequestPlotWindowAsync(panel.ViewId,first,last,640,CancellationToken.None)));stage=11;stable=0;return;
                }
                if(stage==11){if(p.PlotPanels.Any(panel=>panel.Window.Start!=first||panel.Window.End!=last))return;work=p.Session.SeekAsync(p.Session.ActiveTimeline.name,last,CancellationToken.None,false);stage=2;stable=0;return;}
                if(stage==2){CheckRendering(p,true);Need(p.instances.TryRootBounds(robotIndex,out var movedBounds),"rendered robot bounds disappeared");robotMovement=Vector3.Distance(robotStart,movedBounds.center);Need(last-first<20000000000L||robotMovement>1,"long Go2 example does not visibly move its rendered robot");work=p.Session.SeekAsync(p.Session.ActiveTimeline.name,first,CancellationToken.None,false);stage=3;stable=0;return;}
                if(stage==3){CheckRendering(p,true);Need(initialIds.SequenceEqual(Ids(p)),"reverse seek changed source identities");if(!immediateLookahead){work=StartPlayback(p);stage=12;stable=0;return;}ReplayTrace.Enable(true);initialUploads=p.images.CompletedUploadCount;work=StartPlayback(p);stage=4;stable=0;return;}
                if(stage==4)
                {
                    if(p.Session.Timeline.Current.t!=last||p.Session.Timeline.Current.mode!="paused")return;
                    CheckRendering(p,true);Need(immediateLookahead,"same-update lookahead regression was not exercised");Need(shownCamera.Count>=3&&p.images.CompletedUploadCount-initialUploads>=3,"camera presentation made insufficient real frame progress");Need(p.TimelinePresentedCursor==last,"presented marker did not reach exact local end");
                    playCompletedUploads=p.images.CompletedUploadCount-initialUploads;playElapsed=EditorApplication.timeSinceStartup-playStarted;
                    File.WriteAllText(Path.Combine(Output,"local-playback-trace.json"),JsonConvert.SerializeObject(new{frequency=ReplayTrace.Frequency,capacity=ReplayTrace.Capacity,dropped=ReplayTrace.Dropped,events=ReplayTrace.Snapshot().Select(e=>new{sequence=e.Sequence,ticks=e.Ticks,stage=e.Stage.ToString(),source=e.Source,query=e.Query,request=e.Request,cursor=e.Cursor,resource=e.Resource,value=e.Value})},Formatting.None));ReplayTrace.Enable(false);
                    Go2ReplayVerification.Capture(p,Path.Combine(Output,"actual-local-end.png"));
                    restartUploads=p.images.CompletedUploadCount;restartCursor=first;long? coherentEnd=p.Session.Scene.Cursor;p.TogglePlayback();Need(p.Session.Scene.Cursor==coherentEnd,"restart replaced the coherent front before staging");stage=13;stable=0;return;
                }
                if(stage==14){CheckRendering(p,true);if(!Switches){Finish(p);return;}Directory.CreateDirectory(Control);File.WriteAllText(Path.Combine(Control,"host-start.request"),"");stage=5;stable=0;return;}
                if(stage==7){if(p.Session.Scene.Cursor!=first)return;CheckRendering(p,false);Go2ReplayVerification.Capture(p,Path.Combine(Output,"actual-host.png"),true);File.WriteAllText(Path.Combine(Control,"host-stop.request"),"");stage=8;stable=0;return;}
                if(stage==9){CheckRendering(p,true);Need(initialIds.SequenceEqual(Ids(p)),"host→local retained another source identity");Finish(p);}
            }
            catch(Exception error){File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="failed",stage,error=error.ToString(),hardware_verified=false},Formatting.Indented));SessionState.SetBool(Active,false);Debug.LogException(error);EditorApplication.Exit(1);}
        }
    }
}
