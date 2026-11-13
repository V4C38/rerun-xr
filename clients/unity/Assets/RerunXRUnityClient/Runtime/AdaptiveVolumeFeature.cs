using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
namespace RerunXR.Presentation
{
    // Only the volume receives a reduced target. UI and other scientific views retain their native targets.
    public sealed class AdaptiveVolumeFeature:ScriptableRendererFeature
    {
        public static int Added,Recorded,Drawn,Composited;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        public static bool DiagnosticSkipRaymarch,DiagnosticSkipComposite;
#endif
        static readonly List<AdaptiveVolumeFeature> owners=new();
        public static bool Available=>owners.Exists(owner=>owner!=null&&owner.isActive&&owner.composite!=null);
        Material composite,panelDepth;VolumePass pass;
        public override void Create(){if(composite!=null)CoreUtils.Destroy(composite);if(panelDepth!=null)CoreUtils.Destroy(panelDepth);composite=CoreUtils.CreateEngineMaterial(Resources.Load<Shader>("VolumeComposite"));panelDepth=CoreUtils.CreateEngineMaterial(Resources.Load<Shader>("VolumePanelDepth"));pass=new VolumePass(composite,panelDepth){renderPassEvent=RenderPassEvent.AfterRenderingTransparents};if(!owners.Contains(this))owners.Add(this);}
        public override void AddRenderPasses(ScriptableRenderer renderer,ref RenderingData data){Added++;if(composite!=null&&VolumeRenderer.Active.Exists(v=>v!=null&&v.LowResolutionDraws.Count>0))renderer.EnqueuePass(pass);}
        protected override void Dispose(bool disposing){owners.Remove(this);CoreUtils.Destroy(composite);CoreUtils.Destroy(panelDepth); }
        sealed class VolumePass:ScriptableRenderPass
        {
            readonly Material composite,panelDepth;
            const float MaximumColorBytes=64f*1024*1024;
            sealed class DepthData{public List<VolumePanelDepth.Draw> Draws;public Material Material;public Vector2Int Size;}
            sealed class DrawData{public List<VolumeRenderer.LowDraw> Draws;public Vector4 Size;}
            sealed class CompositeData{public TextureHandle Source;public Material Material;public Vector2Int Size;}
            public VolumePass(Material material,Material depth){composite=material;panelDepth=depth;ConfigureInput(ScriptableRenderPassInput.Depth);}
            public override void RecordRenderGraph(RenderGraph graph,ContextContainer frame)
            {
                Recorded++;var camera=frame.Get<UniversalCameraData>();var resources=frame.Get<UniversalResourceData>();
                float scale=1;var draws=new List<VolumeRenderer.LowDraw>();foreach(var owner in VolumeRenderer.Active)if(owner!=null){int before=draws.Count;foreach(var draw in owner.LowResolutionDraws)if((draw.Camera==null||draw.Camera==camera.camera)&&(camera.camera.cullingMask&(1<<draw.Layer))!=0)draws.Add(draw);if(draws.Count>before)scale=Mathf.Min(scale,owner.ResolutionScale);}
                if(draws.Count==0)return;var descriptor=camera.cameraTargetDescriptor;int slices=Mathf.Max(1,descriptor.volumeDepth);
                int width=Mathf.Max(1,Mathf.RoundToInt(descriptor.width*scale)),height=Mathf.Max(1,Mathf.RoundToInt(descriptor.height*scale));float bounded=Mathf.Min(1,Mathf.Sqrt(MaximumColorBytes/(width*(float)height*slices*8)));width=Mathf.Max(1,Mathf.FloorToInt(width*bounded));height=Mathf.Max(1,Mathf.FloorToInt(height*bounded));
                // One pipeline serves native and reduced resolution; recording surfaces
                // contribute only to the volume's private ray-termination depth input.
                const float far=65504;
                var depthFormat=SystemInfo.IsFormatSupported(GraphicsFormat.R32_SFloat,GraphicsFormatUsage.Render|GraphicsFormatUsage.Blend)?GraphicsFormat.R32_SFloat:GraphicsFormat.R16G16B16A16_SFloat;
                var uiDepth=graph.CreateTexture(new TextureDesc(descriptor.width,descriptor.height){dimension=descriptor.dimension,slices=slices,colorFormat=depthFormat,clearBuffer=true,clearColor=new Color(far,far,far,far),filterMode=FilterMode.Point,name="Recording surface depth for volumes"});
                using(var builder=graph.AddRasterRenderPass<DepthData>("Depth of recording panels and overlay coverage",out var data)){
                    data.Draws=VolumePanelDepth.Capture(camera.camera);data.Material=panelDepth;data.Size=new Vector2Int(descriptor.width,descriptor.height);
                    builder.SetRenderAttachment(uiDepth,0);builder.AllowGlobalStateModification(true);builder.SetGlobalTextureAfterPass(uiDepth,Shader.PropertyToID("_VolumePanelDepth"));builder.AllowPassCulling(false);
                    builder.SetRenderFunc((DepthData d,RasterGraphContext context)=>{context.cmd.SetViewport(new Rect(0,0,d.Size.x,d.Size.y));context.cmd.DisableScissorRect();foreach(var draw in d.Draws)context.cmd.DrawMesh(draw.Mesh,draw.Matrix,d.Material,0,0,draw.Properties);});
                }
                var texture=graph.CreateTexture(new TextureDesc(width,height){dimension=descriptor.dimension,slices=slices,colorFormat=GraphicsFormat.R16G16B16A16_SFloat,clearBuffer=true,clearColor=Color.clear,filterMode=FilterMode.Bilinear,name="Adaptive MRI color"});
                using(var builder=graph.AddRasterRenderPass<DrawData>("Adaptive MRI ray march",out var data)){// RenderGraph pools pass data; replace the snapshot instead of accumulating old draws.
                    data.Draws=draws;data.Size=new Vector4(width,height,1f/width,1f/height);builder.SetRenderAttachment(texture,0);builder.UseTexture(uiDepth);builder.AllowPassCulling(false);if(resources.cameraDepthTexture.IsValid())builder.UseTexture(resources.cameraDepthTexture);builder.AllowGlobalStateModification(true);builder.SetRenderFunc((DrawData d,RasterGraphContext context)=>{context.cmd.SetGlobalFloat("_VolumePanelDepthAvailable",1);context.cmd.SetGlobalFloat("_VolumeLowResPass",1);context.cmd.SetGlobalVector("_VolumeTargetSize",d.Size);foreach(var draw in d.Draws){
#if UNITY_EDITOR || DEVELOPMENT_BUILD
if(DiagnosticSkipRaymarch)continue;
#endif
Drawn++;context.cmd.DrawMesh(draw.Mesh,Matrix4x4.identity,draw.Material,0,0,draw.Properties);}context.cmd.SetGlobalFloat("_VolumeLowResPass",0);context.cmd.SetGlobalFloat("_VolumePanelDepthAvailable",0);});}
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                if(DiagnosticSkipComposite)return;
#endif
                using(var builder=graph.AddRasterRenderPass<CompositeData>("Adaptive MRI depth-aware composite",out var data)){data.Source=texture;data.Material=composite;data.Size=new Vector2Int(descriptor.width,descriptor.height);builder.UseTexture(texture);builder.UseTexture(uiDepth);if(resources.cameraDepthTexture.IsValid())builder.UseTexture(resources.cameraDepthTexture);builder.SetRenderAttachment(resources.activeColorTexture,0,AccessFlags.ReadWrite);builder.AllowPassCulling(false);builder.SetRenderFunc((CompositeData d,RasterGraphContext context)=>{Composited++;context.cmd.SetViewport(new Rect(0,0,d.Size.x,d.Size.y));Blitter.BlitTexture(context.cmd,d.Source,new Vector4(1,1,0,0),d.Material,0);});}
            }
        }
    }
}
