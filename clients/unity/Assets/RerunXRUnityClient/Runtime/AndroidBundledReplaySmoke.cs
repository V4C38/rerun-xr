using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;

namespace RerunXR.Presentation
{
    /// <summary>Explicit development intent only: cold bundled installation and source switching through production APIs.</summary>
    public sealed class AndroidBundledReplaySmoke : MonoBehaviour
    {
#if UNITY_ANDROID && DEVELOPMENT_BUILD
        static readonly string[] Order={"go2-moving","urdf","arkit-scenes","dicom-mri"};
        WorkspacePresenter presenter;CancellationTokenSource lifetime;Task operation;
        readonly JArray results=new JArray();BundledRecordingInfo current;
        int index,stage,stable;double started,sourceStarted,nextReport;bool finished,wasCached;
        readonly HashSet<ulong> playingCameras=new HashSet<ulong>();
        double playStarted,playSampleAt,bufferingSeconds,restartStarted;long playFirst,playEnd,uploadBaseline,playUploads;bool sawPlaying;
        long firstCursor,seekCursor;JObject firstProof;double captureDeadline;string capturePath;int captureFrame;JObject captureFront;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Initialize()
        {
            using var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity=player.GetStatic<AndroidJavaObject>("currentActivity");
            using var intent=activity.Call<AndroidJavaObject>("getIntent");
            if(!intent.Call<bool>("getBooleanExtra","rerun_xr_verify_bundled",false))return;
            var owner=FindFirstObjectByType<WorkspacePresenter>();
            if(owner!=null&&owner.GetComponent<AndroidBundledReplaySmoke>()==null)owner.gameObject.AddComponent<AndroidBundledReplaySmoke>();
        }
        void Start(){presenter=GetComponent<WorkspacePresenter>();started=Time.realtimeSinceStartupAsDouble;lifetime=new CancellationTokenSource(TimeSpan.FromMinutes(15));Write("running");}
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        static string Bounded(string value,int maximum=1024)=>value==null?"":value.Substring(0,Math.Min(maximum,value.Length));
        bool Settled()=>presenter.Ready&&!presenter.Loading&&presenter.motion.ContentReady&&presenter.motion.Opacity>.99f&&presenter.Session?.IsLocal==true&&presenter.Session.PresentedRevision==presenter.Session.SceneRevision&&presenter.Session.LocalPresentationCoversCursor;
        void Write(string result,Exception error=null)
        {
            var report=new JObject{["schema"]=1,["result"]=result,["same_process"]=true,["process_session"]=started.ToString("R",System.Globalization.CultureInfo.InvariantCulture),["frame"]=Time.frameCount,["elapsed_seconds"]=Time.realtimeSinceStartupAsDouble-started,["stage"]=stage,["source_index"]=index,["source"]=current?.Id,["streaming_assets"]=Bounded(Application.streamingAssetsPath),["ready"]=presenter?.Ready??false,["loading"]=presenter?.Loading??false,["local"]=presenter?.Session?.IsLocal??false,["status"]=Bounded(presenter?.Status),["presentation_error"]=Bounded(presenter?.PresentationError),["menu_page"]=presenter?.ConnectionWizard?.Page,["sources"]=results.DeepClone(),["playing_camera_identities"]=playingCameras.Count,["playing_intent"]=presenter?.Session?.LocalPlayingIntent??false,["presented_cursor"]=presenter?.Session?.Timeline.Current.t.ToString(),["error"]=error==null?JValue.CreateNull():new JValue(Bounded(error.ToString(),4096)),["hardware_verified"]=false};
            string path=Path.Combine(Application.persistentDataPath,"bundled-replay-smoke.json");
            File.WriteAllText(path,report.ToString(Formatting.None));
        }
        JObject Proof()
        {
            var p=presenter;var session=p.Session;
            Need(session.IsLocal&&session.Hello==null&&session.LocalPresentationCoversCursor,"Bundled source is not coherent socket-free local replay");
            Need(p.LocalPackageIdentity==current.ManifestIdentity,"Bundled source differs from index manifest");
            var entities=session.Scene.Representations.ToArray();
            p.depths.RenderPass();p.points.RenderPass();p.lines.RenderPass();p.meshes.RenderPass();p.volumes?.RenderPass();
            var draws=session.Layout.Views.Keys.SelectMany(id=>p.meshes.PickDraws(id)).ToArray();
            int residentMeshes=draws.Count(d=>d.Buffer!=null&&d.Buffer.IsValid()&&d.Count>0&&p.points.Residency.Mesh(d.BlobId)!=null);
            int rgb=entities.Where(e=>e.kind=="image").Count(e=>e.blob_ids.Any(id=>p.images.Get(id)?.Texture?.IsCreated()==true)&&p.images.PlaneVisible(e));
            var proof=new JObject{["id"]=current.Id,["manifest_sha256"]=p.LocalPackageIdentity,["cache_existed_before"]=wasCached,["cold_extraction"]=!wasCached,["cursor"]=session.Timeline.Current.t.ToString(),["mesh_draws"]=p.meshes.LastRenderedDraws,["resident_mesh_placements"]=residentMeshes,["rgb_planes"]=rgb,["depth_pixels"]=p.depths.DrawnPixels,["volume_draws"]=p.volumes?.DrawnVolumes??0,["tensor_panels"]=p.TensorPanels.Count(),["socket_free"]=true};
            proof["rendered_front"]=new JObject{["scene_revision"]=session.PresentationSceneRevision,["presented_revision"]=session.PresentedRevision,["entity_labels"]=new JArray(entities.Take(12).Select(e=>Bounded((string)e.Parameters["entity_path"]??e.kind,128))),["kinds"]=JObject.FromObject(entities.GroupBy(e=>e.kind).ToDictionary(g=>g.Key,g=>g.Count()))};
            if(current.Id=="urdf")
            {
                int original=draws.Where(d=>((string)d.Entity.Parameters["entity_path"]??"").StartsWith("/so_arm100/visual_geometries/",StringComparison.Ordinal)).Select(d=>(string)d.Entity.Parameters["entity_path"]).Distinct().Count();
                Need(original==13&&residentMeshes>=13&&p.meshes.LastRenderedDraws>0,"All13 original URDF visuals did not reach actual GPU draws");proof["original_urdf_visuals"]=original;
            }
            if(current.Id=="arkit-scenes")Need(residentMeshes>0&&p.meshes.LastRenderedDraws>0&&rgb>0&&p.depths.Visible.Count>0&&p.depths.DrawnPixels>0,"ARKit original mesh,RGB or depth GPU draw missing");
            if(current.Id=="go2-moving"){
                Need(rgb>0&&residentMeshes>0,"Go2 original camera or textured map GPU resources missing");var image=entities.First(e=>e.kind=="image"&&(string)e.Parameters["entity_path"]=="/world/color_image");var corners=p.RecordedCanvases?.CanvasWorldCorners(image.view_id);if(corners==null||corners.Length!=4){corners=new Vector3[4];var layer=p.images.PanelLayers(image.Key);Need(layer!=null,"No actual image surface for input regression");layer.GetComponent<RectTransform>().GetWorldCorners(corners);}var center=(corners[0]+corners[2])*.5f;var normal=Vector3.Cross(corners[1]-corners[0],corners[3]-corners[0]).normalized;var ray=new Ray(center-normal*.2f,normal);var position=p.motion.targetPosition;float yaw=p.motion.targetYaw,scale=p.motion.targetScale;var recordingCenter=p.points.recordingCenter;var matrices=session.Layout.Views.Keys.ToDictionary(id=>id,id=>p.points.SceneMatrixFor(id));var input=p.GetComponent<TimelinePointerInput>();input.SubmitRay(ray,true);Need(input.LastTargetKind==4||input.LastTargetKind==8,"Image-body pinch was not routed to the image surface");input.SubmitRay(ray,false);Need(p.motion.targetPosition==position&&p.motion.targetYaw==yaw&&p.motion.targetScale==scale&&p.points.recordingCenter==recordingCenter&&matrices.All(pair=>pair.Value==p.points.SceneMatrixFor(pair.Key)),"Image-body pinch reset or reframed the map");proof["image_body_preserves_map"]=true;
            }
            if(current.Id=="dicom-mri")
            {
                var volume=p.volumes.Visible.Single();var resource=p.volumes.Residency.Get(volume.Blob);
                Need(resource!=null&&resource.Complete&&resource.Texture.IsCreated()&&resource.Texture.width==512&&resource.Texture.height==512&&resource.Texture.volumeDepth==212&&p.volumes.DrawnVolumes>0,"Full original MRI volume GPU draw missing");
                var tensor=p.TensorPanels.Single();Need(tensor.Interactive&&tensor.Resource?.Complete==true&&tensor.Pixels.enabled,"MRI original scalar slice GPU panel missing");
                proof["original_volume_dimensions"]=new JArray(512,512,212);proof["volume_gpu_bytes"]=p.volumes.Residency.ResidentBytes;proof["tensor_gpu_bytes"]=p.TensorResources.ResidentBytes;
            }
            return proof;
        }
        void LateUpdate()
        {
            if(finished)return;
            try
            {
                lifetime.Token.ThrowIfCancellationRequested();
                Need(Time.realtimeSinceStartupAsDouble-started<900,"Bundled smoke overall deadline");
                if(index<Order.Length&&stage>0)Need(Time.realtimeSinceStartupAsDouble-sourceStarted<300,"Bundled source deadline: "+current.Id);
                if(Time.realtimeSinceStartupAsDouble>=nextReport){nextReport=Time.realtimeSinceStartupAsDouble+2;Write("running");}
                if(operation!=null){if(!operation.IsCompleted)return;operation.GetAwaiter().GetResult();operation=null;}
                if(presenter.ConnectionWizard==null||presenter.points?.Residency==null)return;
                Need(string.IsNullOrEmpty(presenter.PresentationError),"Presentation error: "+presenter.PresentationError);
                if(stage==0)
                {
                    Need(Application.streamingAssetsPath.StartsWith("jar:",StringComparison.Ordinal),"Android APK nested StreamingAssets path not in use");
                    Need(presenter.BundledRecordings.Count==4&&Order.All(id=>presenter.BundledRecordings.Any(e=>e.Id==id)),"Expected four authentic bundled examples");
                    current=presenter.BundledRecordings.Single(e=>e.Id==Order[index]);sourceStarted=Time.realtimeSinceStartupAsDouble;
                    wasCached=Directory.Exists(Path.Combine(Application.persistentDataPath,"BundledRecordings",current.Id,current.ManifestIdentity));
                    Need(!wasCached,"Cold bundled smoke requires cleared app data before launch: "+current.Id);
                    presenter.ConnectionWizard.ShowLocalLibrary();operation=presenter.OpenBundledRecordingAsync(current,lifetime.Token);stage=1;stable=0;return;
                }
                // Playing can legitimately report Loading during bounded lookahead uploads.
                // Observe play/end/restart before the paused Settled gate.
                if(stage==4)
                {
                    Need(Math.Abs(presenter.Session.Timeline.Current.speed-1)<.0001,"Go2 requested1x playback speed not applied");
                    playStarted=playSampleAt=Time.realtimeSinceStartupAsDouble;playFirst=presenter.Session.Timeline.Current.t;playEnd=presenter.Session.ActiveTimeline.Bounds.End;
                    bufferingSeconds=0;uploadBaseline=presenter.images.CompletedUploadCount;playUploads=0;playingCameras.Clear();sawPlaying=false;
                    presenter.TogglePlayback();stage=5;return;
                }
                if(stage==5)
                {
                    double now=Time.realtimeSinceStartupAsDouble;Need(now-playStarted<120,"Go2 finite playback deadline");
                    if(presenter.Session.LocalBuffering)bufferingSeconds+=Math.Max(0,now-playSampleAt);playSampleAt=now;
                    if(presenter.Session.LocalPlayingIntent)
                    {
                        playUploads+=Math.Max(0,presenter.images.CompletedUploadCount-uploadBaseline);
                        sawPlaying=true;var camera=presenter.Session.Scene.Representations.FirstOrDefault(e=>e.kind=="image"&&(string)e.Parameters["entity_path"]=="/world/color_image");
                        if(camera!=null&&presenter.images.TryPresented(camera.Key,out var id,out var resource,out var snapshot)&&resource.Texture.IsCreated()&&presenter.images.PlaneVisible(snapshot))playingCameras.Add(id);
                    }
                    uploadBaseline=presenter.images.CompletedUploadCount;
                    if(presenter.Session.Timeline.Current.t<playEnd||presenter.Session.Timeline.Current.mode!="paused")return;
                    if(!presenter.Session.LocalPresentationCoversCursor)return;
                    Need(!presenter.Session.LocalPlayingIntent,"Go2 finite end retained playing intent");
                    long uploads=playUploads;
                    Need(sawPlaying&&playingCameras.Count>=3&&uploads>=3,"Go2 play did not present3 original camera identities and complete3 uploads");
                    firstProof["playback"]=new JObject{["requested_speed"]=1,["actual_speed"]=presenter.Session.Timeline.Current.speed,["source_elapsed_seconds"]=(playEnd-playFirst)/1e9,["wall_elapsed_seconds"]=now-playStarted,["buffering_wall_seconds"]=bufferingSeconds,["presented_camera_identities"]=playingCameras.Count,["completed_image_uploads"]=uploads,["paused_at_finite_end"]=true,["finite_end_playing_intent"]=false,["real_time_performance_claim"]=false};
                    restartStarted=now;presenter.TogglePlayback();stage=6;return;
                }
                if(stage==6)
                {
                    Need(Time.realtimeSinceStartupAsDouble-restartStarted<30&&Time.realtimeSinceStartupAsDouble-playStarted<120,"Go2 restart playback deadline");
                    if(!presenter.Session.LocalPlayingIntent||presenter.Session.Timeline.Current.mode!="playing"||presenter.Session.Timeline.Current.t>=playEnd)return;
                    firstProof["playback"]["play_at_end_restarted"]=true;firstProof["playback"]["restart_cursor"]=presenter.Session.Timeline.Current.t.ToString();
                    operation=PauseAndResetGo2();stage=7;stable=0;return;
                }
                if(stage==3)
                {
                    Need(Time.realtimeSinceStartupAsDouble<captureDeadline,"Actual Android screenshot timed out: "+current.Id);
                    if(Time.frameCount<=captureFrame||!CompletePng(capturePath))return;
                    firstProof["screenshot"]=new JObject{["path"]=capturePath,["requested_frame"]=captureFrame,["completed_frame"]=Time.frameCount,["bytes"]=new FileInfo(capturePath).Length,["screen_width"]=Screen.width,["screen_height"]=Screen.height,["menu_closed"]=!presenter.ConnectionWizard.Interactive,["rendered_front"]=captureFront};
                    CompleteSource();return;
                }
                if(!Settled()||++stable<4)return;
                if(stage==1)
                {
                    presenter.ConnectionWizard.CloseMenu();firstProof=Proof();firstCursor=presenter.Session.Timeline.Current.t;
                    if(current.Id=="go2-moving"||current.Id=="urdf")
                    {
                        var timeline=current.Id=="urdf"?presenter.Session.Timelines.FirstOrDefault(t=>t.name=="example_time")??presenter.Session.ActiveTimeline:presenter.Session.ActiveTimeline;
                        seekCursor=timeline.Bounds.Start+(timeline.Bounds.End-timeline.Bounds.Start)/2;
                        Need(timeline.Bounds.End>timeline.Bounds.Start,"Animated original source interval missing");
                        operation=presenter.Session.SeekAsync(timeline.name,seekCursor,lifetime.Token,false);stage=2;stable=0;return;
                    }
                    QueueCapture();return;
                }
                if(stage==7){Need(!presenter.Session.LocalPlayingIntent&&presenter.Session.Timeline.Current.t==presenter.Session.ActiveTimeline.Bounds.Start,"Go2 pause/reset retained future playback lookahead");firstProof["playback"]["paused_and_reset_before_capture"]=true;QueueCapture();return;}
                if(stage==2){var after=Proof();Need(presenter.Session.Timeline.Current.t==seekCursor,"Same-app seek did not present requested original time");firstProof["seek_presented_cursor"]=seekCursor.ToString();firstProof["seek_cursor_changed"]=firstCursor!=seekCursor;firstProof["after_seek"]=after;if(current.Id=="go2-moving"){operation=presenter.Session.SetSpeedAsync(1,lifetime.Token);stage=4;}else QueueCapture();}
            }
            catch(Exception error){finished=true;lifetime.Cancel();try{Write("failed",error);}finally{Debug.LogError("RERUN_XR_BUNDLED_SMOKE_FAILED "+Bounded(error.Message));enabled=false;}}
        }
        async Task PauseAndResetGo2()
        {
            await presenter.Session.SetPlayingAsync(false,lifetime.Token);
            var timeline=presenter.Session.ActiveTimeline;
            await presenter.Session.SeekAsync(timeline.name,timeline.Bounds.Start,lifetime.Token,false);
        }
        void QueueCapture()
        {
            presenter.ConnectionWizard.CloseMenu();Need(!presenter.ConnectionWizard.Interactive,"Screenshot menu remained open");
            capturePath=Path.Combine(Application.persistentDataPath,"bundled-smoke-"+current.Id+".png");
            if(File.Exists(capturePath))File.Delete(capturePath);
            captureFront=new JObject{["cursor"]=presenter.Session.Timeline.Current.t.ToString(),["scene_revision"]=presenter.Session.PresentationSceneRevision,["presented_revision"]=presenter.Session.PresentedRevision,["mesh_draws"]=presenter.meshes.LastRenderedDraws,["volume_draws"]=presenter.volumes?.DrawnVolumes??0,["depth_pixels"]=presenter.depths.DrawnPixels,["entity_labels"]=new JArray(presenter.Session.Scene.Representations.Take(12).Select(e=>Bounded((string)e.Parameters["entity_path"]??e.kind,128)))};
            captureFrame=Time.frameCount;captureDeadline=Time.realtimeSinceStartupAsDouble+10;stage=3;
            // Unity captures the completed normal player frame at end-of-frame, including XR scene draws.
            ScreenCapture.CaptureScreenshot(Path.GetFileName(capturePath));
        }
        static bool CompletePng(string path)
        {
            if(!File.Exists(path))return false;
            try
            {
                using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
                {
                    if(stream.Length<64)return false;Need(stream.Length<=32L*1024*1024,"Screenshot exceeds bounded evidence allowance");
                    var header=new byte[8];if(stream.Read(header,0,8)!=8)return false;
                    byte[] signature={137,80,78,71,13,10,26,10};Need(header.SequenceEqual(signature),"Screenshot is not a PNG");
                    stream.Position=stream.Length-12;var tail=new byte[12];if(stream.Read(tail,0,12)!=12)return false;
                    // IEND is emitted only once the asynchronous PNG writer finishes.
                    return tail.Take(8).SequenceEqual(new byte[]{0,0,0,0,73,69,78,68});
                }
            }
            catch(IOException){return false;}
        }
        void CompleteSource()
        {
            firstProof["elapsed_seconds"]=Time.realtimeSinceStartupAsDouble-sourceStarted;results.Add(firstProof);index++;stage=0;stable=0;
            if(index<Order.Length){presenter.ShowMainMenu();Write("running");return;}
            presenter.ShowMainMenu();Need(presenter.ConnectionWizard.Page=="home"&&presenter.ConnectionWizard.Interactive,"Final main menu unavailable");finished=true;Write("passed");Debug.Log("RERUN_XR_BUNDLED_SMOKE_PASS four_sources_same_process_home");enabled=false;
        }
        void OnDestroy(){lifetime?.Cancel();lifetime?.Dispose();}
#endif
    }
}
