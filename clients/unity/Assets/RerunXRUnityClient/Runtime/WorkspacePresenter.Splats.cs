#nullable enable
using System;
using System.Linq;
using System.Threading.Tasks;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        public SplatRenderer? splats;
        public ComputeShader? splatSort;
        public int MaximumSplats=1000000,MaximumSplatDegree;
        public long SplatGpuBytes=256L*1024*1024;
        public int LastSplatUploadBytes{get;private set;}
        public bool PublishSplatView=true;
        Task? splatViewTask;double nextSplatView;Matrix4x4 lastSplatView;bool hasSplatView;int transparentTurn;
        void InitializeSplats(){if(splats!=null){splats.points=points;splats.motion=motion;splats.Diagnostic+=reason=>Status=reason;}}
        void ConfigureSplats(RerunXRSession session){session.EnableSplats=splats!=null&&splatSort!=null&&SystemInfo.supportsComputeShaders&&SystemInfo.graphicsShaderLevel>=45;session.MaxSplats=MaximumSplats;session.MaxSplatShDegree=MaximumSplatDegree;session.MaxSplatGpuBytes=checked((int)SplatGpuBytes);if(splats!=null)session.BlobUnavailable+=splats.CancelUnavailable;hasSplatView=false;nextSplatView=0;splatViewTask=null;}
        void ResetSplats(){splats?.ResetScene();points.Residency?.Splats?.Clear();hasSplatView=false;nextSplatView=0;splatViewTask=null;}
        void UpdateSplatPlayback(){if(splats!=null&&Session!=null)splats.Playing=Session.Timeline.Current.mode=="playing"||Session.Timeline.Current.mode=="follow_live";UpdateSplatView();}
        void PrepareSplats(SceneEntity[] representations)
        {
            if(splats==null||Session==null)return;var sources=representations.Where(e=>e.kind=="splats").ToArray();if(sources.Length==0&&splats.Residency==null)return;if(splats.Residency==null){splats.sorter=splatSort!;splats.Initialize(points.Residency.ConfigureSplats(SplatGpuBytes));}splats.SetScene(sources,Session.SceneRevision);SplatGpuBytes=Session.Scene.SplatGpuBytes;MaximumSplats=Session.Scene.MaximumSplats;MaximumSplatDegree=Session.Scene.MaximumSplatDegree;var gpu=splats.Residency??throw new InvalidOperationException("Splat residency initialization failed");if(gpu.BudgetBytes!=SplatGpuBytes)gpu.BudgetBytes=SplatGpuBytes;
        }
        void RetainTransparentResources(){if(Session==null)return;Session.RetainPresentationResources("volume",volumes!=null?volumes.RequiredBlobIds:Array.Empty<ulong>());Session.RetainPresentationResources("splats",splats!=null?splats.RequiredBlobIds:Array.Empty<ulong>());}
        void ApplyTransparentUploads(SceneEntity[] representations,ref int remaining)
        {
            LastVolumeUploadBytes=LastSplatUploadBytes=LastTensorUploadBytes=0;if(Session==null)return;var available=Math.Max(0,remaining);var time=motion.manipulating?.5:1.5;
            // Rotate class priority so continuous volumes, splats and Tensor
            // slices all make forward progress under the shared byte budget.
            int first=transparentTurn++%3;
            void Volume(){if(volumes==null||volumes.Residency==null)return;LastVolumeUploadBytes=volumes.Apply(Session.Blobs.Get,available,time);available-=LastVolumeUploadBytes;}
            void Splat(){if(splats==null||splats.Residency==null)return;LastSplatUploadBytes=splats.Apply(Session.Blobs.Get,available,time);available-=LastSplatUploadBytes;}
            void Tensor(){LastTensorUploadBytes=ApplyTensors(representations,available);available-=LastTensorUploadBytes;}
            for(int step=0;step<3;step++){switch((first+step)%3){case 0:Volume();break;case 1:Splat();break;default:Tensor();break;}}remaining=available;RetainTransparentResources();
        }
        void UpdateSplatView()
        {
            if(!PublishSplatView||Session==null||!Session.EnableSplats||!Ready||!fitted||!motion.ContentReady||motion.manipulating||points.view==null||!Session.Scene.Representations.Any(e=>e.kind=="splats"))return;
            var now=Time.unscaledTimeAsDouble;if(now<nextSplatView||splatViewTask!=null&&!splatViewTask.IsCompleted)return;
            var active=Session.Scene.Representations.FirstOrDefault(e=>e.kind=="splats"&&points.Allows(e.view_id));if(active==null)return;var camera=points.view;var scene=points.SceneMatrixFor(active.view_id);var matrix=camera.worldToCameraMatrix*scene;var changed=!hasSplatView;for(var i=0;i<16&&!changed;i++)changed=Mathf.Abs(matrix[i]-lastSplatView[i])>.02f;if(!changed)return;
            nextSplatView=now+2;lastSplatView=matrix;hasSplatView=true;var view=new float[16];for(var c=0;c<4;c++)for(var r=0;r<4;r++)view[c*4+r]=matrix[r,c];var p=camera.projectionMatrix;var focal=new[]{Mathf.Abs(p.m00)*Mathf.Max(1,camera.pixelWidth)*.5f,Mathf.Abs(p.m11)*Mathf.Max(1,camera.pixelHeight)*.5f};var tan=new[]{1/Mathf.Abs(p.m00),1/Mathf.Abs(p.m11)};splatViewTask=SendSplatView(Session,view,focal,tan);
        }
        async Task SendSplatView(RerunXRSession owner,float[] view,float[] focal,float[] tan)
        {
            try{await owner.UpdateSplatViewAsync(view,focal,tan,lifetime?.Token??default);}
            catch(OperationCanceledException){}
            catch(ControlRequestException error){if(ReferenceEquals(owner,Session))Debug.LogWarning("Splat view kept previous valid scene: "+error.Message);}
            catch(Exception error){if(ReferenceEquals(owner,Session))Debug.LogWarning("Splat view transport: "+error.Message);}
        }
        bool SelectedHasSplats()=>Session!=null&&SelectedEntity.HasValue&&Session.Scene.Representations.Any(e=>e.entity_idx==SelectedEntity.Value.EntityIndex&&e.kind=="splats");
        public void ChangeSplatDensity(int direction){if(Session==null||!Session.SupportsDynamicQuality||!SelectedHasSplats())return;var current=Session.Scene.MaximumSplats;var next=Mathf.Clamp(current+(direction<0?-125000:125000),1,1000000);if(next!=current)ExecuteReplayControl((session,cancellation)=>session.SetSplatQualityAsync(next,null,cancellation));}
        public void ChangeSplatDegree(int direction){if(Session==null||!Session.SupportsDynamicQuality||!SelectedHasSplats())return;var current=Session.Scene.MaximumSplatDegree;var next=Mathf.Clamp(current+(direction<0?-1:1),0,3);if(next!=current)ExecuteReplayControl((session,cancellation)=>session.SetSplatQualityAsync(null,next,cancellation));}
        void RefreshSplatControls(bool visible){if(WorkspacePanels==null||Session==null)return;WorkspacePanels.SetSplatControls(Session.Scene.MaximumSplats,Session.Scene.MaximumSplatDegree,visible&&Session.SupportsDynamicQuality&&SelectedHasSplats());}
    }
}
