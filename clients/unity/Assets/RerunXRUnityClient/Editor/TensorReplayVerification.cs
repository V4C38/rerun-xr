#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Genuine MRI through ordinary SDK recording, recorded views, wire, GPU and pointer controls.</summary>
    [InitializeOnLoad]
    public static class TensorReplayVerification
    {
        const string Active="rerunxr.tensors.active",Deadline="rerunxr.tensors.deadline";
        static int stage,index,stable,snapshots,gpuChecks,pixels;static long revision,target,peak,uploaded,styleBytes;static Task request;static double playbackStart;static float expectedGamma;
        static JArray cases;static readonly HashSet<ulong> playback=new HashSet<ulong>();
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"tensors");
        static TensorReplayVerification(){EditorApplication.update+=Update;}
        public static void Run(){var proof=JObject.Parse(File.ReadAllText(Path.Combine(Output,"transport-verification.json")));Need((string)proof["result"]=="passed"&&(bool)proof["authentic"]&&!(bool)proof["synthetic"],"Authentic MRI wire proof required");WalkingSkeletonBuild.Configure();SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(8).Ticks.ToString());EditorApplication.isPlaying=true;}
        static void Need(bool value,string reason){if(!value)throw new InvalidOperationException("Authentic Tensor: "+reason);}
        static void Seek(WorkspacePresenter p,long cursor){revision=p.Session.SceneRevision;target=cursor;stable=0;request=p.Session.SendAsync(new{type="time_request",timeline="capture",t=cursor,mode="paused"},CancellationToken.None);}
        static bool Settled(WorkspacePresenter p)=>p.Session.SceneRevision>revision&&p.Session.Timeline.Current.t==target&&!p.Loading&&p.motion.ContentReady&&p.motion.Opacity>=.999f&&p.TensorPanels.Count()==4&&p.TensorPanels.All(panel=>panel.Interactive);
        static void Update()
        {
            if(!SessionState.GetBool(Active,false))return;
            try{
                if(DateTime.UtcNow.Ticks>long.Parse(SessionState.GetString(Deadline,"0")))throw new TimeoutException("Tensor replay stage "+stage);
                if(!EditorApplication.isPlaying)return;if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p==null)return;Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"Presentation failed");if(!p.Ready||p.Session?.ActiveTimeline==null)return;
                if(p.TensorResources!=null){peak=Math.Max(peak,p.TensorResources.ResidentBytes);Need(peak<=TensorResidency.MaximumBytes&&p.LastTensorUploadBytes<=1024*1024,"GPU residency/aggregate upload exceeded bounds");}
                if(stage==0){cases=(JArray)JObject.Parse(File.ReadAllText(Path.Combine(Output,"transport-verification.json")))["samples"];Seek(p,cases[0]["cursor"].Value<long>());stage=1;return;}
                if(stage==1){if(!Settled(p)||++stable<5)return;Verify(p,(JObject)cases[index]);if(index==0){ProductionPixels(p);Capture(p,"mri-orthogonal-panels.png");}if(++index<7){Seek(p,cases[index]["cursor"].Value<long>());return;}
                    var expected=(JObject)((JArray)cases[7]["tensors"]).First(t=>(string)t["path"]=="/mri/t1"&&t["view_id"].Value<uint>()==p.TensorPanels.First(panel=>(string)panel.Entity.Parameters["view_name"]=="T1 axial").ViewId);var panel=p.TensorPanels.Single(panel=>panel.ViewId==expected["view_id"].Value<uint>());var controls=panel.Parameters.Controls();var selection=(JObject)expected["selection"].DeepClone();selection.Remove("source_width");selection.Remove("source_height");controls["selection"]=selection;controls["gamma"]=expected["gamma"].DeepClone();controls["colormap"]=expected["colormap"].DeepClone();controls["filter"]=expected["filter"].DeepClone();revision=p.Session.SceneRevision;stable=0;request=p.Session.SendAsync(new{type="tensor_slice_request",view_id=panel.ViewId,entity_idx=panel.Entity.entity_idx,controls},CancellationToken.None);stage=2;return;}
                if(stage==2){if(!Settled(p)||++stable<5)return;Verify(p,(JObject)cases[7]);Capture(p,"mri-slice-controls.png");var panel=p.TensorPanels.First(panel=>(string)panel.Entity.Parameters["view_name"]=="T1 axial");var controls=panel.Parameters.Controls();var dimension=((JObject)controls["selection"]["indices"]).Properties().First().Name;controls["selection"]["indices"][dimension]=999999;request=p.Session.SendAsync(new{type="tensor_slice_request",view_id=panel.ViewId,entity_idx=panel.Entity.entity_idx,controls},CancellationToken.None);stage=3;return;}
                if(stage==3){Seek(p,0);stage=4;return;}
                if(stage==4){if(!Settled(p)||++stable<5)return;Verify(p,(JObject)cases[8]);var panel=p.TensorPanels.First(panel=>(string)panel.Entity.Parameters["view_name"]=="T1 axial");Need(panel.Interactive,"Tensor pointer controls unavailable");expectedGamma=panel.Parameters.Gamma*1.25f;revision=p.Session.SceneRevision;styleBytes=p.TensorResources.TotalUploadBytes;var point=panel.transform.TransformPoint((Vector3)TensorPanelRenderer.GammaIncreaseRect.center);var ray=new Ray(point-panel.transform.forward*.2f,panel.transform.forward);var input=UnityEngine.Object.FindFirstObjectByType<TimelinePointerInput>();Need(input!=null,"Shared pointer input missing");input.SubmitRay(ray,true);Need(panel.Captured,"Nearest panel pointer was not routed to Tensor controls");input.SubmitRay(ray,false);stage=5;return;}
                if(stage==5){if(!Settled(p))return;var panel=p.TensorPanels.First(panel=>(string)panel.Entity.Parameters["view_name"]=="T1 axial");/* Source selection also returns a scene; wait for the actual requested style fact. The existing deadline still fails a missing control acknowledgement. */if(Math.Abs(panel.Parameters.Gamma-expectedGamma)>=.0001)return;Need(Math.Abs(panel.Parameters.Gamma-expectedGamma)<.0001,"Pointer gamma control did not round-trip");Need(p.TensorResources.TotalUploadBytes==styleBytes,"Style-only control reuploaded immutable scalar data");request=p.Session.SendAsync(new{type="time_request",timeline="capture",t=0,mode="playing",speed=1},CancellationToken.None);playbackStart=Time.realtimeSinceStartupAsDouble;stage=6;return;}
                if(stage==6){foreach(var panel in p.TensorPanels.Where(panel=>(string)panel.Entity.Parameters["entity_path"]=="/mri/bold"))playback.Add(panel.Resource.Tile.Header.BlobId);if(Time.realtimeSinceStartupAsDouble-playbackStart<11)return;Need(playback.Count>=4,"Changing authentic BOLD epochs stalled; distinct="+playback.Count+", cursor="+p.Session.Timeline.Current.t+", mode="+p.Session.Timeline.Current.mode+", revision="+p.Session.SceneRevision+", loading="+p.Loading+", presented="+string.Join(",",p.TensorPanels.Select(panel=>(string)panel.Entity.Parameters["entity_path"]+":"+(string)panel.Entity.Parameters["source_sample_time"])));uploaded=p.TensorResources.TotalUploadBytes;Capture(p,"mri-tensor-playback.png");Seek(p,0);stage=7;return;}
                if(stage==7){if(!Settled(p))return;p.SendMessage("ResetTensors");Need(!p.TensorPanels.Any()&&p.TensorResources.ResidentBytes==0,"Tensor reset leaked panels/GPU resources");SessionState.SetBool(Active,false);File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="passed",["authentic"]=true,["synthetic"]=false,["hardware_verified"]=false,["snapshots"]=snapshots,["exact_gpu_scalar_checks"]=gpuChecks,["isolated_brain_pixels"]=pixels,["playback_bold_epochs"]=playback.Count,["maximum_gpu_bytes"]=peak,["uploaded_bytes"]=uploaded,["pointer_gamma_roundtrip"]=true,["style_reuses_scalar_buffer"]=true,["reset_disposed"]=true,["final_cursor"]=p.Session.Timeline.Current.t}.ToString());Debug.Log("AUTHENTIC_TENSOR_UNITY_PASS");EditorApplication.Exit(0);}
            }catch(Exception error){SessionState.SetBool(Active,false);Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="failed",["stage"]=stage,["error"]=error.ToString(),["hardware_verified"]=false}.ToString());Debug.LogException(error);EditorApplication.Exit(1);}
        }
        static void Verify(WorkspacePresenter p,JObject sample)
        {
            foreach(var expected in (JArray)sample["tensors"]){var panel=p.TensorPanels.Single(panel=>panel.ViewId==expected["view_id"].Value<uint>()&&panel.Entity.entity_idx==expected["entity_idx"].Value<uint>());Need(panel.Resource.Tile.Header.BlobId==StrictJson.Unsigned64(expected["blob_id"]),"Presented slice differs from original source oracle");Need(JToken.DeepEquals(panel.Parameters.Selection,expected["selection"]),"Recorded/view-local selection changed");Need(Math.Abs(panel.Parameters.Gamma-expected["gamma"].Value<float>())<.0001&&panel.Parameters.Raw["colormap"].ToString()==expected["colormap"].ToString(),"View-local scalar mapping differs");var read=AsyncGPUReadback.Request(panel.Resource.Buffer);read.WaitForCompletion();Need(!read.hasError,"Scalar GPU readback failed");var data=read.GetData<uint>().ToArray();var bytes=new byte[data.Length*4];Buffer.BlockCopy(data,0,bytes,0,bytes.Length);using var sha=SHA256.Create();Need(BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant()==(string)expected["scalar_sha256"],"Original MRI scalar slice differs on GPU");gpuChecks+=data.Length;}
            Need(p.TensorPanels.Where(panel=>(string)panel.Entity.Parameters["entity_path"]=="/mri/t1").Select(panel=>panel.Entity.entity_idx).Distinct().Count()==1,"Independent views invented source IDs");snapshots++;
        }
        static void Capture(WorkspacePresenter p,string name)
        {
            var camera=p.view;var old=camera.targetTexture;var rt=RenderTexture.GetTemporary(1200,900,24,RenderTextureFormat.ARGB32);var texture=new Texture2D(1200,900,TextureFormat.RGB24,false);try{Canvas.ForceUpdateCanvases();camera.targetTexture=rt;camera.Render();var previous=RenderTexture.active;RenderTexture.active=rt;texture.ReadPixels(new Rect(0,0,1200,900),0,0);texture.Apply();RenderTexture.active=previous;File.WriteAllBytes(Path.Combine(Output,name),texture.EncodeToPNG());}finally{camera.targetTexture=old;RenderTexture.ReleaseTemporary(rt);UnityEngine.Object.DestroyImmediate(texture);}
        }
        static void ProductionPixels(WorkspacePresenter p)
        {
            var source=p.TensorPanels.First(panel=>(string)panel.Entity.Parameters["view_name"]=="T1 axial");var go=new GameObject("Authentic Tensor isolated camera",typeof(Camera));var camera=go.GetComponent<Camera>();camera.transform.position=new Vector3(0,0,-10);camera.orthographic=true;camera.orthographicSize=128;camera.aspect=1;camera.cullingMask=1<<30;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;var rt=new RenderTexture(256,256,24);rt.Create();camera.targetTexture=rt;var texture=new Texture2D(256,256,TextureFormat.RGB24,false);var root=new GameObject("Actual scalar MRI slice canvas",typeof(Canvas));root.layer=30;root.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;var image=new GameObject("Actual production shader MRI",typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));image.layer=30;image.transform.SetParent(root.transform,false);var graphic=image.GetComponent<RawImage>();graphic.texture=Texture2D.whiteTexture;graphic.material=source.Material;graphic.rectTransform.sizeDelta=new Vector2(256,256);
            try{Canvas.ForceUpdateCanvases();camera.Render();var previous=RenderTexture.active;RenderTexture.active=rt;texture.ReadPixels(new Rect(0,0,256,256),0,0);texture.Apply();RenderTexture.active=previous;pixels=texture.GetPixels().Count(color=>color.r+color.g+color.b>.1f);Need(pixels>1000,"Authentic MRI produced no production brain pixels");File.WriteAllBytes(Path.Combine(Output,"mri-isolated-slice.png"),texture.EncodeToPNG());}
            finally{UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(go);UnityEngine.Object.DestroyImmediate(texture);rt.Release();UnityEngine.Object.DestroyImmediate(rt);}
        }
    }
}
#endif
