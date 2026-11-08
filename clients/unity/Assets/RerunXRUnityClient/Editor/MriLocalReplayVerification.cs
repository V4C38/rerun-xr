using System;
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
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Original MRI volume and interactive original-value slices through actual local GPU staging.</summary>
    [InitializeOnLoad]
    public static class MriLocalReplayVerification
    {
        const string Active="rerunxr.mri.local.active",Deadline="rerunxr.mri.local.deadline";
        static int stage,stable;static Task work;static long cursor;static double diagnosticAt;static string identity;
        static ulong originalVolume,scalarBeforeStyle;static int hiddenDimension,expectedIndex;static float expectedGamma;
        static int scalarReads,volumeReads,brainPixels;static string expectedPalette;static bool indexPointer,palettePointer,axisQuery,sourceSwitch,dragVerified;static Ray heldSliceRay;
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"standalone-unity");
        static string Package=>Environment.GetEnvironmentVariable("RERUN_XR_TEST_PACKAGE");
        static string OtherPackage=>Environment.GetEnvironmentVariable("RERUN_XR_MRI_RETURN_PACKAGE");
        static MriLocalReplayVerification(){EditorApplication.update+=Update;}
        public static void Run()
        {
            Directory.CreateDirectory(Output);Environment.SetEnvironmentVariable("RERUN_XR_TOKEN",null);Environment.SetEnvironmentVariable("RERUN_XR_CONNECT_CODE",null);
            EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();p.token="";p.endpoint="ws://127.0.0.1:1/ws";
            SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(10).Ticks.ToString());EditorApplication.isPlaying=true;
        }
        static void Need(bool value,string why){if(!value)throw new InvalidOperationException("MRI local replay: "+why);}
        static bool Settled(WorkspacePresenter p)=>p.Ready&&!p.Loading&&p.motion.ContentReady&&p.Session?.IsLocal==true&&p.Session.PresentedRevision==p.Session.SceneRevision&&p.motion.Opacity>.99f&&p.OpeningComplete;
        static TensorPanelRenderer Panel(WorkspacePresenter p)=>p.TensorPanels.Single();
        static void Click(WorkspacePresenter p,TensorPanelRenderer panel,Rect rect)
        {
            var point=panel.transform.TransformPoint(rect.center);var ray=new Ray(point-panel.transform.forward*.1f,panel.transform.forward);var input=p.GetComponent<TimelinePointerInput>();
            input.SubmitRay(ray,false);input.SubmitRay(ray,true);Need(panel.Captured&&input.LastTargetKind==9,"actual tensor control did not capture shared pointer input");input.SubmitRay(ray,false);Need(!panel.Captured,"tensor pointer release stuck");
        }
        static void VerifyGpu(WorkspacePresenter p)
        {
            Need(p.Session.IsLocal&&p.Session.Hello==null,"MRI source is not socket-free local replay");
            Need(p.Session.Timeline.Current.t==cursor,"tensor query moved geometry time");
            var entity=p.Session.Scene.Representations.Single(e=>e.kind=="volume");
            Need(entity.blob_ids.Single()==originalVolume,"tensor query replaced the original volume");
            var source=new VolumeTile(p.Session.Blobs.Get(originalVolume));
            Need(source.Width==512&&source.Height==512&&source.Depth==212&&source.Format==VolumeTile.F16,"original MRI dimensions or f16 scalar bits were reduced");
            var volume=p.volumes?.Residency?.Get(originalVolume);Need(volume!=null&&volume.Complete&&volume.Texture.IsCreated(),"original MRI volume did not reach actual 3D texture");
            Need(volume.Texture.width==512&&volume.Texture.height==512&&volume.Texture.volumeDepth==212,"GPU MRI dimensions differ from original");
            foreach(var xyz in new[]{new[]{256,256,106},new[]{147,286,90},new[]{320,196,130}})
            {
                var request=AsyncGPUReadback.Request(volume.Texture,0,xyz[0],1,xyz[1],1,xyz[2],1);request.WaitForCompletion();Need(!request.hasError,"MRI texel GPU readback failed");
                int index=(xyz[2]*512+xyz[1])*512+xyz[0];
                if(volume.Texture.graphicsFormat==GraphicsFormat.R16_SFloat)Need(request.GetData<ushort>()[0]==source.Bits(index),"original MRI half bits changed on GPU");
                else Need(BitConverter.SingleToInt32Bits(request.GetData<float>()[0])==BitConverter.SingleToInt32Bits(VolumeTile.Half(source.Bits(index))),"MRI float32 GPU fallback changed an original half value");volumeReads++;
            }
            var panel=Panel(p);Need(panel.Interactive&&panel.Resource!=null&&panel.Pixels.enabled&&panel.Resource.Complete,"original MRI slice did not reach its panel/buffer");
            var image=new ScalarImageTile(p.Session.Blobs.Get(panel.Resource.Tile.Header.BlobId));var parameters=panel.Parameters;
            int width=(int)parameters.Selection["width"]["dimension"],height=(int)parameters.Selection["height"]["dimension"];
            var dimensions=parameters.Dimensions.Select(d=>(int)d["size"]).ToArray();var gpu=new uint[1];
            foreach(var xy in new[]{new[]{image.Width/2,image.Height/2},new[]{image.Width/3,image.Height/3},new[]{image.Width*2/3,image.Height*2/3}})
            {
                var selected=new int[3];foreach(var pair in (JObject)parameters.Selection["indices"])selected[int.Parse(pair.Key)]=(int)pair.Value;
                selected[width]=(bool)parameters.Selection["width"]["invert"]?image.Width-1-xy[0]:xy[0];selected[height]=(bool)parameters.Selection["height"]["invert"]?image.Height-1-xy[1]:xy[1];
                int original=(selected[0]*dimensions[1]+selected[1])*dimensions[2]+selected[2],pixel=xy[1]*image.Width+xy[0];float expected=VolumeTile.Half(source.Bits(original));
                Need(BitConverter.SingleToInt32Bits(image.Scalar(pixel))==BitConverter.SingleToInt32Bits(expected),"MRI slice has another source value/axis/flip");
                panel.Resource.Buffer.GetData(gpu,0,pixel,1);Need(gpu[0]==unchecked((uint)BitConverter.SingleToInt32Bits(expected)),"actual MRI scalar GPU buffer differs from original f16 source");scalarReads++;
            }
            Need(p.TensorResources.ResidentBytes<=TensorResidency.MaximumBytes&&p.volumes.Residency.ResidentBytes+p.volumes.Residency.StagingBytes<=p.VolumeGpuBytes,"MRI typed GPU resources exceeded negotiated admission");
        }
        static void CaptureWorkspace(WorkspacePresenter p,string name)
        {
            var volume=p.volumes.Visible.Single();var matrix=p.points.SceneMatrixFor(volume.Entity.view_id)*VolumeRenderer.Matrix(volume.Parameters.world_from_volume);
            var center=matrix.MultiplyPoint3x4(Vector3.one*.5f);var corners=Enumerable.Range(0,8).Select(i=>matrix.MultiplyPoint3x4(new Vector3(i&1,(i>>1)&1,(i>>2)&1))).ToArray();
            File.WriteAllText(Path.Combine(Output,"volume-workspace-diagnostics.json"),JsonConvert.SerializeObject(new{matrix=matrix.ToString(),center=center.ToString("R"),corners=corners.Select(c=>c.ToString("R")),viewport=p.view.WorldToViewportPoint(center).ToString("R"),camera=p.view.transform.position.ToString("R"),camera_forward=p.view.transform.forward.ToString("R"),recording_center=p.points.recordingCenter.ToString("R"),scale=p.motion.transform.lossyScale.ToString("R"),allowed=p.points.Allows(volume.Entity.view_id),p.volumes.DrawnVolumes,volume_parameters=volume.Entity.Parameters},Formatting.Indented));
            // Manual editor Camera.Render can run before normal LateUpdate submissions.
            p.volumes.RenderPass();Go2ReplayVerification.Capture(p,Path.Combine(Output,name));if(name=="original-mri-workspace.png")DocumentationCapture.Capture(p,Path.Combine(Output,"documentation","rerun-xr-mri.jpg"));
        }
        static int CaptureShader(TensorPanelRenderer panel,string name)
        {
            int width=panel.Parameters.Width,height=panel.Parameters.Height;var root=new GameObject("Original MRI isolated shader proof",typeof(Canvas));var canvas=root.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;root.layer=29;
            var imageObject=new GameObject("Actual MRI scalar material",typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));imageObject.layer=29;imageObject.transform.SetParent(root.transform,false);var image=imageObject.GetComponent<RawImage>();image.texture=Texture2D.whiteTexture;image.material=panel.Material;image.rectTransform.sizeDelta=new Vector2(width,height);
            var cameraObject=new GameObject("Original MRI isolated camera",typeof(Camera));var camera=cameraObject.GetComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.orthographicSize=height*.5f;camera.aspect=(float)width/height;camera.transform.position=Vector3.back*10;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;camera.cullingMask=1<<29;
            var target=new RenderTexture(width*2,height*2,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;Texture2D texture=null;
            try
            {
                Canvas.ForceUpdateCanvases();camera.Render();var old=RenderTexture.active;RenderTexture.active=target;texture=new Texture2D(width*2,height*2,TextureFormat.RGBA32,false,true);texture.ReadPixels(new Rect(0,0,width*2,height*2),0,0);texture.Apply();RenderTexture.active=old;
                File.WriteAllBytes(Path.Combine(Output,name),texture.EncodeToPNG());int visible=texture.GetPixels32().Count(c=>c.r+c.g+c.b>30);Need(visible>1000,"actual MRI shader produced no visible brain");return visible;
            }
            finally{if(texture!=null)UnityEngine.Object.Destroy(texture);camera.targetTexture=null;target.Release();UnityEngine.Object.Destroy(target);UnityEngine.Object.Destroy(cameraObject);UnityEngine.Object.Destroy(root);}
        }
        static void Finish(WorkspacePresenter p)
        {
            File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="passed",package_identity=identity,original_dimensions=new[]{512,512,212},original_f16_volume_gpu_reads=volumeReads,original_f16_slice_cpu_and_gpu_reads=scalarReads,original_brain_shader_pixels=brainPixels,actual_index_pointer=indexPointer,continuous_drag_before_release=dragVerified,actual_palette_pointer=palettePointer,axis_query=axisQuery,source_switch=sourceSwitch,geometry_cursor_unchanged=true,full_volume_fidelity=true,local_without_host=true,hardware_verified=false},Formatting.Indented));
            SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_MRI_LOCAL_PASS full_volume_original_slices_pointer_style_axes_switch");EditorApplication.Exit(0);
        }
        static void Update()
        {
            if(!SessionState.GetBool(Active,false)||!EditorApplication.isPlaying)return;
            try
            {
                Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0")),"deadline at stage "+stage);
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p?.points?.Residency==null)return;
                if(EditorApplication.timeSinceStartup>=diagnosticAt){diagnosticAt=EditorApplication.timeSinceStartup+2;File.WriteAllText(Path.Combine(Output,"progress.json"),JsonConvert.SerializeObject(new{stage,p.Ready,p.Loading,p.Status,p.PresentationError,work=work?.Status.ToString(),local=p.Session?.LocalReplayDiagnostics,tensors=p.TensorPanels.Select(t=>new{t.ViewId,parameters=t.Parameters?.Raw,resource=t.Resource?.Complete}),volume_pending=p.volumes?.Loading,volume_bytes=p.volumes?.Residency?.ResidentBytes}));}
                if(work!=null){if(!work.IsCompleted)return;work.GetAwaiter().GetResult();work=null;}
                Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation failed");
                if(stage==0){work=p.OpenLocalPackageAsync(Package,CancellationToken.None,true);stage=1;return;}
                if(!Settled(p)||++stable<4)return;
                if(stage==1)
                {
                    RerunXR.Presentation.Editor.VolumeRenderingVerification.Verify(p.volumeUpload);
                    var entity=p.Session.Scene.Representations.Single(e=>e.kind=="volume");originalVolume=entity.blob_ids.Single();identity=p.LocalPackageIdentity;cursor=p.Session.Timeline.Current.t;VerifyGpu(p);
                    var panel=Panel(p);p.GetComponent<TimelinePointerInput>().enabled=false;brainPixels+=CaptureShader(panel,"original-mri-initial-slice.png");CaptureWorkspace(p,"original-mri-workspace.png");
                    hiddenDimension=(int)((JArray)panel.Parameters.Selection["sliders"])[0];int old=(int)panel.Parameters.Selection["indices"][hiddenDimension.ToString()];Need(old==(int)Math.Round((panel.LayerCount-1)*.95f),"MRI did not open at 95 percent");expectedIndex=(int)Math.Round((panel.LayerCount-1)/3f);
                    Need(p.Timeline.LayerNavigation,"MRI bottom transport did not switch to layers");var rail=TimelinePanel.RailRect;float fraction=expectedIndex/(float)(panel.LayerCount-1);var point=p.Timeline.transform.TransformPoint(new Vector3(rail.x+rail.width*fraction,rail.center.y,0));var ray=new Ray(point-p.Timeline.transform.forward*.1f,p.Timeline.transform.forward);var input=p.GetComponent<TimelinePointerInput>();input.SubmitRay(ray,false);input.SubmitRay(ray,true);Need(p.Timeline.Captured,"bottom layer slider did not capture input");input.SubmitRay(ray,false);Need(!p.Timeline.Captured,"bottom layer slider did not release");stage=2;stable=0;return;
                }
                if(stage==2)
                {
                    var panel=Panel(p);if((int)panel.Parameters.Selection["indices"][hiddenDimension.ToString()]!=expectedIndex)return;indexPointer=true;VerifyGpu(p);brainPixels+=CaptureShader(panel,"original-mri-next-slice.png");
                    var rect=TensorPanelRenderer.SliceRect;var point=panel.transform.TransformPoint(new Vector3(rect.x+10+(rect.width-20)*.2f,rect.center.y,0));heldSliceRay=new Ray(point-panel.transform.forward*.1f,panel.transform.forward);var input=p.GetComponent<TimelinePointerInput>();input.SubmitRay(heldSliceRay,false);input.SubmitRay(heldSliceRay,true);Need(panel.Captured,"MRI slider did not capture drag");expectedIndex=(int)Math.Round(((int)panel.Parameters.Dimensions[hiddenDimension]["size"]-1)*.2);stage=21;stable=0;return;
                }
                if(stage==21||stage==22){
                    var panel=Panel(p);Need(panel.Captured,"loading a successor MRI slice released the active drag");p.GetComponent<TimelinePointerInput>().SubmitRay(heldSliceRay,true);
                    if((int)panel.Parameters.Selection["indices"][hiddenDimension.ToString()]!=expectedIndex)return;VerifyGpu(p);
                    if(stage==21){brainPixels+=CaptureShader(panel,"original-mri-drag-first.png");var rect=TensorPanelRenderer.SliceRect;var point=panel.transform.TransformPoint(new Vector3(rect.x+10+(rect.width-20)*.8f,rect.center.y,0));heldSliceRay=new Ray(point-panel.transform.forward*.1f,panel.transform.forward);expectedIndex=(int)Math.Round(((int)panel.Parameters.Dimensions[hiddenDimension]["size"]-1)*.8);p.GetComponent<TimelinePointerInput>().SubmitRay(heldSliceRay,true);stage=22;stable=0;return;}
                    brainPixels+=CaptureShader(panel,"original-mri-drag-second.png");p.GetComponent<TimelinePointerInput>().SubmitRay(heldSliceRay,false);Need(!panel.Captured,"MRI final release stuck");dragVerified=true;stage=23;stable=0;return;
                }
                if(stage==23){var panel=Panel(p);Need((int)panel.Parameters.Selection["indices"][hiddenDimension.ToString()]==expectedIndex,"MRI release lost final slice");expectedPalette=TensorParameters.Palettes[(System.Array.IndexOf(TensorParameters.Palettes,(string)panel.Parameters.Raw["colormap"])+1)%TensorParameters.Palettes.Length];scalarBeforeStyle=panel.Resource.Tile.Header.BlobId;Need(panel.ControlBounds.Count==2,"MRI retained hidden axis/gamma/range controls");Click(p,panel,new Rect(-340,-422,690,60));stage=3;stable=0;return;}
                if(stage==3)
                {
                    var panel=Panel(p);if((string)panel.Parameters.Raw["colormap"]!=expectedPalette)return;Need(panel.Resource.Tile.Header.BlobId==scalarBeforeStyle,"palette styling regenerated or changed source scalar values");palettePointer=true;VerifyGpu(p);
                    var controls=panel.Parameters.Controls();controls["selection"]=new JObject{["width"]=new JObject{["dimension"]=1,["invert"]=false},["height"]=new JObject{["dimension"]=0,["invert"]=true},["indices"]=new JObject{["2"]=256},["sliders"]=new JArray(2)};
                    work=p.Session.SetTensorControlsAsync(panel.Entity.Key,controls,CancellationToken.None);stage=4;stable=0;return;
                }
                if(stage==4)
                {
                    var panel=Panel(p);if((int)panel.Parameters.Selection["width"]["dimension"]!=1)return;axisQuery=true;VerifyGpu(p);brainPixels+=CaptureShader(panel,"original-mri-alternate-axis.png");
                    if(string.IsNullOrWhiteSpace(OtherPackage)){Finish(p);return;}work=p.OpenLocalPackageAsync(OtherPackage,CancellationToken.None,true);stage=5;stable=0;return;
                }
                if(stage==5)
                {
                    Need(p.LocalPackageIdentity!=identity&&!p.TensorPanels.Any()&&(p.TensorResources?.Count??0)==0&&(p.volumes?.Residency?.ResourceCount??0)==0,"MRI GPU resources leaked into another local recording");
                    Need(p.Session.Scene.Representations.Any(e=>e.kind=="image"),"replacement Go2 recording has no original camera");work=p.OpenLocalPackageAsync(Package,CancellationToken.None,true);stage=6;stable=0;return;
                }
                if(stage==6){Need(p.LocalPackageIdentity==identity,"reopened MRI has another source identity");sourceSwitch=true;VerifyGpu(p);CaptureWorkspace(p,"original-mri-reopened.png");Finish(p);}
            }
            catch(Exception error){File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="failed",stage,error=error.ToString(),hardware_verified=false},Formatting.Indented));SessionState.SetBool(Active,false);Debug.LogException(error);EditorApplication.Exit(1);}
        }
    }
}
