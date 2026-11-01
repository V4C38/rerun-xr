#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Original Go2 source, actual bounded control transports, injected rays through production dispatch.
    /// Physical controller/headset/robot execution is deliberately not claimed.</summary>
    [InitializeOnLoad] public static class ControlsReplayVerification
    {
        const string Active="rerunxr.controls.active",Deadline="rerunxr.controls.deadline";
        static int stage,stable,stopBaseline;static double started,nextProgress;static bool sought;static Task request;static TimelinePointerInput input;static PickResult hit;static JObject proof;
        static string Output=>Environment.GetEnvironmentVariable("RERUN_XR_CONTROLS_EVIDENCE")??Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")??throw new InvalidOperationException("Builds required"),"m6-controls");
        static ControlsReplayVerification(){EditorApplication.update+=Update;}
        static void Need(bool value,string why){if(!value)throw new InvalidOperationException("M6 controls: "+why);}
        public static void Run()
        {
            proof=JObject.Parse(File.ReadAllText(Environment.GetEnvironmentVariable("RERUN_XR_CONTROLS_PROOF")??throw new InvalidOperationException("Authentic production proof required")));
            Need((string)proof["result"]=="passed"&&(bool?)proof["actual_unmodified_dimos_dispatch"]==true&&(string)proof["source_sha256"]=="af59ac216a820b432b93da307af4f2dd20c76c39df3d6455ebe8d271b2f00864","missing authentic Go2/DimOS proof");
            Directory.CreateDirectory(Output);WalkingSkeletonBuild.Configure();EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();Need(p!=null,"presenter missing");
            var url=new Uri(Environment.GetEnvironmentVariable("RERUN_XR_CONTROLS_URL")??throw new InvalidOperationException("Loopback proof URL required"));Need(url.Scheme=="ws"&&url.IsLoopback,"helper only connects to explicit ephemeral loopback test host");
            p.endpoint=url.ToString();p.token=Environment.GetEnvironmentVariable("RERUN_XR_CONTROLS_TOKEN");Need(!string.IsNullOrEmpty(p.token),"test token required");
            SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(5).Ticks.ToString(CultureInfo.InvariantCulture));EditorApplication.isPlaying=true;
        }
        static Ray RayTo(Transform panel,float x,float y)=>new Ray(panel.TransformPoint(new Vector3(x,y,-10)),panel.forward);
        static void Click(WorkspacePresenter p,Transform panel,float x,float y){var ray=RayTo(panel,x,y);input.SubmitRay(ray,false,77);input.SubmitRay(ray,true,77);var route=input.LastTargetKind;input.SubmitRay(ray,false,77);if(panel==p.LinkPanel.Panel)Need(route==19,"link click routed to panel kind "+route+" at "+x+","+y);}
        static void Update()
        {
            if(!SessionState.GetBool(Active,false))return;
            try{
                Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0"),CultureInfo.InvariantCulture),"timeout stage "+stage);
                if(!EditorApplication.isPlaying)return;
                proof??=JObject.Parse(File.ReadAllText(Environment.GetEnvironmentVariable("RERUN_XR_CONTROLS_PROOF")));
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p?.Session==null||!p.Ready)return;
                if(EditorApplication.timeSinceStartup>=nextProgress){nextProgress=EditorApplication.timeSinceStartup+1;var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;var status=typeof(TeleopPad).GetField("status",flags)?.GetValue(p.Teleop) as UnityEngine.UI.Text;File.WriteAllText(Path.Combine(Output,"progress.json"),new JObject{{"stage",stage},{"twists",p.TeleopTwistsDelivered},{"stops",p.TeleopStopsDelivered},{"stop_baseline",stopBaseline},{"captured",p.Teleop.Captured},{"writeback_available",p.Session.Writeback.Available},{"status",status?.text},{"source_revision",p.Session.Writeback.SourceRevision},{"loading",p.Loading},{"linked",p.Session.Links.Current.HasValue},{"point_draws",p.points.PickDraws(p.points.SpatialViews?.HeroView??0).Count()},{"presenter_status",p.Status}}.ToString());}
                Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError);if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
                if(!sought){sought=true;request=p.Session.SendAsync(new{type="time_request",timeline="log_time",t=(long)proof["source_time"],mode="paused"},CancellationToken.None);return;}
                if(stage==0){if(p.Loading||p.Session.Scene.Cursor!=(long)proof["source_time"]||!p.Teleop.Visible||++stable<12)return;Need(p.Session.Writeback.Supports("click")&&p.Session.Writeback.Supports("twist"),"proof host not calibrated/connected");p.PickResolved+=value=>hit=value;input=p.GetComponent<TimelinePointerInput>();Need(input!=null,"production pointer missing");input.enabled=false; // inject rays instead of unrelated physical mouse polling
                    input.SubmitRay(RayTo(p.Teleop.Panel,55,20),true,77);Need(p.Teleop.Captured,"nearest production dispatcher missed teleop joystick");started=EditorApplication.timeSinceStartup;stage=1;return;}
                if(stage==1){if(!p.Teleop.Captured){input.SubmitRay(RayTo(p.Teleop.Panel,55,20),false,77);input.SubmitRay(RayTo(p.Teleop.Panel,55,20),true,77);started=EditorApplication.timeSinceStartup;return;}input.SubmitRay(RayTo(p.Teleop.Panel,55,20),true,77);if(EditorApplication.timeSinceStartup-started<.4||p.TeleopTwistsDelivered<2)return;stopBaseline=p.TeleopStopsDelivered;input.SubmitRay(RayTo(p.Teleop.Panel,55,20),false,77);Need(!p.Teleop.Captured,"pointer release retained velocity");stage=2;return;}
                if(stage==2){if(p.TeleopStopsDelivered<=stopBaseline)return;stopBaseline=p.TeleopStopsDelivered;input.SubmitRay(RayTo(p.Teleop.Panel,40,30),true,77);Need(p.Teleop.Captured,"second joystick press missed");started=EditorApplication.timeSinceStartup;stage=3;return;}
                if(stage==3){if(EditorApplication.timeSinceStartup-started<.25)return;Need(!p.Teleop.Captured,"stopped pointer updates kept input alive from left-wrist tracking");if(p.TeleopStopsDelivered<=stopBaseline)return;p.LinkPanel.Open=true;started=EditorApplication.timeSinceStartup;stage=4;return;}
                if(stage==4){if(!p.LinkPanel.RaycastDistance(RayTo(p.LinkPanel.Panel,PlaybackLinkPanel.JoinRect.center.x,PlaybackLinkPanel.JoinRect.center.y),out _))return;Click(p,p.LinkPanel.Panel,PlaybackLinkPanel.JoinRect.center.x,PlaybackLinkPanel.JoinRect.center.y);stage=5;return;}
                if(stage==5){if(!p.Session.Links.Current.HasValue)return;Need(p.Session.Links.Current.Value.StoreId==(string)p.Session.Recording["store_id"],"link replaced original source ID");Capture(p,"linked-controls.png");Click(p,p.LinkPanel.Panel,PlaybackLinkPanel.LeaveRect.center.x,PlaybackLinkPanel.LeaveRect.center.y);stage=6;return;}
                if(stage==6){if(p.Session.Links.Current.HasValue||p.Loading)return;var view=p.points.SpatialViews?.HeroView??0;foreach(var draw in p.points.PickDraws(view)){
                        var bytes=p.Session.Blobs.Get(draw.BlobId);if(bytes==null)continue;var tile=new PointTile(bytes);for(var probe=0;probe<Math.Min(64,tile.Count);probe++){var sample=(int)((long)probe*tile.Count/Math.Min(64,tile.Count));var local=new Vector3(tile.Coordinate(sample,0),tile.Coordinate(sample,1),tile.Coordinate(sample,2));var world=(draw.Scene*draw.RootFromGeometry).MultiplyPoint3x4(local);var screen=p.view.WorldToViewportPoint(world);if(screen.z<=p.view.nearClipPlane||screen.x<.02||screen.x>.98||screen.y<.02||screen.y>.98)continue;
                        var id=p.RequestPickForView(view,new Ray(p.view.transform.position,(world-p.view.transform.position).normalized));if(id==0)continue;stage=7;return;}}
                    return;}
                if(stage==7){if(hit==null)return;Need(hit.OfferId!=0&&hit.SpaceOrigin=="/","validated original source origin missing");Click(p,p.Teleop.Panel,TeleopPad.GoalRect.center.x,TeleopPad.GoalRect.center.y);stage=8;return;}
                if(stage==8){if(!p.GoalDeliveryAcknowledged)return;Need(p.GoalMarker.Active,"acknowledged source goal ring missing");var goalPixels=VerifyGoalPixels(p);Capture(p,"acknowledged-goal.png");VerifyHiddenGoalCompletion(p);File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{{"result","passed"},{"source_sha256",proof["source_sha256"]},{"production_pointer_dispatch",true},{"twist_delivery_acks",p.TeleopTwistsDelivered},{"release_and_input_silence_stop_acks",p.TeleopStopsDelivered},{"shared_link_join_leave",true},{"validated_goal_request",hit.RequestId},{"original_offer",hit.OfferId},{"source_space_origin",hit.SpaceOrigin},{"goal_ring",true},{"goal_production_pixels",goalPixels},{"stale_goal_ack_visibility_suppressed",true},{"arrival_verified",false},{"hardware_input_exercised",false},{"robot_connected",false},{"hardware_verified",false}}.ToString());SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_M6_CONTROLS_REPLAY_PASS");EditorApplication.Exit(0);}
            }catch(Exception e){SessionState.SetBool(Active,false);Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{{"result","failed"},{"stage",stage},{"error",e.ToString()},{"hardware_verified",false}}.ToString());Debug.LogException(e);EditorApplication.Exit(1);}
        }
        static void VerifyHiddenGoalCompletion(WorkspacePresenter p)
        {
            var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            var generation=(ulong)typeof(WorkspacePresenter).GetField("goalGeneration",flags).GetValue(p);
            var revision=p.Session.Writeback.SourceRevision;
            var complete=typeof(WorkspacePresenter).GetMethod("CompleteGoalDelivery",flags);
            p.WorkspacePanels.SetSourceVisible(hit.Key.EntityIndex,false);
            Need(!p.GoalMarker.Active&&!p.GoalDeliveryAcknowledged,"local source hide retained acknowledged goal");
            // Before a subsequent subscription runs, model a completion of the
            // already acknowledged real command with its captured old local epoch.
            Need(p.Session.Writeback.SourceRevision==revision,"proof must exercise local visibility before network navigation");
            Need(!(bool)complete.Invoke(p,new object[]{p.Session,revision,generation,hit}),"late old-epoch completion accepted hidden source");
            Need(!p.GoalMarker.Active&&!p.GoalDeliveryAcknowledged,"late completion resurrected hidden goal");
            p.WorkspacePanels.SetSourceVisible(hit.Key.EntityIndex,true);
            Need(!(bool)complete.Invoke(p,new object[]{p.Session,revision,generation,hit})&&!p.GoalMarker.Active,"reopening source resurrected old acknowledged goal");
        }
        static int VerifyGoalPixels(WorkspacePresenter p)
        {
            var marker=p.GoalMarker;Need(marker.TriangleCount==96,"bounded acknowledged goal mesh topology");
            var matrix=marker.SceneMatrix;var b=marker.RootBounds;var center=matrix.MultiplyPoint3x4(b.center);
            var size=matrix.MultiplyVector(b.size);var normal=matrix.inverse.transpose.MultiplyVector(new Vector3(b.size.x<.00001f?1:0,b.size.y<.00001f?1:0,b.size.z<.00001f?1:0));
            if(normal.sqrMagnitude<.1f)normal=p.view.transform.position-center;normal.Normalize();
            var cameraObject=new GameObject("Acknowledged source goal production GPU proof");var camera=cameraObject.AddComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.orthographicSize=Mathf.Max(.001f,size.magnitude*.65f);camera.nearClipPlane=.0001f;camera.farClipPlane=100;camera.aspect=1;camera.cullingMask=1<<30;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.magenta;camera.transform.position=center+normal*Mathf.Max(.1f,size.magnitude*2);camera.transform.rotation=Quaternion.LookRotation(-normal,Mathf.Abs(Vector3.Dot(normal,Vector3.up))>.9f?Vector3.forward:Vector3.up);
            var target=new RenderTexture(256,256,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);var image=new Texture2D(256,256,TextureFormat.RGBA32,false,true);var previous=RenderTexture.active;
            try{camera.targetTexture=target;marker.RenderPass(camera,30);camera.Render();RenderTexture.active=target;image.ReadPixels(new Rect(0,0,256,256),0,0);image.Apply();var pixels=image.GetPixels32();var count=pixels.Count(c=>c.r<240||c.g>15||c.b<240);Need(count>100&&count<20000,"actual acknowledged ring draw missing or covers background");Need(pixels[128*256+128].r>240&&pixels[128*256+128].b>240,"goal ring center must remain open");File.WriteAllBytes(Path.Combine(Output,"acknowledged-goal-isolated.png"),image.EncodeToPNG());return count;}
            finally{RenderTexture.active=previous;target.Release();UnityEngine.Object.DestroyImmediate(image);UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(cameraObject);}
        }
        static void Capture(WorkspacePresenter p,string name){var camera=p.view;var prior=camera.targetTexture;var rt=RenderTexture.GetTemporary(1200,900,24);var active=RenderTexture.active;var image=new Texture2D(1200,900,TextureFormat.RGB24,false);try{camera.targetTexture=rt;Canvas.ForceUpdateCanvases();camera.Render();RenderTexture.active=rt;image.ReadPixels(new Rect(0,0,1200,900),0,0);image.Apply();File.WriteAllBytes(Path.Combine(Output,name),image.EncodeToPNG());}finally{RenderTexture.active=active;camera.targetTexture=prior;RenderTexture.ReleaseTemporary(rt);UnityEngine.Object.DestroyImmediate(image);}}
    }
}
#endif
