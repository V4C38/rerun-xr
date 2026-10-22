#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Production pick, explicit navigation delivery, source-pose feedback and marker lifecycle.
    /// Requires the labelled SDK-authored fixture and an actual loopback adapter, never a physical robot.</summary>
    [InitializeOnLoad]
    public static class GoalFeedbackVerification
    {
        const string Active="rerunxr.goal-feedback.active", Deadline="rerunxr.goal-feedback.deadline";
        static System.Threading.Tasks.Task startPlayback; static int stage; static PickResult hit; static TimelinePointerInput input; static double stageStarted; static int observations; static double lastProgress; static int lastProgressFrame=-1; static JObject progress; static readonly JArray history=new JArray();
        static string Output=>Environment.GetEnvironmentVariable("RERUN_XR_GOAL_EVIDENCE")??throw new InvalidOperationException("Goal evidence directory required");
        static GoalFeedbackVerification(){EditorApplication.update+=Update;}
        static void Need(bool value,string reason){if(!value)throw new InvalidOperationException("Goal feedback: "+reason);}
        public static void Run()
        {
            Directory.CreateDirectory(Output);WalkingSkeletonBuild.Configure();EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();Need(p!=null,"presenter unavailable");
            var uri=new Uri(Environment.GetEnvironmentVariable("RERUN_XR_GOAL_URL")??throw new InvalidOperationException("Goal loopback URL required"));Need(uri.IsLoopback&&uri.Scheme=="ws","helper only uses explicit loopback fixture");
            p.endpoint=uri.ToString();p.token=Environment.GetEnvironmentVariable("RERUN_XR_GOAL_TOKEN");Need(!string.IsNullOrWhiteSpace(p.token),"ephemeral token required");
            SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(3).Ticks.ToString(CultureInfo.InvariantCulture));EditorApplication.isPlaying=true;
        }
        static void Progress(WorkspacePresenter p)
        {
            if(EditorApplication.timeSinceStartup-lastProgress<1)return;
            var interval=EditorApplication.timeSinceStartup-lastProgress;
            var frames=lastProgressFrame<0?(int?)null:UnityEngine.Time.frameCount-lastProgressFrame;
            lastProgressFrame=UnityEngine.Time.frameCount;
            lastProgress=EditorApplication.timeSinceStartup;
            var draws=new JArray();
            if(p?.points!=null&&p.Session!=null)foreach(var draw in p.points.PickDraws(p.points.SpatialViews?.HeroView??0))
            {
                JArray viewport=null;var bytes=p.Session.Blobs.Get(draw.BlobId);
                if(bytes!=null){var tile=new PointTile(bytes);if(tile.Count>0){var local=new Vector3(tile.Coordinate(0,0),tile.Coordinate(0,1),tile.Coordinate(0,2));var screen=p.view.WorldToViewportPoint((draw.Scene*draw.RootFromGeometry).MultiplyPoint3x4(local));viewport=new JArray(screen.x,screen.y,screen.z);}}
                draws.Add(new JObject{{"viewport",viewport},{"path",(string)draw.Entity?.Parameters["entity_path"]},{"blob_id",draw.BlobId.ToString(CultureInfo.InvariantCulture)},{"view",draw.Entity?.Key.ViewId}});
            }
            var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            object Field(object owner,string name)=>owner==null?null:owner.GetType().GetField(name,flags)?.GetValue(owner);
            var writeback=p?.Session?.Writeback;var reply=Field(writeback,"poseReply");
            var task=reply?.GetType().GetProperty("Task")?.GetValue(reply) as System.Threading.Tasks.Task;
            var model=Field(p,"goalFeedback");var modelState=new JObject();
            foreach(var name in new[]{"lastReceived","insideWall","insideSource","lastSourceTime","lastCursor","goalCursor","haveSample","inside","lastX","lastY","lastZ"}){var value=Field(model,name);modelState[name]=value==null?JValue.CreateNull():JToken.FromObject(value);}
            progress=new JObject{{"frame_count",UnityEngine.Time.frameCount},{"frames_since_progress",frames},{"progress_interval_seconds",interval},{"measured_editor_fps",frames.HasValue?frames.Value/interval:(double?)null},{"unscaled_delta_time",UnityEngine.Time.unscaledDeltaTime},{"smooth_delta_time",UnityEngine.Time.smoothDeltaTime},{"editor_time",EditorApplication.timeSinceStartup},{"target_frame_rate",Application.targetFrameRate},{"vsync_count",QualitySettings.vSyncCount},{"run_in_background",Application.runInBackground},{"model",modelState},{"observation_generation",Field(p,"goalObservationGeneration")?.ToString()},{"writeback_source_revision",p?.Session?.Writeback.SourceRevision.ToString(CultureInfo.InvariantCulture)},{"poll_pending",(bool?)Field(p,"goalObservationPending")},{"poll_next",(double?)Field(p,"nextGoalObservation")},{"realtime",UnityEngine.Time.realtimeSinceStartupAsDouble},{"lifetime_present",Field(p,"lifetime")!=null},{"pose_request",Field(writeback,"poseRequest")?.ToString()},{"pose_task",task?.Status.ToString()},{"input_enabled",input?.enabled},{"teleop_visible",p?.Teleop?.Visible??false},{"workspace_opacity",p?.motion?.Opacity},{"stage",stage},{"ready",p?.Ready??false},{"loading",p?.Loading??false},{"status",p?.Status},{"presentation_error",p?.PresentationError},{"time",p?.Session?.Timeline.Current.t},{"mode",p?.Session?.Timeline.Current.mode},{"scene_revision",p?.Session?.SceneRevision},{"offer",p?.Session?.Scene.SelectionOffer?.ToString(CultureInfo.InvariantCulture)},{"content_ready",p?.motion?.ContentReady??false},{"goal_phase",p?.GoalPosePhase.ToString()},{"goal_status",p?.GoalPoseStatus},{"goal_ack",p?.GoalDeliveryAcknowledged??false},{"source_observations",p?.GoalPoseObservations??0},{"source_time",p?.GoalPoseSourceTime},{"hit_path",hit?.EntityPath},{"hit_offer",hit?.OfferId.ToString(CultureInfo.InvariantCulture)},{"pick_draws",draws}};
            Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"progress.json"),progress.ToString());
            if(history.Count<256){history.Add(progress.DeepClone());File.WriteAllText(Path.Combine(Output,"progress-history.json"),history.ToString());}
        }
        static void Update()
        {
            if(!SessionState.GetBool(Active,false))return;
            try {
                Progress(UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>());
                Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0"),CultureInfo.InvariantCulture),"deadline stage "+stage);
                if(!EditorApplication.isPlaying)return;
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p?.Session==null||!p.Ready||(stage<2&&p.Loading))return;
                if(stage==0){
                    var settingsPending=(bool?)typeof(WorkspacePresenter).GetField("restoreSavedPlaybackSpeed",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)?.GetValue(p);
                    if(p.RecoveryPending||!p.SubscriptionStateSettled||settingsPending!=false||!p.motion.ContentReady||!p.Teleop.Visible||p.motion.Opacity<.99f)return;
                    Need(p.Session.Writeback.GoalFeedbackConfiguration!=null,"explicit source pose policy absent");
                    Need(p.Session.Writeback.GoalFeedbackConfiguration.PosePath=="/robot","wrong authored source pose");
                    input=UnityEngine.Object.FindFirstObjectByType<TimelinePointerInput>();Need(input!=null,"pointer path absent");
                    p.PickResolved+=value=>hit=value;
                    // Begin playback before selecting; explicit local timeline commands correctly revoke goals.
                    startPlayback=p.Session.SendAsync(new {type="time_request",timeline="frame",t=0L,mode="playing",speed=1.0},default);
                    stage=1;stageStarted=EditorApplication.timeSinceStartup;return;
                }
                if(stage==1){
                    if(!startPlayback.IsCompleted)return;startPlayback.GetAwaiter().GetResult();
                    var playing=p.Session.Timeline.Current.mode=="playing"&&p.Session.Timeline.Current.t>0&&p.Session.Scene.MatchesCursor(p.Session.Timeline.Current.timeline,p.Session.Timeline.Current.t);
                    Need(EditorApplication.timeSinceStartup-stageStarted<5||playing,"playing request/cursor/scene was not acknowledged before selection: "+progress);
                    if(!playing||EditorApplication.timeSinceStartup-stageStarted<.5||!p.motion.ContentReady)return;
                    var view=p.points.SpatialViews?.HeroView??0;
                    foreach(var draw in p.points.PickDraws(view)){
                        var entity=draw.Entity;if((string)entity?.Parameters["entity_path"]!="/target")continue;
                        var frame=p.Session.Blobs.Get(draw.BlobId);if(frame==null)continue;var tile=new PointTile(frame);if(tile.Count==0)continue;
                        var local=new Vector3(tile.Coordinate(0,0),tile.Coordinate(0,1),tile.Coordinate(0,2));var world=(draw.Scene*draw.RootFromGeometry).MultiplyPoint3x4(local);
                        if(p.RequestPickForView(view,new Ray(p.view.transform.position,(world-p.view.transform.position).normalized))!=0){stage=2;return;}
                    }
                    return;
                }
                if(stage==2){
                    if(hit==null)return;Need(hit.EntityPath=="/target"&&hit.OfferId!=0,"production source pick not validated");
                    var panel=p.Teleop.Panel;var ray=new Ray(panel.TransformPoint(new Vector3(0,-142,-10)),panel.forward);
                    input.SubmitRay(ray,false,77);input.SubmitRay(ray,true,77);Need(input.LastTargetKind==12,"goal button missed actual pointer dispatch");input.SubmitRay(ray,false,77);
                    stage=3;return;
                }
                if(stage==3){
                    if(!p.GoalDeliveryAcknowledged)return;
                    Need(p.GoalMarker.Active,"delivery ACK hid marker before observed arrival");Need(p.GoalPosePhase!=GoalFeedbackPhase.Reached,"ACK alone marked arrival");
                    stage=4;stageStarted=EditorApplication.timeSinceStartup;return;
                }
                if(stage==4){
                    if(p.GoalPosePhase==GoalFeedbackPhase.OutsideTolerance||p.GoalPosePhase==GoalFeedbackPhase.Holding)observations++;
                    if(p.GoalPosePhase!=GoalFeedbackPhase.Reached)return;
                    Need(!p.GoalMarker.Active,"reached recorded pose retained ring");Need(observations>0,"no actual source pose observations");
                    var report=new JObject{{"result","passed"},{"source","SDK-authored goal-feedback fixture"},{"synthetic",true},{"production_pick",true},{"original_hit_position",new JArray(hit.Position)},{"original_hit_space_origin",hit.SpaceOrigin},{"goal_pointer_kind",12},{"original_store_id",(string)p.Session.Recording["store_id"]},{"source_pose_path","/robot"},{"pose_status",p.GoalPoseStatus},{"delivery_ack_did_not_imply_arrival",true},{"fresh_original_pose_dwell",true},{"accepted_source_observations",p.GoalPoseObservations},{"last_original_source_time",p.GoalPoseSourceTime},{"marker_cleared_after_observed_pose",true},{"robot_connected",false},{"physical_arrival_verified",false},{"hardware_verified",false}};
                    File.WriteAllText(Path.Combine(Output,"verification.json"),report.ToString());SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_GOAL_FEEDBACK_PASS");EditorApplication.Exit(0);
                }
            } catch(Exception error){SessionState.SetBool(Active,false);Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{{"result","failed"},{"stage",stage},{"last_progress",progress},{"error",error.ToString()},{"hardware_verified",false}}.ToString());Debug.LogException(error);EditorApplication.Exit(1);}
        }
    }
}
#endif
