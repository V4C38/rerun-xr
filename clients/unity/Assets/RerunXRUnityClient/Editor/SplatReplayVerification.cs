#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Genuine CC0 1.935M cactus, original-byte oracle and production
    /// rendering. Synthetic projection/sort supplements remain explicitly distinct.</summary>
    [InitializeOnLoad] public static class SplatReplayVerification
    {
        const string Active="rerunxr.splats.active",Deadline="rerunxr.splats.deadline";
        static int stage,stable,samples,pixels;static long revision,maximumBytes;static uint source;static string resourceKey;static Task request;static double started;static JObject proof;static int rendered;
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")??throw new InvalidOperationException("RERUN_XR_BUILDS required"),"splats");
        static SplatReplayVerification(){EditorApplication.update+=Update;}
        public static void Run()
        {
            Directory.CreateDirectory(Output);proof=JObject.Parse(File.ReadAllText(Path.Combine(Output,"transport-verification.json")));Require((string)proof["result"]=="passed"&&(bool)proof["authentic"]&&(int)proof["source_count"]>=1000000,"Missing authentic original-source transport proof");
            WalkingSkeletonBuild.Configure();var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();Require(p!=null&&p.splats!=null,"Builder omitted splat renderer");p.PublishSplatView=false;EditorUtility.SetDirty(p);SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(15).Ticks.ToString());File.WriteAllText(Path.Combine(Output,"verification.json"),"{\"result\":\"running\",\"hardware_verified\":false}");EditorApplication.isPlaying=true;
        }
        static bool Settled(WorkspacePresenter p,int count,int degree)=>p.Session.SceneRevision>revision&&!p.Loading&&p.motion.ContentReady&&p.splats.Visible.Count==1&&p.splats.Visible[0].Parameters.delivered_splats==count&&p.splats.Visible[0].Parameters.delivered_degree==degree;
        static bool Click(WorkspacePresenter p,Rect rect){var canvas=p.WorkspacePanels.GetComponentsInChildren<Canvas>(true).Single(c=>c.name=="Recorded entity browser");var point=canvas.transform.TransformPoint(rect.center);var ray=new Ray(point-canvas.transform.forward*.1f,canvas.transform.forward);if(!p.WorkspacePanels.RaycastDistance(ray,out _))return false;p.WorkspacePanels.Pointer(ray,true,true);p.WorkspacePanels.Release();return true;}
        static void Update()
        {
            if(!SessionState.GetBool(Active,false))return;
            try{
                Require(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0")),"Timed out at stage "+stage);if(!EditorApplication.isPlaying)return;if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p!=null)Require(string.IsNullOrEmpty(p.PresentationError),p.PresentationError);if(p==null||!p.Ready||p.Session==null||p.splats?.Residency==null)return;Require(string.IsNullOrEmpty(p.PresentationError),p.PresentationError);p.PublishSplatView=false;
                var owner=p.splats.Residency;maximumBytes=Math.Max(maximumBytes,owner.AllocatedBytes);Require(owner.AllocatedBytes<=p.SplatGpuBytes,"Aggregate splat residency exceeded acknowledgement");Require(p.LastSplatUploadBytes+p.LastVolumeUploadBytes<=6*1024*1024,"Transparent class uploads exceeded aggregate transfer allowance");
                if(stage==0){if(p.Loading||p.splats.Visible.Count!=1||++stable<8)return;RerunXR.Presentation.Editor.SplatRenderingVerification.Verify();RerunXR.Presentation.Editor.SplatRenderingVerification.VerifySortAndGraphics();proof=JObject.Parse(File.ReadAllText(Path.Combine(Output,"transport-verification.json")));VerifyOriginal(p);ProductionPixels(p);Capture(p,"cactus-million.png");var cloud=p.splats.Visible[0];source=cloud.Entity.entity_idx;resourceKey=cloud.ResourceKey;p.SetSelection(cloud.Entity.Key);stable=0;stage=1;return;}
                if(stage==1){if(!p.WorkspacePanels.SplatControlsVisible||++stable<8)return;revision=p.Session.SceneRevision;if(!Click(p,ReplayWorkspacePanels.SplatDensityMinusRect))return;stage=2;return;}
                if(stage==2){if(!Settled(p,875000,0))return;Require(p.Session.Scene.MaximumSplats==875000,"Density UI did not receive authoritative acknowledgement");revision=p.Session.SceneRevision;if(!Click(p,ReplayWorkspacePanels.SplatDegreePlusRect))return;stage=3;return;}
                if(stage==3){if(!Settled(p,875000,1))return;Require(p.Session.Scene.MaximumSplatDegree==1,"SH UI did not receive authoritative acknowledgement");ProductionPixels(p);revision=p.Session.SceneRevision;if(!Click(p,ReplayWorkspacePanels.SplatDegreeMinusRect))return;stage=4;return;}
                if(stage==4){if(!Settled(p,875000,0))return;revision=p.Session.SceneRevision;if(!Click(p,ReplayWorkspacePanels.SplatDensityPlusRect))return;stage=5;return;}
                if(stage==5){if(!Settled(p,1000000,0))return;VerifyOriginal(p);p.WorkspacePanels.SetSourceVisible(source,false);stage=6;return;}
                if(stage==6){if(p.Loading||p.splats.Visible.Count!=0)return;Require(!p.WorkspacePanels.SourceVisible(source),"Source eye did not hide splat presentation");Require(owner.Get(resourceKey)!=null,"Hiding discarded shared immutable geometry");p.WorkspacePanels.SetSourceVisible(source,true);stage=7;return;}
                if(stage==7){if(p.Loading||p.splats.Visible.Count!=1)return;VerifyOriginal(p);p.motion.requested=false;stage=8;return;}
                if(stage==8){if(p.motion.Visibility!=WorkspaceVisibility.Hidden)return;Require(owner.Get(resourceKey)!=null,"Workspace hide discarded resident splats");p.Show();stable=0;stage=9;return;}
                if(stage==9){if(p.Loading||p.motion.Opacity<.99f||++stable<8)return;ProductionPixels(p);Capture(p,"cactus-restored.png");started=Time.realtimeSinceStartupAsDouble;stage=10;return;}
                if(stage==10){if(Time.realtimeSinceStartupAsDouble-started<8)return;Require(p.splats.DrawnSplats==1000000,"Visible million-splat production draw did not persist");Require(owner.ResourceCount<=4&&owner.SortCount<=2,"Completed density/SH transitions leaked unbounded resources");Finish(p);}
            }catch(Exception error){SessionState.SetBool(Active,false);File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="failed",["stage"]=stage,["error"]=error.ToString(),["hardware_verified"]=false}.ToString());Debug.LogException(error);EditorApplication.Exit(1);}
        }
        static void VerifyOriginal(WorkspacePresenter p)
        {
            var cloud=p.splats.Visible.Single();Require(cloud.Parameters.source_splats==(long)proof["source_count"]&&cloud.Parameters.delivered_splats==1000000&&cloud.Parameters.static_data,"Genuine source count/static semantics changed");var expected=(JObject)((JArray)proof["samples"])[0];var ids=((JArray)expected["blob_ids"]).Select(StrictJson.Unsigned64).ToArray();Require(cloud.Blobs.SequenceEqual(ids),"Presented paused source differs from independently verified wire epoch");
            var oracle=JObject.Parse(File.ReadAllText(Path.Combine(Output,"authentic-source-proof.json")));var resource=p.splats.Residency.Get(cloud.ResourceKey);Require(resource!=null&&resource.Complete,"Incomplete source was presented");var read=AsyncGPUReadback.Request(resource.Raw);read.WaitForCompletion();Require(!read.hasError,"Authentic raw GPU resource readback failed");var data=read.GetData<byte>().ToArray();
            foreach(var sample in (JArray)oracle["samples"]){int tile=(int)sample["tile"],local=(int)sample["local_index"],offset=0;for(int t=0;t<tile;t++)offset+=resource.Tiles[t].Header.PayloadLength;var meta=resource.Tiles[tile];int at=offset+56+local*24;for(int axis=0;axis<3;axis++){float value=meta.Minimum[axis]+BitConverter.ToUInt16(data,at+axis*2)*meta.Quantization[axis];Require(Math.Abs(value-(float)sample["original_position"][axis])<=meta.Quantization[axis]*.502f+1e-5f,"Original PLY center differs from production GPU source");Require(Math.Abs(VolumeTile.Half(BitConverter.ToUInt16(data,at+8+axis*2))-(float)sample["wire_scale"][axis])<1e-8f,"Original covariance scale differs from GPU");}for(int c=0;c<4;c++)Require(data[at+20+c]==(byte)sample["rgba"][c],"Original color/opacity differs from GPU source");samples++;}
        }
        static void ProductionPixels(WorkspacePresenter p)
        {
            var renderer=p.splats;var layer=renderer.RenderLayer;var previous=renderer.RenderCamera;var cloud=renderer.Visible.Single();var low=cloud.Entity.Parameters["fit_bounds_min"].ToObject<float[]>();var high=cloud.Entity.Parameters["fit_bounds_max"].ToObject<float[]>();var matrix=p.points.transform.localToWorldMatrix*p.points.wireToUnity*Matrix4x4.Translate(-p.points.recordingCenter);var center=matrix.MultiplyPoint3x4(new Vector3((low[0]+high[0])*.5f,(low[1]+high[1])*.5f,(low[2]+high[2])*.5f));float extent=matrix.MultiplyVector(new Vector3(high[0]-low[0],high[1]-low[1],high[2]-low[2])).magnitude;extent=Mathf.Max(.01f,extent);
            var root=new GameObject("Authentic cactus isolated production camera",typeof(Camera));var camera=root.GetComponent<Camera>();camera.transform.position=center+new Vector3(.15f,.1f,-1).normalized*extent*1.4f;camera.transform.LookAt(center);camera.fieldOfView=55;camera.aspect=1;camera.nearClipPlane=.001f;camera.farClipPlane=Mathf.Max(100,extent*10);camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;camera.cullingMask=1<<30;var rt=new RenderTexture(512,512,24,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);rt.Create();var image=new Texture2D(512,512,TextureFormat.RGBAFloat,false,true);
            try{camera.targetTexture=rt;renderer.RenderLayer=30;renderer.RenderCamera=camera;renderer.SendMessage("LateUpdate");camera.Render();var old=RenderTexture.active;try{RenderTexture.active=rt;image.ReadPixels(new Rect(0,0,512,512),0,0);image.Apply();}finally{RenderTexture.active=old;}int count=image.GetPixels().Count(c=>c.r+c.g+c.b>.025f);File.WriteAllBytes(Path.Combine(Output,"cactus-isolated-"+stage+".png"),image.EncodeToPNG());Require(count>1000,"Genuine cactus produced no meaningful production pixels");pixels+=count;rendered=renderer.DrawnSplats;
            }finally{renderer.RenderLayer=layer;renderer.RenderCamera=previous;camera.targetTexture=null;UnityEngine.Object.DestroyImmediate(image);rt.Release();UnityEngine.Object.DestroyImmediate(rt);UnityEngine.Object.DestroyImmediate(root);}
        }
        static void Capture(WorkspacePresenter p,string filename){var camera=p.view;var old=camera.targetTexture;var rt=RenderTexture.GetTemporary(1200,900,24,RenderTextureFormat.ARGB32);var image=new Texture2D(1200,900,TextureFormat.RGB24,false);try{camera.targetTexture=rt;p.splats.SendMessage("LateUpdate");camera.Render();var prior=RenderTexture.active;RenderTexture.active=rt;image.ReadPixels(new Rect(0,0,1200,900),0,0);image.Apply();RenderTexture.active=prior;File.WriteAllBytes(Path.Combine(Output,filename),image.EncodeToPNG());}finally{camera.targetTexture=old;RenderTexture.ReleaseTemporary(rt);UnityEngine.Object.DestroyImmediate(image);}}
        static void Finish(WorkspacePresenter p){SessionState.SetBool(Active,false);File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="passed",["authentic"]=true,["synthetic"]=false,["hardware_verified"]=false,["source_splats"]=(long)proof["source_count"],["rendered_splats"]=rendered,["gpu_original_samples"]=samples,["production_pixels"]=pixels,["maximum_resident_bytes"]=maximumBytes,["density_and_sh_ui_acknowledged"]=true,["hidden_shared_resource_retained"]=true,["final_cursor"]=p.Session.Timeline.Current.t}.ToString());Debug.Log("AUTHENTIC_SPLAT_UNITY_PASS");EditorApplication.Exit(0);}
        static void Require(bool value,string why){if(!value)throw new InvalidOperationException("Authentic splats: "+why);}
    }
}
#endif
