#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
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
using UnityEngine.Rendering;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Synthetic source semantics supplement authentic Go2/TUM replays.
    /// Every delivered image is checked against independent source/GPU pixels;
    /// production UI rendering is verified separately, never inferred from bytes.</summary>
    [InitializeOnLoad]
    public static class ImageReplayVerification
    {
        const string Active="rerunxr.images.complete.active",Deadline="rerunxr.images.complete.deadline";
        static readonly long[] Times=Enumerable.Range(0,55).Select(i=>90L+i*3).Concat(Enumerable.Range(0,14).Select(i=>300L+i*3)).Concat(new long[]{0,10,15,18,30,15,0,18,18}).ToArray();
        static int stage,index,stable,gpuChannels,sceneUpdates;static long revision,target,uploads;static double started;static Task request;static JArray packed;static uint hidden;static PresentationKey hiddenKey;static uint[] priorViews;static ulong retained;static ImagePanelRenderer.Resource retainedResource;
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"images");
        static string Repository=>Path.GetFullPath(Path.Combine(Application.dataPath,"../../.."));
        static ImageReplayVerification(){EditorApplication.update+=Update;}
        static void Require(bool value,string detail){if(!value)throw new InvalidOperationException("Complete image replay: "+detail);}
        public static void Run(){Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),"{\"result\":\"running\",\"synthetic\":true,\"hardware_verified\":false}");WalkingSkeletonBuild.Configure();EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(12).Ticks.ToString(CultureInfo.InvariantCulture));EditorApplication.isPlaying=true;}
        static void Seek(WorkspacePresenter p,long time){target=time;revision=p.Session.SceneRevision;stable=0;p.images.CancelObsoletePlayback();request=p.Session.SendAsync(new{type="time_request",timeline="frame",t=time,mode="paused"},CancellationToken.None);}
        static bool Settled(WorkspacePresenter p)=>p.Session.SceneRevision>revision&&p.Session.Scene.MatchesCursor("frame",target)&&p.Session.Timeline.Current.t==target&&!p.Loading&&p.motion.ContentReady&&p.motion.PoseAtRest;
        static void Bounds(WorkspacePresenter p){Require(p.images.ResidentPixels<=16777216,"shared texture residency exceeded");Require(p.images.StagingBytes<=16*1024*1024,"decoded/staging pools exceeded16MiB");Require(p.images.LastUploadBytes<=6*1024*1024,"upload budget exceeded");}
        static void Update()
        {
            if(!SessionState.GetBool(Active,false))return;
            try
            {
                Require(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0"),CultureInfo.InvariantCulture),"timeout stage"+stage+" sample"+index);if(!EditorApplication.isPlaying)return;
                if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p==null||!p.Ready||p.Session?.ActiveTimeline==null)return;Require(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation failed");Bounds(p);
                if(stage==0){if(p.Loading||p.WorkspacePanels.VisibleViews.Length==0)return;RerunXR.Presentation.Editor.ImageRenderingVerification.Verify();packed=(JArray)JObject.Parse(File.ReadAllText(Path.Combine(Repository,"tests/fixtures/image-formats/pinned-pixel-formats.json")))["cases"];Seek(p,Times[0]);stage=1;return;}
                if(stage==1)
                {
                    if(!Settled(p)||++stable<4)return;VerifySample(p,target,index);if(++index<Times.Length){Seek(p,Times[index]);return;}
                    var entity=Image(p,"/camera/layers");hidden=entity.entity_idx;hiddenKey=entity.Key;priorViews=p.WorkspacePanels.VisibleViews;retained=entity.blob_ids[0];retainedResource=p.images.Get(retained);revision=p.Session.SceneRevision;p.WorkspacePanels.SetSourceVisible(hidden,false);stage=2;return;
                }
                if(stage==2){if(p.Session.SceneRevision<=revision||p.Loading)return;Require(!p.WorkspacePanels.SourceVisible(hidden),"source visibility control did not hide source");Require(!p.images.PanelVisible(hiddenKey)&&!p.images.TryPresentedCanvas(hiddenKey,out _),"hidden image remains in actual panel presentation");Require(new HashSet<uint>(priorViews).SetEquals(p.WorkspacePanels.VisibleViews),"source hide also hid independent workspace views");Require(ReferenceEquals(retainedResource,p.images.Get(retained)),"hide discarded shared image");revision=p.Session.SceneRevision;p.WorkspacePanels.SetSourceVisible(hidden,true);stage=3;return;}
                if(stage==3){if(p.Session.SceneRevision<=revision||p.Loading)return;var image=Image(p,"/camera/layers");if(!p.images.PanelVisible(image.Key)||!p.images.TryPresentedCanvas(image.Key,out _))return;Require(ReferenceEquals(retainedResource,p.images.Get(retained)),"reopen duplicated shared image");Seek(p,0);stage=4;return;}
                if(stage==4){if(!Settled(p))return;started=Time.realtimeSinceStartupAsDouble;revision=p.Session.SceneRevision;uploads=p.images.CompletedUploadCount;request=p.Session.SendAsync(new{type="time_request",mode="playing",speed=.5},CancellationToken.None);stage=5;return;}
                if(stage==5){if(p.Session.SceneRevision!=revision){sceneUpdates++;revision=p.Session.SceneRevision;}if(Time.realtimeSinceStartupAsDouble-started<5)return;Require(sceneUpdates>=5&&p.images.CompletedUploadCount>uploads,"continuous layered images failed forward progress");Seek(p,18);stage=6;return;}
                if(stage==6){if(!Settled(p)||++stable<6)return;VerifySample(p,18,Times.Length);Go2ReplayVerification.Capture(p,Path.Combine(Output,"complete-images.png"));File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="passed",synthetic=true,numeric_color_models=55,packed_formats=14,original_wgsl_packed_pixels=224,gpu_channels=gpuChannels,seeks=Times.Length+3,cohosted_rasters=3,overlay_shapes=5,flat_clear_overlay_canvas=true,repeated_reverse=true,source_visibility_shared_resource=true,playback_seconds=5,scene_updates=sceneUpdates,hardware_verified=false},Formatting.Indented));SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_COMPLETE_IMAGES_PASS numeric55 packed14 overlays5 layered3 clears_reverse_visibility_playback");EditorApplication.Exit(0);}
            }
            catch(Exception error){SessionState.SetBool(Active,false);Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="failed",stage,index,error=error.ToString(),synthetic=true,hardware_verified=false},Formatting.Indented));Debug.LogException(error);EditorApplication.Exit(1);}
        }
        static SceneEntity Image(WorkspacePresenter p,string path)=>p.Session.Scene.Representations.First(entity=>(entity.kind=="image"||entity.kind=="image_overlay_panel")&&(string)entity.Parameters["entity_path"]==path&&(bool?)entity.Parameters["panel_visible"]!=false);
        static byte[] Gpu(ImagePanelRenderer.Resource resource){var read=AsyncGPUReadback.Request(resource.Texture,0,TextureFormat.RGBA32);read.WaitForCompletion();Require(!read.hasError,"GPU readback failed");return read.GetData<byte>().ToArray();}
        static void Channels(ImagePanelRenderer.Resource resource,byte[] expected){var actual=Gpu(resource);Require(actual.Length==expected.Length,"GPU image cardinality differs");for(int i=0;i<actual.Length;i++){Require(Math.Abs(actual[i]-expected[i])<=1,"source/GPU channel"+i+": "+actual[i]+" != "+expected[i]);gpuChannels++;}}
        static void VerifySample(WorkspacePresenter p,long time,int sample)
        {
            if(sample<55){var entity=Image(p,"/formats/numeric");Require(p.images.TryPresented(entity.Key,out var id,out var resource,out var snapshot)&&id==entity.blob_ids[0]&&ReferenceEquals(snapshot,entity),"numeric image not atomically presented");var model=sample%5;var expected=model==0?new byte[]{64,64,64,255}:model==1?new byte[]{16,32,64,255}:model==2?new byte[]{16,32,64,64}:model==3?new byte[]{64,32,16,255}:new byte[]{64,32,16,64};Channels(resource,expected);return;}
            if(sample<69){var entity=Image(p,"/packed/sample");Require(p.images.TryPresented(entity.Key,out var id,out var resource,out _)&&id==entity.blob_ids[0],"packed source image incomplete");var original=packed[sample-55];var linear=(string)original["value_space"]=="linear";var expected=original["rgba"].Select((value,channel)=>{var v=Math.Max(0,Math.Min(1,(double)value));if(linear&&channel%4!=3)v=v<=.0031308?v*12.92:1.055*Math.Pow(v,1/2.4)-.055;return (byte)Math.Round(v*255);}).ToArray();Channels(resource,expected);return;}
            if(time==15){var canvas=p.Session.Scene.Representations.First(entity=>entity.kind=="image_overlay_panel"&&(bool?)entity.Parameters["panel_visible"]!=false);Require(canvas.blob_ids.Length==0&&p.images.PanelVisible(canvas.Key)&&p.images.TryPresentedCanvas(canvas.Key,out var shown)&&ReferenceEquals(canvas,shown),"flat Clear removed independent descendant overlays or allocated synthetic pixels");Require(p.images.PanelLayers(canvas.Key).RasterCount==0&&p.images.PanelLayers(canvas.Key).OverlayCount>=4,"overlay canvas lost sources");return;}
            var image=Image(p,"/camera/layers");Require(p.images.TryPresentedCanvas(image.Key,out var presented)&&ReferenceEquals(presented,image),"layer snapshot not current");var composition=ImageComposition.Read(image.Parameters,image.blob_ids,image.resource_blob_ids);Require(composition.Rasters.Length==3&&p.images.PanelLayers(image.Key).RasterCount==3,"cohosted raster archetypes rejected");Require(composition.Overlays.Length==5&&p.images.PanelLayers(image.Key).OverlayCount==5,"source overlay families dropped");Require(p.images.PanelLayers(image.Key).VertexCount<=60000,"overlay geometry exceeded bound");var seg=composition.Rasters.Single(layer=>layer.SourceKind=="SegmentationImage");Require(seg.Filter==1&&seg.Opacity==.5f,"segmentation opacity/filter changed");if(time<12){var rgba=Gpu(p.images.Get(seg.BlobId));Require(rgba.Take(4).SequenceEqual(new byte[]{0,0,0,0})&&rgba.Skip(24*64*4).Take(4).SequenceEqual(new byte[]{255,0,0,128}),"inherited annotation colors/alpha changed");gpuChannels+=8;}
        }
    }
}
#endif
