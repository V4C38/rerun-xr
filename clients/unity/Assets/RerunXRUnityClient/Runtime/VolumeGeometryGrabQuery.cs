using System;
using System.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Presentation
{
    /// <summary>Read-only density ray query. A box intersection only bounds the march;
    /// admission requires visible transfer-function opacity, exactly as volume rendering.</summary>
    public sealed class VolumeGeometryGrabQuery : IDisposable
    {
        public bool Pending {get;private set;}
        public bool LastResultWasMiss {get;private set;}
        long generation;bool disposed;int readbacks;
        Action<RecordingGeometryGrabHit> completion;
        public void Cancel(){LastResultWasMiss=false;generation++;Pending=false;var callback=completion;completion=null;callback?.Invoke(null);}
        public void Dispose(){if(disposed)return;disposed=true;Cancel();}
        public bool Request(WorkspacePresenter owner,Ray ray,float maxDistance,Action<RecordingGeometryGrabHit> completed)
        {
            LastResultWasMiss=false;
            if(disposed||Pending||readbacks>0||owner==null||owner.motion==null||owner.points==null||owner.volumes==null||!SystemInfo.supportsComputeShaders||!SystemInfo.supportsAsyncGPUReadback||!SystemInfo.supportsGraphicsFence)return false;
            if(!float.IsFinite(ray.origin.sqrMagnitude)||!float.IsFinite(ray.direction.sqrMagnitude)||ray.direction.sqrMagnitude<.000001f||float.IsNaN(maxDistance)||maxDistance<=0)return false;
            if(owner.points.SpatialViews?.Offscreen==true)return false;
            var renderer=owner.volumes;
            var source=Resources.Load<ComputeShader>("VolumeGrab");if(source==null)return false;
            uint hero=owner.points.SpatialViews?.HeroView??0;
            var eligible=renderer.Visible.Where(v=>v.Entity.view_id==hero&&renderer.isActiveAndEnabled&&renderer.Residency!=null&&renderer.points.Allows(v.Entity.view_id)&&(owner.WorkspacePanels==null||owner.WorkspacePanels.SourceVisible(v.Entity.entity_idx))).ToArray();
            bool failed=eligible.Any(v=>renderer.Residency.Get(v.Blob)==null);
            var candidates=eligible.Where(v=>renderer.Residency.Get(v.Blob)!=null).ToArray();
            Pending=true;completion=completed;long token=++generation;
            if(candidates.Length==0||!owner.motion.ContentReady||owner.motion.Visibility==WorkspaceVisibility.Hidden||owner.motion.Opacity<=0){Finish(token,null,!failed);return true;}
            ComputeShader shader=null;int kernel;try{shader=UnityEngine.Object.Instantiate(source);kernel=shader.FindKernel("Grab");}catch{if(shader!=null)DestroyShader(shader);Finish(token,null,false);return true;}int remaining=candidates.Length;
            var frame=owner.motion.transform.localToWorldMatrix;var clip=renderer.points.CaptureCircleClip(renderer.RenderCamera);var sample=owner.Session?.Scene.Cursor??owner.Session?.Timeline.Current.t??0;
            ray=new Ray(ray.origin,ray.direction.normalized);float nearest=float.PositiveInfinity;RecordingGeometryGrabHit best=null;
            foreach(var volume in candidates)
            {
                GraphicsBuffer output=null;IDisposable lease=null;bool submitted=false;GraphicsFence fence=default;
                try
                {
                    var resource=renderer.Residency.Get(volume.Blob);if(resource==null){failed=true;Done();continue;}
                    lease=renderer.Residency.AcquireQueryLease(volume.Blob);
                    output=new GraphicsBuffer(GraphicsBuffer.Target.Structured,1,16);
                    var matrix=renderer.points.SceneMatrixFor(volume.Entity.view_id)*VolumeRenderer.Matrix(volume.Parameters.world_from_volume);var tile=resource.Tile;
                    shader.SetMatrix("_WorldFromVolume",matrix);shader.SetMatrix("_VolumeFromWorld",matrix.inverse);
                    shader.SetTexture(kernel,"_Density",resource.Texture);shader.SetBuffer(kernel,"_Hit",output);
                    shader.SetVector("_RayOrigin",ray.origin);shader.SetVector("_RayDirection",ray.direction);
                    shader.SetFloat("_MaximumDistance",float.IsPositiveInfinity(maxDistance)?float.MaxValue:maxDistance);
                    shader.SetVector("_Dimensions",new Vector4(tile.Width,tile.Height,tile.Depth,0));shader.SetVector("_Range",tile.Format==VolumeTile.R16?new Vector4(0,1,0,0):new Vector4(tile.ValueRange[0],tile.ValueRange[1],0,0));
                    shader.SetFloat("_Gamma",tile.Gamma);shader.SetFloat("_OpticalDensity",tile.OpticalDensity);shader.SetFloat("_Opacity",owner.motion.Opacity);shader.SetInt("_Colormap",tile.Colormap);shader.SetInt("_MaximumSteps",renderer.MaximumSteps);
                    shader.SetFloat("_VisibleHeightFraction",Mathf.Clamp01(renderer.VisibleHeightFractionProvider?.Invoke(volume.Entity.Key)??1));shader.SetVector("_VolumeHeightPlane",VolumeRenderer.HeightPlane(matrix));
                    var cuts=renderer.SourceSliceClipsProvider?.Invoke(volume.Entity.Key);int count=cuts?.Length??0;if(count>3)throw new InvalidOperationException("At most three volume source cuts are supported");
                    shader.SetInt("_VolumeSourceCutMask",(1<<count)-1);
                    for(int i=0;i<3;i++){var cut=i<count?cuts[i]:default;if(i<count&&(!float.IsFinite(cut.X)||!float.IsFinite(cut.Y)||!float.IsFinite(cut.Z)||!float.IsFinite(cut.W)||cut.X*cut.X+cut.Y*cut.Y+cut.Z*cut.Z<=0))throw new InvalidOperationException("Invalid source cut");shader.SetVector(i==0?"_VolumeSourceCut0":i==1?"_VolumeSourceCut1":"_VolumeSourceCut2",new Vector4(cut.X,cut.Y,cut.Z,cut.W));}
                    WorkspaceCircleClipBinding.Bind(shader,clip);
                    using(var commands=new CommandBuffer{name="Volume material grab query"}){
                        commands.DispatchCompute(shader,kernel,1,1,1);
                        fence=commands.CreateGraphicsFence(GraphicsFenceType.CPUSynchronisation,SynchronisationStageFlags.AllGPUOperations);
                        submitted=true;Graphics.ExecuteCommandBuffer(commands);
                    }
                    var buffer=output;var retained=lease;var key=volume.Entity.Key;ulong blob=volume.Blob;readbacks++;
                    try { AsyncGPUReadback.Request(buffer,request=>{
                        try{if(request.hasError)failed=true;if(!request.hasError&&Pending&&generation==token){var value=request.GetData<Vector4>()[0];var world=new Vector3(value.x,value.y,value.z);float distance=Vector3.Distance(ray.origin,world);
                            if(value.w>0&&float.IsFinite(world.sqrMagnitude)&&distance<=maxDistance&&distance<nearest){nearest=distance;best=new RecordingGeometryGrabHit(world,frame.inverse.MultiplyPoint3x4(world),frame,distance,key,PickPrimitiveKind.Volume,blob,sample,ray,clip);}
                        }}catch(Exception error){failed=true;Debug.LogWarning("Volume grab readback unavailable: "+error.Message);}finally{buffer.Dispose();retained.Dispose();readbacks--;Done();}
                    }); }catch{readbacks--;throw;}
                    output=null;lease=null;
                }
                catch(Exception error){failed=true;Debug.LogWarning("Volume grab query unavailable: "+error.Message);
                    if(submitted){var buffer=output;var retained=lease;readbacks++;DrainAfter(fence,()=>{buffer?.Dispose();retained?.Dispose();readbacks--;Done();});}
                    else{output?.Dispose();lease?.Dispose();Done();}
                }
            }
            return true;
            void Done(){if(--remaining!=0)return;DestroyShader(shader);Finish(token,failed?null:best,!failed);}
        }
        static void DestroyShader(ComputeShader shader){if(Application.isPlaying)UnityEngine.Object.Destroy(shader);else UnityEngine.Object.DestroyImmediate(shader);}
        static readonly System.Collections.Generic.List<(GraphicsFence fence,Action release)> drains=new();
        public static int PendingDrainCount=>drains.Count;
        public static int DrainErrorCount {get;private set;}
        static bool drainWarningIssued;
        static bool drainHooked;
        static void DrainAfter(GraphicsFence fence,Action release){
            drains.Add((fence,release));if(drainHooked)return;drainHooked=true;
            Application.onBeforeRender+=PollDrains;RenderPipelineManager.endFrameRendering+=PollFrame;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update+=PollDrains;
#endif
        }
        static void PollFrame(ScriptableRenderContext context,Camera[] cameras)=>PollDrains();
        static void PollDrains(){
            for(int i=drains.Count-1;i>=0;i--){bool ready=false;try{ready=drains[i].fence.passed;}catch(Exception error){
                    DrainErrorCount++;
                    if(!drainWarningIssued){drainWarningIssued=true;Debug.LogWarning("Volume grab GPU drain cannot establish completion; submitted resources retained: "+error.Message);}
                }
                if(!ready)continue;var release=drains[i].release;drains.RemoveAt(i);release();}
            if(drains.Count!=0||!drainHooked)return;drainHooked=false;Application.onBeforeRender-=PollDrains;RenderPipelineManager.endFrameRendering-=PollFrame;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update-=PollDrains;
#endif
        }
        void Finish(long token,RecordingGeometryGrabHit hit,bool conclusive=true){if(generation!=token||!Pending)return;LastResultWasMiss=conclusive&&hit==null;Pending=false;var callback=completion;completion=null;callback?.Invoke(hit);}
    }
}
