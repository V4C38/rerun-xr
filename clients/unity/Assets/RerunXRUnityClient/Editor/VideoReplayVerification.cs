using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Original EgoViz source frames through actual session, decoders, GPU textures and panels.</summary>
    [InitializeOnLoad]
    public static class VideoReplayVerification
    {
        const string Active="rerunxr.video.real.active",Deadline="rerunxr.video.real.deadline";
        static int stage,index,stable;static long revision,target,startFrames;static double playStarted,diagnosticAt;
        static JObject reference;static JArray cases;static Task request;static uint hiddenView,hiddenEntity,retainedStream;static int pixelChecks;
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"video");
        static VideoReplayVerification(){EditorApplication.update+=Update;}
        static void Require(bool value,string message){if(!value)throw new InvalidOperationException("Authentic video: "+message);}
        public static void Run()
        {
            Require(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RERUN_XR_TOKEN")),"source token missing");
            var transport=JObject.Parse(File.ReadAllText(Path.Combine(Output,"transport-verification.json")));
            Require((string)transport["result"]=="passed","run authentic wire acceptance first");
            reference=JObject.Parse(File.ReadAllText(Path.Combine(Output,"source-reference.json")));cases=(JArray)reference["samples"];
            Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),"{\"result\":\"running\",\"hardware_verified\":false}");
            WalkingSkeletonBuild.Configure();EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(15).Ticks.ToString());EditorApplication.isPlaying=true;
        }
        static void Seek(WorkspacePresenter p,long cursor)
        {
            target=cursor;revision=p.Session.SceneRevision;stable=0;
            request=p.Session.SendAsync(new {type="time_request",timeline="message_log_time",t=cursor,mode="paused"},CancellationToken.None);
        }
        static bool Settled(WorkspacePresenter p)=>p.Session.SceneRevision>revision&&p.Session.Timeline.Current.t==target&&!p.Loading&&p.Session.Videos.Count==2&&p.Session.Videos.Configurations.All(config=>p.videos.PresentedPts(config.StreamId)==config.TargetPts);
        static void Update()
        {
            if(!SessionState.GetBool(Active,false))return;
            try
            {
                Require(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0")),"verification timeout at stage "+stage);
                if(!EditorApplication.isPlaying)return;
                if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p!=null&&p.Session!=null&&EditorApplication.timeSinceStartup>=diagnosticAt){
                    diagnosticAt=EditorApplication.timeSinceStartup+10;
                    var state=new{stage,index,target,ready=p.Ready,loading=p.Loading,scene_revision=p.Session.SceneRevision,cursor=p.Session.Timeline.Current.t,error=p.PresentationError,
                        native=p.Session.Videos.Configurations.Select(config=>new{stream=config.StreamId,target=config.TargetPts,presented=p.videos.PresentedPts(config.StreamId),drained=p.videos.Drained(config.StreamId),error=p.videos.DecoderError(config.StreamId)}).ToArray(),
                        images=p.Session.Scene.Representations.Where(entity=>entity.kind=="image").Select(entity=>new{entity.view_id,entity.entity_idx,ids=entity.blob_ids,complete=entity.blob_ids.All(id=>p.images.Get(id)?.Complete==true),presented=p.images.TryPresented(entity.Key,out var id,out _,out _)?(ulong?)id:null}).ToArray()};
                    File.WriteAllText(Path.Combine(Output,"replay-progress.json"),JsonConvert.SerializeObject(state,Formatting.Indented));
                }
                if(p==null||!p.Ready||p.Session?.Blueprint==null)return;
                Require(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation error");
                // Run() triggers a domain reload when entering play mode.
                if(reference==null){reference=JObject.Parse(File.ReadAllText(Path.Combine(Output,"source-reference.json")));cases=(JArray)reference["samples"];}
                if(stage==0)
                {
                    if(p.Loading || p.WorkspacePanels.VisibleViews.Length==0)return;
                    Require(p.Session.MaxVideoPixels>=2304000,"this 1920x1200 recording requires --rerun-xr-max-video-px 2304000 for the two-native/two-JPEG test; the default cap intentionally uses JPEG fallback");
                    RerunXR.Presentation.Editor.VideoDecoderVerification.Verify();RerunXR.Presentation.Editor.VideoRenderingVerification.Verify();
                    foreach(var view in ((JArray)p.Session.Blueprint["views"]).OfType<JObject>())if((string)view["presentation"]!="video_panel")p.WorkspacePanels.SetViewVisible(view["view_id"].Value<uint>(),false);
                    Seek(p,cases[0]["cursor"].Value<long>());stage=1;return;
                }
                if(stage==1)
                {
                    if(!Settled(p)||++stable<8)return;
                    CheckNative(p,(JObject)cases[index]);
                    if(index==0||index==cases.Count-1){Go2ReplayVerification.Capture(p,Path.Combine(Output,"recorded-video-"+index+".png"));}
                    if(++index<cases.Count){Seek(p,cases[index]["cursor"].Value<long>());return;}
                    var first=cases[0]["cursor"].Value<long>()-100_000_000;
                    Seek(p,first+2_345_000_000);stage=2;return;
                }
                if(stage==2)
                {
                    if(!Settled(p)||p.Session.Scene.Representations.Count(entity=>entity.kind=="image"&&(bool?)entity.Parameters["transcoded"]==true)!=2||++stable<12)return;
                    var images=p.Session.Scene.Representations.Where(entity=>entity.kind=="image"&&(bool?)entity.Parameters["transcoded"]==true).ToArray();
                    foreach(var image in images){if(!p.images.TryPresented(image.Key,out var id,out var resource,out var snapshot)||id!=image.blob_ids[0])return;Require(resource.Complete,"partial transcoded texture visible");Require((long)image.Parameters["source_pts"]<=target,"future JPEG source frame");Require(image.rate.delivered_hz==5,"JPEG cap changed");}
                    var panelMotions=images.Select(image=>p.images.PanelChrome(image.Key)?.GetComponent<MotionSystem>()).Concat(p.Session.Scene.Representations.Where(entity=>entity.kind=="video").Select(entity=>p.videos.PanelChrome(entity.Key)?.GetComponent<MotionSystem>()));
                    if(panelMotions.Any(motion=>motion==null||motion.Opacity<.999f||!motion.PoseAtRest))return;
                    Require(images.All(image=>p.images.PanelVisible(image.Key)),"transcoded camera panel is not visible");
                    Require(p.Session.Scene.Representations.Where(entity=>entity.kind=="video").All(entity=>p.videos.PanelVisible(entity.Key)),"native camera panel is not visible");
                    Require(p.Session.SubscribedViews.Count==4 && !p.WorkspacePanels.BrowserVisible && !p.PlotPanels.Any(),"non-video views survived the initialized workspace hide request");
                    PresentationVerification.VerifyPanelSeparation(p);
                    Go2ReplayVerification.Capture(p,Path.Combine(Output,"decoder-limit-fallback.png"));
                    var hidden=p.Session.Scene.Representations.First(entity=>entity.kind=="video");hiddenView=hidden.view_id;hiddenEntity=hidden.entity_idx;retainedStream=p.Session.Videos.Configurations.Single(config=>config.EntityIdx!=hiddenEntity).StreamId;revision=p.Session.SceneRevision;p.WorkspacePanels.SetViewVisible(hiddenView,false);stage=3;return;
                }
                if(stage==3)
                {
                    if(p.Session.SceneRevision<=revision||p.Loading||p.Session.Videos.Count!=2||p.Session.Videos.Configurations.Any(config=>config.EntityIdx==hiddenEntity)||p.videos.VisibleCount!=2)return;
                    Require(p.Session.Videos.Get(retainedStream)!=null,"hiding one panel reset the other source decoder");
                    Require(p.videos.ResidentTextureBytes<=2*1920*1200*3/2,"hidden source GPU texture survived");
                    revision=p.Session.SceneRevision;p.WorkspacePanels.SetViewVisible(hiddenView,true);stage=4;return;
                }
                if(stage==4)
                {
                    if(p.Session.SceneRevision<=revision||p.Loading||p.Session.Videos.Count!=2||p.Session.Videos.Configurations.Any(config=>p.videos.PresentedPts(config.StreamId)!=config.TargetPts))return;
                    p.motion.requested=false;stage=8;return;
                }
                if(stage==8)
                {
                    if(p.motion.Visibility!=WorkspaceVisibility.Hidden||p.Session.Videos.Count!=0)return;
                    Require(p.videos.ResidentTextureBytes==0,"whole-workspace hide retained decoder textures");p.motion.requested=true;stage=9;return;
                }
                if(stage==9)
                {
                    if(p.Loading||p.Session.Videos.Count!=2||p.motion.Opacity<.99f)return;
                    var first=cases[0]["cursor"].Value<long>()-100_000_000;Seek(p,first+200_000_000);stage=5;return;
                }
                if(stage==5)
                {
                    if(!Settled(p))return;
                    playStarted=EditorApplication.timeSinceStartup;startFrames=p.videos.CompletedFrames;request=p.Session.SendAsync(new{type="time_request",mode="playing",speed=1.0},CancellationToken.None);stage=6;return;
                }
                if(stage==6)
                {
                    CheckBounds(p);
                    if(EditorApplication.timeSinceStartup-playStarted<12)return;
                    Require(p.videos.CompletedFrames-startFrames>=20,"recorded playback did not progress");
                    request=p.Session.SendAsync(new{type="time_request",mode="paused"},CancellationToken.None);stage=7;return;
                }
                if(stage==7)
                {
                    Go2ReplayVerification.Capture(p,Path.Combine(Output,"recorded-playback.png"));
                    File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="passed",source=(string)reference["source"],source_sha256=(string)reference["source_sha256"],native_decoders=2,simultaneous_visible_camera_panels=4,source_samples=cases.Count,original_nv12_exact=true,original_pts_exact=true,production_gpu_pixel_checks=pixelChecks,codec_backends=5,color_standards=4,reverse_seeks=true,independent_visibility=true,decoder_limit_jpeg_fallback=true,playback_seconds=12,completed_video_frames=p.videos.CompletedFrames-startFrames,hardware_verified=false},Formatting.Indented));
                    SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_AUTHENTIC_VIDEO_PASS source_PTS_NV12_GPU_panels_seeks_fallback_bounded_playback");EditorApplication.Exit(0);
                }
            }
            catch(Exception error){SessionState.SetBool(Active,false);File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="failed",stage,index,error=error.ToString(),hardware_verified=false},Formatting.Indented));Debug.LogException(error);EditorApplication.Exit(1);}
        }
        static void CheckBounds(WorkspacePresenter p)
        {
            Require(p.Session.Videos.InputSamples<=64&&p.Session.Videos.InputBytes<=16*1024*1024,"encoded credits exceeded");
            Require(p.videos.ResidentTextureBytes<=2*1920*1200*3/2,"video GPU residency exceeded");
            Require(p.LastVideoUploadBytes<=(p.motion.manipulating?2:6)*1024*1024,"video upload allowance exceeded");
        }
        static void CheckNative(WorkspacePresenter p,JObject sample)
        {
            CheckBounds(p);
            foreach(var config in p.Session.Videos.Configurations)
            {
                var entity=p.Session.Scene.Representations.First(value=>value.entity_idx==config.EntityIdx&&value.kind=="video");
                var frame=((JArray)sample["frames"]).OfType<JObject>().Single(value=>((string)entity.Parameters["source_path"]).EndsWith((string)value["topic"],StringComparison.Ordinal));
                Require(config.TargetPts==frame["source_pts"].Value<long>(),"native PTS differs from original protobuf timestamp: "+config.TargetPts+" / "+frame["source_pts"]+" cursor "+target);
                var y=p.videos.PresentedY(config.StreamId);var uv=p.videos.PresentedUV(config.StreamId);Require(y!=null&&uv!=null,"video GPU planes missing");
                using(var sha=SHA256.Create()){
                    var luma=y.GetRawTextureData<byte>().ToArray();var chroma=uv.GetRawTextureData<byte>().ToArray();sha.TransformBlock(luma,0,luma.Length,luma,0);sha.TransformFinalBlock(chroma,0,chroma.Length);
                    Require(BitConverter.ToString(sha.Hash).Replace("-","").ToLowerInvariant()==(string)frame["sha256"],"decoded source NV12 differs from independent FFmpeg frame");
                }
                var material=p.videos.PresentedMaterial(config.StreamId);Require(material.GetInteger("_Matrix")==1&&material.GetInteger("_FullRange")==0,"missing source color metadata did not infer pinned BT.601 limited");
                if(index==0||index==cases.Count-1)CheckPixels(y,material,frame);
            }
        }
        static void CheckPixels(Texture2D y,Material material,JObject referenceFrame)
        {
            var root=new GameObject("Authentic production video pixels",typeof(Canvas));var cameraRoot=new GameObject("Authentic video pixel camera",typeof(Camera));RenderTexture target=null;Texture2D capture=null;
            try
            {
                root.layer=31;var canvas=root.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;root.GetComponent<RectTransform>().sizeDelta=new Vector2(480,300);root.transform.localScale=Vector3.one/480;
                var child=new GameObject("Shared source pixels",typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));child.layer=31;child.transform.SetParent(root.transform,false);var image=child.GetComponent<RawImage>();image.rectTransform.sizeDelta=new Vector2(480,300);image.uvRect=new Rect(0,1,1,-1);image.texture=y;image.material=material;
                var camera=cameraRoot.GetComponent<Camera>();camera.cullingMask=1<<31;camera.orthographic=true;camera.orthographicSize=300f/960;camera.aspect=1.6f;camera.transform.position=new Vector3(0,0,-2);camera.nearClipPlane=.1f;camera.farClipPlane=4;canvas.worldCamera=camera;
                target=new RenderTexture(480,300,24,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;capture=new Texture2D(480,300,TextureFormat.RGBAFloat,false,true);Canvas.ForceUpdateCanvases();camera.Render();var previous=RenderTexture.active;
                try{RenderTexture.active=target;capture.ReadPixels(new Rect(0,0,480,300),0,0);capture.Apply();}finally{RenderTexture.active=previous;}
                foreach(var sample in ((JArray)referenceFrame["gpu_samples"]).OfType<JObject>()){
                    var expected=(JArray)sample["linear_rgb"];var actual=capture.GetPixel((int)sample["x"],(int)sample["y"]);
                    var delta=Mathf.Max(Mathf.Abs(actual.r-(float)expected[0]),Mathf.Abs(actual.g-(float)expected[1]),Mathf.Abs(actual.b-(float)expected[2]));Require(delta<.006f,"authentic production YUV pixel differs from independent original-frame color: "+delta);pixelChecks++;
                }
            }
            finally{cameraRoot.GetComponent<Camera>().targetTexture=null;if(target!=null){target.Release();UnityEngine.Object.DestroyImmediate(target);}foreach(var item in new UnityEngine.Object[]{capture,root,cameraRoot})if(item!=null)UnityEngine.Object.DestroyImmediate(item);}
        }
    }
}
