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
    /// <summary>Real CC0 T1+4D BOLD replay against original f16 and affine oracle.
    /// Synthetic graphics tests remain separate and never substitute for this corpus.</summary>
    [InitializeOnLoad]
    public static class VolumeReplayVerification
    {
        const string Active="rerunxr.volumes.active",Deadline="rerunxr.volumes.deadline";
        static int stage,index,stable,verified,sources,renderedPixels;
        static long revision,target,priorCompleted;
        static uint hiddenSource;
        static ulong hiddenBlob;
        static JArray cases;
        static Task request;
        static double playbackStart;
        static readonly HashSet<ulong> playbackIds=new();
        static long maximumResident,uploaded;
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")??throw new InvalidOperationException("RERUN_XR_BUILDS required"),"volumes");
        static VolumeReplayVerification(){EditorApplication.update+=Update;}
        public static void Run()
        {
            if(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RERUN_XR_TOKEN")))throw new InvalidOperationException("RERUN_XR_TOKEN required");
            Directory.CreateDirectory(Output);
            var transport=JObject.Parse(File.ReadAllText(Path.Combine(Output,"transport-verification.json")));
            Require((string)transport["result"]=="passed"&&(bool)transport["authentic"],"Independent real MRI wire proof missing");
            WalkingSkeletonBuild.Configure();
            SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(10).Ticks.ToString());
            File.WriteAllText(Path.Combine(Output,"verification.json"),"{\"result\":\"running\",\"hardware_verified\":false}");EditorApplication.isPlaying=true;
        }
        static void Seek(WorkspacePresenter p,long time){revision=p.Session.SceneRevision;target=time;stable=0;request=p.Session.SendAsync(new{type="time_request",timeline="capture",t=time,mode="paused"},CancellationToken.None);}
        static bool Settled(WorkspacePresenter p)=>p.Session.SceneRevision>revision&&p.Session.Timeline.Current.t==target&&!p.Loading&&p.motion.ContentReady&&p.motion.Opacity>=.999f&&p.volumes.Visible.Count==2;
        static void Update()
        {
            if(!SessionState.GetBool(Active,false))return;
            try{
                if(DateTime.UtcNow.Ticks>long.Parse(SessionState.GetString(Deadline,"0")))throw new TimeoutException("Volume replay stage "+stage);
                if(!EditorApplication.isPlaying)return;
                if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p==null||!p.Ready||p.Session?.ActiveTimeline==null)return;
                Require(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"Presentation failed");
                if(stage==0){cases=(JArray)JObject.Parse(File.ReadAllText(Path.Combine(Output,"transport-verification.json")))["samples"];RerunXR.Presentation.Editor.VolumeRenderingVerification.Verify(p.volumeUpload);Seek(p,cases[0]["cursor"].Value<long>());stage=1;return;}
                var residency=p.volumes.Residency;
                if(residency!=null){maximumResident=Math.Max(maximumResident,residency.ResidentBytes+residency.StagingBytes);Require(maximumResident<=p.VolumeGpuBytes,"GPU volume budget exceeded");Require(p.LastVolumeUploadBytes<=6*1024*1024,"Aggregate volume transfer exceeded6MiB");}
                if(stage==1){
                    if(!Settled(p)||++stable<8)return;
                    Verify(p,(JObject)cases[index]);
                    if(index==0||index==cases.Count-1){ProductionPixels(p);Capture(p,Path.Combine(Output,"mri-replay-"+index+".png"));}
                    if(++index<cases.Count){Seek(p,cases[index]["cursor"].Value<long>());return;}
                    var shown=p.volumes.Visible.First(v=>(string)v.Entity.Parameters["entity_path"]=="/mri/bold");hiddenSource=shown.Entity.entity_idx;hiddenBlob=shown.Blob;p.WorkspacePanels.SetSourceVisible(hiddenSource,false);stage=2;return;
                }
                if(stage==2){if(p.Loading||p.volumes.Visible.Any(v=>v.Entity.entity_idx==hiddenSource))return;Require(!p.WorkspacePanels.SourceVisible(hiddenSource),"Source eye failed");Require(residency.Get(hiddenBlob)!=null,"Hide discarded completed shared texture");Require(p.volumes.Visible.Count==1,"Independent static MRI hidden");p.WorkspacePanels.SetSourceVisible(hiddenSource,true);stage=3;return;}
                if(stage==3){if(p.Loading||p.volumes.Visible.Count!=2)return;p.motion.requested=false;stage=4;return;}
                if(stage==4){if(p.motion.Visibility!=WorkspaceVisibility.Hidden)return;Require(residency.Get(hiddenBlob)!=null,"Workspace hide discarded completed texture");p.Show();Seek(p,0);stage=5;return;}
                if(stage==5){if(!Settled(p))return;Verify(p,(JObject)cases[0]);priorCompleted=p.volumes.CompletedPresentations;request=p.Session.SendAsync(new{type="time_request",timeline="capture",t=0,mode="playing",speed=1},CancellationToken.None);playbackStart=Time.realtimeSinceStartupAsDouble;stage=6;return;}
                if(stage==6){foreach(var v in p.volumes.Visible.Where(v=>(string)v.Entity.Parameters["entity_path"]=="/mri/bold"))playbackIds.Add(v.Blob);if(Time.realtimeSinceStartupAsDouble-playbackStart<12)return;Require(playbackIds.Count>=4&&p.volumes.CompletedPresentations-priorCompleted>=3,"Real4D playback did not complete changing GPU epochs");uploaded=residency.TotalUploadBytes;Capture(p,Path.Combine(Output,"mri-playback.png"));request=p.Session.SendAsync(new{type="time_request",timeline="capture",t=0,mode="paused"},CancellationToken.None);revision=p.Session.SceneRevision;target=0;stable=0;stage=7;return;}
                if(stage==7){if(!Settled(p))return;Verify(p,(JObject)cases[0]);Finish(p);}
            }catch(Exception error){SessionState.SetBool(Active,false);File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="failed",["stage"]=stage,["error"]=error.ToString(),["hardware_verified"]=false}.ToString());Debug.LogException(error);EditorApplication.Exit(1);}
        }
        static void Verify(WorkspacePresenter p,JObject sample){
            foreach(var token in (JArray)sample["volumes"]){var path=(string)token["path"];var shown=p.volumes.Visible.Single(v=>(string)v.Entity.Parameters["entity_path"]==path);var id=StrictJson.Unsigned64(token["blob_id"]);Require(shown.Blob==id,"Paused presented epoch differs from source oracle");var r=p.volumes.Residency.Get(id);Require(r!=null&&r.Complete,"Incomplete resource published");var original=File.ReadAllBytes((string)token["file"]);var wire=p.Session.Blobs.Get(id);Require(wire!=null&&original.Length==r.Tile.Voxels*2,"Original scalar dimensions differ");for(var i=0;i<original.Length;i++)Require(original[i]==wire[60+i],"Raw f16 differs from original NIfTI-derived source");var matrix=token["world_from_volume"].Values<float>().ToArray();for(var i=0;i<16;i++)Require(Math.Abs(matrix[i]-shown.Parameters.world_from_volume[i])<1e-6,"Source affine differs");
                foreach(var xyz in new[]{new[]{0,0,0},new[]{r.Tile.Width/2,r.Tile.Height/2,r.Tile.Depth/2},new[]{r.Tile.Width-1,r.Tile.Height-1,r.Tile.Depth-1}}){var read=AsyncGPUReadback.Request(r.Texture,0,xyz[0],1,xyz[1],1,xyz[2],1,TextureFormat.RFloat);read.WaitForCompletion();Require(!read.hasError,"GPU texel readback failed");var offset=2*((xyz[2]*r.Tile.Height+xyz[1])*r.Tile.Width+xyz[0]);var bits=(ushort)(original[offset]|original[offset+1]<<8);Require(Math.Abs(read.GetData<float>()[0]-Half(bits))<.0001,"Original f16 GPU scalar differs");sources++;}
            }verified++;
        }
        static float Half(ushort bits){var exponent=(bits>>10)&31;var mantissa=bits&1023;var sign=(bits&32768)==0?1f:-1f;if(exponent==0)return sign*mantissa*(1f/16777216f);if(exponent==31)return mantissa==0?sign*float.PositiveInfinity:float.NaN;return sign*(1+mantissa/1024f)*Mathf.Pow(2,exponent-15);}
        static void ProductionPixels(WorkspacePresenter p){
            var oldLayer=p.volumes.RenderLayer;var oldCamera=p.volumes.RenderCamera;var originalShown=p.volumes.Visible.ToArray();var go=new GameObject("Authentic MRI isolated production camera",typeof(Camera));var c=go.GetComponent<Camera>();var rt=new RenderTexture(256,256,24,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);rt.Create();var tex=new Texture2D(256,256,TextureFormat.RGBAFloat,false,true);
            try{var v=p.volumes.Visible.First(v=>(string)v.Entity.Parameters["entity_path"]=="/mri/t1");p.volumes.Visible.Clear();p.volumes.Visible.Add(v);var raw=v.Parameters.world_from_volume;var matrix=VolumeRenderer.Matrix(raw);var scene=p.points.transform.localToWorldMatrix*p.points.wireToUnity*Matrix4x4.Translate(-p.points.recordingCenter);var world=scene*matrix;var center=world.MultiplyPoint3x4(Vector3.one*.5f);var extent=Mathf.Max(world.MultiplyVector(Vector3.right).magnitude,Mathf.Max(world.MultiplyVector(Vector3.up).magnitude,world.MultiplyVector(Vector3.forward).magnitude));c.transform.position=center-Vector3.forward*extent*2;c.transform.LookAt(center);c.nearClipPlane=.001f;c.farClipPlane=100;c.orthographic=true;c.orthographicSize=extent*.65f;c.aspect=1;c.cullingMask=1<<30;c.clearFlags=CameraClearFlags.SolidColor;c.backgroundColor=Color.black;c.targetTexture=rt;p.volumes.RenderLayer=30;p.volumes.RenderCamera=c;p.volumes.SendMessage("LateUpdate");c.Render();var previous=RenderTexture.active;RenderTexture.active=rt;tex.ReadPixels(new Rect(0,0,256,256),0,0);tex.Apply();RenderTexture.active=previous;var pixels=tex.GetPixels();var bright=pixels.Count(color=>color.r+color.g+color.b>.03f);File.WriteAllBytes(Path.Combine(Output,"mri-isolated-"+index+".png"),tex.EncodeToPNG());Require(bright>100,"Authentic volume produced no visible production pixels");renderedPixels+=bright;}
            finally{p.volumes.Visible.Clear();p.volumes.Visible.AddRange(originalShown);p.volumes.RenderLayer=oldLayer;p.volumes.RenderCamera=oldCamera;UnityEngine.Object.DestroyImmediate(go);UnityEngine.Object.DestroyImmediate(tex);rt.Release();UnityEngine.Object.DestroyImmediate(rt);}
        }
        static void Capture(WorkspacePresenter p,string path){var c=p.view;var old=c.targetTexture;var rt=RenderTexture.GetTemporary(1200,900,24,RenderTextureFormat.ARGB32);var tex=new Texture2D(1200,900,TextureFormat.RGB24,false);try{c.targetTexture=rt;p.volumes.SendMessage("LateUpdate");Require(p.volumes.DrawnVolumes==2,"Workspace did not submit both visible volumes");c.Render();var active=RenderTexture.active;RenderTexture.active=rt;tex.ReadPixels(new Rect(0,0,1200,900),0,0);tex.Apply();RenderTexture.active=active;File.WriteAllBytes(path,tex.EncodeToPNG());}finally{c.targetTexture=old;RenderTexture.ReleaseTemporary(rt);UnityEngine.Object.DestroyImmediate(tex);}}
        static void Finish(WorkspacePresenter p){Require(renderedPixels>0,"No actual MRI graphics proof");SessionState.SetBool(Active,false);File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="passed",["authentic"]=true,["synthetic"]=false,["hardware_verified"]=false,["snapshots"]=verified,["gpu_original_scalar_checks"]=sources,["production_pixels"]=renderedPixels,["playback_distinct_bold_epochs"]=playbackIds.Count,["maximum_resident_bytes"]=maximumResident,["uploaded_bytes"]=uploaded,["final_cursor"]=p.Session.Timeline.Current.t}.ToString());Debug.Log("AUTHENTIC_VOLUME_UNITY_PASS");EditorApplication.Exit(0);}
        static void Require(bool condition,string message){if(!condition)throw new InvalidOperationException("Authentic MRI: "+message);}
    }
}
#endif
