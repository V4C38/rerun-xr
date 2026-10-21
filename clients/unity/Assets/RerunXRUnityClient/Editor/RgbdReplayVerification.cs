using System;
using System.IO;
using System.Globalization;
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
    /// <summary>Authentic registered TUM replay; reference pixels come from original PNGs through an independent Python oracle.</summary>
    [InitializeOnLoad]
    public static class RgbdReplayVerification
    {
        const string Active="rerunxr.rgbd.real.active",Deadline="rerunxr.rgbd.real.deadline",SavedScale="rerunxr.rgbd.real.savedScale",HadScale="rerunxr.rgbd.real.hadScale";
        static int stage,index,stable,playUpdates,depthUpdates;
        static long revision,target;
        static ulong lastDepth;
        static uint panelView;
        static double playStarted;
        static JObject reference;
        static JArray samples;
        static Task request;
        static string DirectoryPath=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"rgbd");
        static RgbdReplayVerification(){EditorApplication.update+=Update;}
        public static void Run()
        {
            if(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RERUN_XR_TOKEN")))throw new InvalidOperationException("RERUN_XR_TOKEN required");
            Directory.CreateDirectory(DirectoryPath);
            if(!File.Exists(Path.Combine(DirectoryPath,"transport-verification.json")))throw new InvalidOperationException("Run scripts/verify-rgbd-replay.py against the authentic source first");
            File.WriteAllText(Path.Combine(DirectoryPath,"verification.json"),"{\"result\":\"running\",\"hardware_verified\":false}");
            SessionState.SetBool(HadScale,PlayerPrefs.HasKey("rerunxr.workspaceScale"));SessionState.SetFloat(SavedScale,PlayerPrefs.GetFloat("rerunxr.workspaceScale",1));PlayerPrefs.DeleteKey("rerunxr.workspaceScale");
            EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(12).Ticks.ToString());EditorApplication.isPlaying=true;
        }
        static ulong U64(JToken token)=>ulong.Parse(token.ToString(Formatting.None),CultureInfo.InvariantCulture);
        static void Require(bool value,string message){if(!value)throw new InvalidOperationException("Authentic RGB-D: "+message);}
        static void Restore(){if(SessionState.GetBool(HadScale,false))PlayerPrefs.SetFloat("rerunxr.workspaceScale",SessionState.GetFloat(SavedScale,1));else PlayerPrefs.DeleteKey("rerunxr.workspaceScale");}
        static void Seek(WorkspacePresenter p,long cursor)
        {
            revision=p.Session.SceneRevision;target=cursor;stable=0;
            request=p.Session.SendAsync(new{type="time_request",timeline="recording",t=cursor,mode="paused"},CancellationToken.None);
        }
        static bool Settled(WorkspacePresenter p)=>p.Session.SceneRevision>revision&&p.Session.Timeline.Current.t==target&&!p.Loading&&p.motion.ContentReady&&p.motion.Opacity>.999f;
        static void Update()
        {
            if(!SessionState.GetBool(Active,false))return;
            try
            {
                if(DateTime.UtcNow.Ticks>long.Parse(SessionState.GetString(Deadline,"0")))throw new TimeoutException("Authentic RGB-D Unity verification timed out at stage "+stage);
                if(!EditorApplication.isPlaying)return;
                if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p==null)return;
                Require(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation error");
                if(!p.Ready||p.Session?.ActiveTimeline==null)return;
                if(stage==0)
                {
                    reference=JObject.Parse(File.ReadAllText(Path.Combine(DirectoryPath,"transport-verification.json")));Require((string)reference["result"]=="passed","source transport acceptance missing");samples=(JArray)reference["samples"];
                    RerunXR.Presentation.Editor.DepthPaletteVerification.Verify();RerunXR.Presentation.Editor.DepthScalarVerification.Verify();RerunXR.Presentation.Editor.DepthPanelRenderingVerification.Verify();DepthVerification.Golden();RerunXR.Presentation.Editor.DepthCloudRenderingVerification.Verify();
                    panelView=((JArray)p.Session.Blueprint["views"]).OfType<JObject>().Single(v=>(string)v["presentation"]=="depth_panel")["view_id"].Value<uint>();
                    Seek(p,samples[0]["cursor"].Value<long>());stage=1;return;
                }
                if(stage==1)
                {
                    if(!Settled(p)||p.depths.Visible.Count!=1||p.depths.Visible[0].ColorTexture==null||++stable<12)return;
                    VerifySample(p,(JObject)samples[index]);
                    if(index==0||index==samples.Count/2)VerifyRenderedCloud(p,(JObject)samples[index]);
                    if(index==0||index==samples.Count/2||index==samples.Count-1)Go2ReplayVerification.Capture(p,Path.Combine(DirectoryPath,"registered-replay-"+index+".png"));
                    if(++index<samples.Count){Seek(p,samples[index]["cursor"].Value<long>());return;}
                    revision=p.Session.SceneRevision;p.WorkspacePanels.SetViewVisible(panelView,false);stage=2;return;
                }
                if(stage==2)
                {
                    if(p.Session.SceneRevision<=revision||p.Loading||p.depthPanels.VisibleCount!=0)return;
                    Require(p.depths.Visible.Count==1&&p.depths.Visible[0].ColorTexture!=null,"hiding scalar panel hid registered cloud");
                    revision=p.Session.SceneRevision;p.WorkspacePanels.SetViewVisible(panelView,true);stage=3;return;
                }
                if(stage==3)
                {
                    if(p.Session.SceneRevision<=revision||p.Loading||p.depthPanels.VisibleCount!=1)return;
                    revision=p.Session.SceneRevision;p.WorkspacePanels.SetViewVisible(0,false);stage=4;return;
                }
                if(stage==4)
                {
                    if(p.Session.SceneRevision<=revision||p.Loading||p.depths.Visible.Count!=0||p.depthPanels.VisibleCount!=1)return;
                    Go2ReplayVerification.Capture(p,Path.Combine(DirectoryPath,"depth-panel-independent.png"));
                    revision=p.Session.SceneRevision;p.WorkspacePanels.SetViewVisible(0,true);stage=5;return;
                }
                if(stage==5)
                {
                    if(p.Session.SceneRevision<=revision||p.Loading||p.depths.Visible.Count!=1||p.depths.Visible[0].ColorTexture==null)return;
                    p.motion.requested=false;stage=6;return;
                }
                if(stage==6)
                {
                    if(p.motion.Visibility!=WorkspaceVisibility.Hidden)return;
                    Require(p.points.Residency.Depth(p.depths.Visible.Single().Blob)!=null,"hide discarded shared depth resource");
                    p.Show();Seek(p,samples[0]["cursor"].Value<long>());stage=7;return;
                }
                if(stage==7)
                {
                    if(!Settled(p)||p.depths.Visible.Count!=1||p.depths.Visible[0].ColorTexture==null)return;
                    VerifySample(p,(JObject)samples[0]);
                    request=p.Session.SendAsync(new{type="time_request",timeline="recording",t=samples[1]["cursor"].Value<long>(),mode="playing",speed=1},CancellationToken.None);
                    playStarted=Time.realtimeSinceStartupAsDouble;revision=p.Session.SceneRevision;stage=8;return;
                }
                if(stage==8)
                {
                    if(p.Session.SceneRevision!=revision){playUpdates++;revision=p.Session.SceneRevision;}
                    foreach(var cloud in p.depths.Visible){if(cloud.Blob!=lastDepth&&p.points.Residency.Depth(cloud.Blob)!=null&&cloud.ColorTexture!=null){depthUpdates++;lastDepth=cloud.Blob;}}
                    Require(p.Session.Blobs.Bytes<=256L*1024*1024&&p.images.ResidentPixels<=16_777_216&&p.images.StagingBytes<=16L*1024*1024,"playback resource bound exceeded");
                    if(Time.realtimeSinceStartupAsDouble-playStarted<15)return;
                    Require(playUpdates>=20&&depthUpdates>=15,$"insufficient sustained updates {playUpdates}/{depthUpdates}");
                    Go2ReplayVerification.Capture(p,Path.Combine(DirectoryPath,"registered-playback.png"));
                    Seek(p,samples[0]["cursor"].Value<long>());stage=9;return;
                }
                if(stage==9)
                {
                    if(!Settled(p)||p.depths.Visible.Count!=1||p.depths.Visible[0].ColorTexture==null)return;
                    VerifySample(p,(JObject)samples[0]);
                    foreach(var name in new[]{"RerunXR/Depth","RerunXR/DepthPanel"}){var shader=Shader.Find(name);Require(shader!=null&&!ShaderUtil.GetShaderMessages(shader).Any(m=>m.severity==UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error),"shader failed "+name);}
                    File.WriteAllText(Path.Combine(DirectoryPath,"verification.json"),JsonConvert.SerializeObject(new{result="passed",recording=Path.GetFileName((string)reference["recording"]),source_sha256=(string)reference["recording_sha256"],source_samples=samples.Count,depth_hz=5,registered_camera_local=true,exact_gpu_payload=true,source_representative_pixels=true,gpu_backprojection=true,registered_rgb_pixels=true,shared_cloud_panel_buffer=true,independent_panel_visibility=true,reverse_seeks=true,sustained_playback_seconds=15,scene_updates=playUpdates,completed_depth_frames=depthUpdates,pinned_colormaps=12,typed_scalar_formats=11,hardware_verified=false},Formatting.Indented));
                    Restore();SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_AUTHENTIC_RGBD_PASS");EditorApplication.Exit(0);
                }
            }
            catch(Exception error){Restore();SessionState.SetBool(Active,false);File.WriteAllText(Path.Combine(DirectoryPath,"verification.json"),JsonConvert.SerializeObject(new{result="failed",stage,error=error.ToString(),hardware_verified=false}));Debug.LogException(error);EditorApplication.Exit(1);}
        }
        static void VerifyRenderedCloud(WorkspacePresenter p,JObject sample)
        {
            var root=new GameObject("Authentic isolated cloud camera",typeof(Camera));var camera=root.GetComponent<Camera>();camera.CopyFrom(p.view);camera.transform.SetPositionAndRotation(p.view.transform.position,p.view.transform.rotation);camera.cullingMask=1<<31;camera.aspect=4f/3;camera.clearFlags=CameraClearFlags.SolidColor;var clear=new Color(.123f,.456f,.789f,1);camera.backgroundColor=clear;
            var target=new RenderTexture(1600,1200,24,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;var capture=new Texture2D(1600,1200,TextureFormat.RGBAFloat,false,true);var layer=p.depths.RenderLayer;var previousCamera=p.depths.RenderCamera;
            try
            {
                p.depths.RenderLayer=31;p.depths.RenderCamera=camera;p.depths.SendMessage("LateUpdate");camera.Render();var active=RenderTexture.active;try{RenderTexture.active=target;capture.ReadPixels(new Rect(0,0,1600,1200),0,0);capture.Apply();}finally{RenderTexture.active=active;}
                var cloud=p.depths.Visible.Single();var matrix=p.points.transform.localToWorldMatrix*p.points.wireToUnity*Matrix4x4.Translate(-p.points.recordingCenter);var candidates=0;var matched=0;
                foreach(var entry in ((JArray)sample["gpu_samples"]).OfType<JObject>())
                {
                    if(entry["raw"].Value<int>()==0)continue;var rgb=(JArray)entry["rgb"];var expected=new Color(rgb[0].Value<float>()/255,rgb[1].Value<float>()/255,rgb[2].Value<float>()/255,1).linear;if(expected.r+expected.g+expected.b<.15f)continue;
                    var rdf=(JArray)entry["rdf"];var point=matrix.MultiplyPoint3x4(new Vector3(rdf[0].Value<float>(),rdf[1].Value<float>(),rdf[2].Value<float>()));var screen=camera.WorldToViewportPoint(point);if(screen.z<=0||screen.x<.01f||screen.x>.99f||screen.y<.01f||screen.y>.99f)continue;candidates++;
                    var found=false;var x=Mathf.RoundToInt(screen.x*1600);var y=Mathf.RoundToInt(screen.y*1200);
                    for(var dy=-3;dy<=3&&!found;dy++)for(var dx=-3;dx<=3;dx++){var actual=capture.GetPixel(x+dx,y+dy);var distance=(actual.r-expected.r)*(actual.r-expected.r)+(actual.g-expected.g)*(actual.g-expected.g)+(actual.b-expected.b)*(actual.b-expected.b);if(distance<.012f&&Mathf.Abs(actual.b-clear.b)>.08f){found=true;break;}}
                    if(found)matched++;
                }
                var pixels=capture.GetPixels();var actualClear=capture.GetPixel(0,0);var drawn=pixels.Count(color=>Mathf.Abs(color.r-actualClear.r)+Mathf.Abs(color.g-actualClear.g)+Mathf.Abs(color.b-actualClear.b)>.03f);
                var preview=new Texture2D(1600,1200,TextureFormat.RGB24,false);try{preview.SetPixels(pixels.Select(color=>color.gamma).ToArray());preview.Apply();File.WriteAllBytes(Path.Combine(DirectoryPath,"cloud-isolated-"+sample["depth_time"]+".png"),preview.EncodeToPNG());}finally{UnityEngine.Object.DestroyImmediate(preview);}
                Debug.Log($"RGBD_DRAW_DIAGNOSTIC matched={matched}/{candidates} pixels={drawn} actualScale={p.motion.transform.lossyScale} targetScale={p.motion.targetScale:R} root={p.motion.transform.position} center={p.points.recordingCenter} bounds={string.Join(",",cloud.Projection.bounds_min)}..{string.Join(",",cloud.Projection.bounds_max)} scene={p.depths.material.GetMatrix("_Scene")}");
                Require(candidates>=3&&matched>=3&&drawn>100,"actual cloud production draw did not match projected original RGB pixels: "+matched+"/"+candidates+" drawn "+drawn);
                Debug.Log("RERUN_XR_AUTHENTIC_RGBD_DRAW_PASS pixels="+drawn+" matched_source_colors="+matched);
            }
            finally{p.depths.RenderLayer=layer;p.depths.RenderCamera=previousCamera;camera.targetTexture=null;target.Release();UnityEngine.Object.DestroyImmediate(capture);UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(root);}
        }
        static void VerifySample(WorkspacePresenter p,JObject sample)
        {
            PresentationVerification.VerifyPanelSeparation(p);
            var cloud=p.depths.Visible.Single();var resource=p.points.Residency.Depth(cloud.Blob);Require(resource!=null&&resource.Tile.Format==2,"typed depth resource missing");
            Require(cloud.Blob==U64(sample["depth_id"]),"depth immutable identity");
            var panel=p.Session.Scene.Representations.Single(e=>e.kind=="depth_panel");Require(panel.entity_idx==cloud.Entity.EntityIndex&&panel.blob_ids[0]==cloud.Blob,"panel changed source identity");
            Require(p.depthPanels.PanelVisible(panel.Key)&&ReferenceEquals(resource,p.depthPanels.PanelResource(panel.Key)),"cloud/panel did not share completed GPU buffer");
            var words=new uint[resource.Tile.Header.PayloadLength/4];resource.Buffer.GetData(words);var bytes=new byte[words.Length*4];Buffer.BlockCopy(words,0,bytes,0,bytes.Length);Require(bytes.SequenceEqual(resource.Tile.Frame.Skip(24)),"incremental GPU upload changed source bytes");
            var colorId=U64(cloud.Source.Parameters["color_blob_id"]);Require(colorId==U64(sample["color_id"])&&p.images.Get(colorId)?.Texture==cloud.ColorTexture,"cloud did not bind exact paired texture");
            var expected=((JArray)sample["gpu_samples"]).OfType<JObject>().ToArray();var pixels=expected.Select(e=>e["pixel"].Value<uint>()).ToArray();
            var shader=AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/RerunXRUnityClient/Editor/RgbdReplayVerification.compute");Require(shader!=null,"registered GPU verification shader missing");
            using(var indices=new ComputeBuffer(pixels.Length,4))using(var positions=new ComputeBuffer(pixels.Length,16))using(var colors=new ComputeBuffer(pixels.Length,16))
            {
                indices.SetData(pixels);var kernel=shader.FindKernel("Verify");DepthGpu.Bind(shader,kernel,resource);shader.SetInt("_Count",pixels.Length);shader.SetBuffer(kernel,"_Pixels",indices);shader.SetBuffer(kernel,"_Positions",positions);shader.SetBuffer(kernel,"_Colors",colors);shader.SetTexture(kernel,"_Color",cloud.ColorTexture);
                var projection=cloud.Projection;shader.SetVector("_Intrinsics",new Vector4(projection.intrinsics[0],projection.intrinsics[1],projection.intrinsics[2],projection.intrinsics[3]));shader.SetMatrix("_CameraToRoot",DepthCloudRenderer.Matrix(projection.root_from_rdf));shader.SetVector("_Sample",new Vector4(projection.sample_origin[0],projection.sample_origin[1],projection.sample_stride,0));shader.SetVector("_SourceSize",new Vector4(projection.source_resolution[0],projection.source_resolution[1],0,0));shader.Dispatch(kernel,(pixels.Length+63)/64,1,1);
                var actualPositions=new Vector4[pixels.Length];var actualColors=new Vector4[pixels.Length];positions.GetData(actualPositions);colors.GetData(actualColors);
                for(var i=0;i<pixels.Length;i++)
                {
                    var raw=expected[i]["raw"].Value<ushort>();Require(resource.Tile.Value((int)pixels[i])==raw&&resource.Tile.SourceIndex((int)pixels[i])==expected[i]["source_index"].Value<uint>(),"independent original PNG scalar/pixel mismatch");
                    if(raw==0)Require(actualPositions[i]==Vector4.zero,"zero sample emitted a cloud point");else {var rdf=(JArray)expected[i]["rdf"];var wanted=new Vector4(rdf[0].Value<float>(),rdf[1].Value<float>(),rdf[2].Value<float>(),1);Require((actualPositions[i]-wanted).sqrMagnitude<.0000001f,"GPU calibration/source coordinate mismatch "+pixels[i]);}
                    var rgb=(JArray)expected[i]["rgb"];var color=new Color(rgb[0].Value<float>()/255,rgb[1].Value<float>()/255,rgb[2].Value<float>()/255,1).linear;Require((actualColors[i]-new Vector4(color.r,color.g,color.b,1)).sqrMagnitude<.00004f,"GPU registered source color mismatch "+pixels[i]+" actual "+actualColors[i]+" expected "+color);
                }
            }
        }
    }
}
