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
        public const int MaximumCompositeVolumes=64;
        // Preserve camera XR/dynamic-resolution semantics while creating a sampled,
        // single-sample color target. This is also the contract used by descriptor proofs.
        public static TextureDesc CreateColorTargetDescriptor(RenderTextureDescriptor camera,int width,int height,GraphicsFormat format)
        {
            var result=new TextureDesc(camera){width=width,height=height,format=format,msaaSamples=MSAASamples.None,bindTextureMS=false,useMipMap=false,autoGenerateMips=false,enableRandomWrite=false,memoryless=RenderTextureMemoryless.None,isShadowMap=false,enableShadingRate=false,clearBuffer=true,clearColor=Color.clear,filterMode=FilterMode.Bilinear};
            result.useDynamicScaleExplicit=camera.useDynamicScaleExplicit;return result;
        }
        Material composite,panelDepth;VolumePass pass;
        public override void Create(){if(composite!=null)CoreUtils.Destroy(composite);if(panelDepth!=null)CoreUtils.Destroy(panelDepth);composite=CoreUtils.CreateEngineMaterial(Resources.Load<Shader>("VolumeComposite"));panelDepth=CoreUtils.CreateEngineMaterial(Resources.Load<Shader>("VolumePanelDepth"));composite.enableInstancing=true;panelDepth.enableInstancing=true;pass=new VolumePass(composite,panelDepth){renderPassEvent=RenderPassEvent.AfterRenderingTransparents};if(!owners.Contains(this))owners.Add(this);}
        public override void AddRenderPasses(ScriptableRenderer renderer,ref RenderingData data){Added++;if(composite!=null&&VolumeRenderer.Active.Exists(v=>v!=null&&v.LowResolutionDraws.Count>0))renderer.EnqueuePass(pass);}
        protected override void Dispose(bool disposing){owners.Remove(this);CoreUtils.Destroy(composite);CoreUtils.Destroy(panelDepth); }
        sealed class VolumePass:ScriptableRenderPass
        {
            readonly Material composite,panelDepth;
            const float MaximumColorBytes=64f*1024*1024;
            sealed class DepthData{public List<VolumePanelDepth.Draw> Draws;public Material Material;public Vector2Int Size;}
            sealed class DrawData{public List<VolumeRenderer.LowDraw> Draws;public Vector4 Size;}
            sealed class CompositeData{
                public TextureHandle Source;public Material Material;public Vector2Int Size;public readonly MaterialPropertyBlock Properties=new();
                public readonly Matrix4x4[] FromWorld=new Matrix4x4[MaximumCompositeVolumes];
                public readonly Vector4[] Circles=new Vector4[MaximumCompositeVolumes],Axes=new Vector4[MaximumCompositeVolumes];
            }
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
                var depthDescriptor=CreateColorTargetDescriptor(descriptor,descriptor.width,descriptor.height,depthFormat);depthDescriptor.clearColor=new Color(far,far,far,far);depthDescriptor.filterMode=FilterMode.Point;depthDescriptor.name="Recording surface depth for volumes";
                var uiDepth=graph.CreateTexture(depthDescriptor);
                using(var builder=graph.AddRasterRenderPass<DepthData>("Depth of recording panels and overlay coverage",out var data)){
                    data.Draws=VolumePanelDepth.Capture(camera.camera);data.Material=panelDepth;data.Size=new Vector2Int(descriptor.width,descriptor.height);
                    builder.SetRenderAttachment(uiDepth,0);builder.AllowGlobalStateModification(true);builder.SetGlobalTextureAfterPass(uiDepth,Shader.PropertyToID("_VolumePanelDepth"));builder.AllowPassCulling(false);
                    builder.SetRenderFunc((DepthData d,RasterGraphContext context)=>{context.cmd.SetViewport(new Rect(0,0,d.Size.x,d.Size.y));context.cmd.DisableScissorRect();foreach(var draw in d.Draws)context.cmd.DrawMesh(draw.Mesh,draw.Matrix,d.Material,0,0,draw.Properties);});
                }
                VolumeStereoCapture.Record(graph,uiDepth,"panel-depth",descriptor,camera.xr.enabled);
                var colorDescriptor=CreateColorTargetDescriptor(descriptor,width,height,GraphicsFormat.R16G16B16A16_SFloat);colorDescriptor.name="Adaptive MRI color";var texture=graph.CreateTexture(colorDescriptor);
                using(var builder=graph.AddRasterRenderPass<DrawData>("Adaptive MRI ray march",out var data)){// RenderGraph pools pass data; replace the snapshot instead of accumulating old draws.
                    data.Draws=draws;data.Size=new Vector4(width,height,1f/width,1f/height);builder.SetRenderAttachment(texture,0);builder.UseTexture(uiDepth);builder.AllowPassCulling(false);if(resources.cameraDepthTexture.IsValid())builder.UseTexture(resources.cameraDepthTexture);builder.AllowGlobalStateModification(true);builder.SetRenderFunc((DrawData d,RasterGraphContext context)=>{context.cmd.SetGlobalFloat("_VolumePanelDepthAvailable",1);context.cmd.SetGlobalFloat("_VolumeLowResPass",1);context.cmd.SetGlobalVector("_VolumeTargetSize",d.Size);foreach(var draw in d.Draws){
#if UNITY_EDITOR || DEVELOPMENT_BUILD
if(DiagnosticSkipRaymarch)continue;
#endif
Drawn++;context.cmd.DrawMesh(draw.Mesh,Matrix4x4.identity,draw.Material,0,0,draw.Properties);}context.cmd.SetGlobalFloat("_VolumeLowResPass",0);context.cmd.SetGlobalFloat("_VolumePanelDepthAvailable",0);});}
                var reducedDescriptor=descriptor;reducedDescriptor.width=width;reducedDescriptor.height=height;
                VolumeStereoCapture.Record(graph,texture,"raymarch",reducedDescriptor,camera.xr.enabled);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                if(DiagnosticSkipComposite)return;
#endif
                using(var builder=graph.AddRasterRenderPass<CompositeData>("Adaptive MRI depth-aware composite",out var data)){data.Source=texture;data.Material=composite;data.Size=new Vector2Int(descriptor.width,descriptor.height);
                    int count=0;foreach(var draw in draws){if(count>=MaximumCompositeVolumes)throw new System.InvalidOperationException("Volume circle coverage exceeds the bounded composite inventory");data.FromWorld[count]=draw.WorldFromVolume.inverse;var clip=draw.Clip;data.Circles[count]=new Vector4(clip.Center.x,clip.Center.y,clip.Center.z,clip.Radius*clip.Radius);data.Axes[count]=new Vector4(clip.Normal.x,clip.Normal.y,clip.Normal.z,clip.Enabled?(clip.FloorEnabled?2:1):0);count++;}
                    data.Properties.SetInteger("_CircleVolumeCount",count);data.Properties.SetMatrixArray("_CircleVolumeFromWorld",data.FromWorld);data.Properties.SetVectorArray("_CircleVolumes",data.Circles);data.Properties.SetVectorArray("_CircleVolumeAxes",data.Axes);data.Properties.SetVector("_VolumeTargetSize",new Vector4(width,height,1f/width,1f/height));data.Properties.SetVector("_BlitScaleBias",new Vector4(1,1,0,0));data.Properties.SetVector("_BlitTexture_TexelSize",new Vector4(1f/width,1f/height,width,height));
                    builder.UseTexture(texture);builder.UseTexture(uiDepth);if(resources.cameraDepthTexture.IsValid())builder.UseTexture(resources.cameraDepthTexture);builder.SetRenderAttachment(resources.activeColorTexture,0,AccessFlags.ReadWrite);builder.AllowPassCulling(false);builder.SetRenderFunc((CompositeData d,RasterGraphContext context)=>{Composited++;context.cmd.SetViewport(new Rect(0,0,d.Size.x,d.Size.y));RTHandle source=d.Source;d.Properties.SetTexture("_BlitTexture",source.rt);context.cmd.DrawProcedural(Matrix4x4.identity,d.Material,0,MeshTopology.Triangles,3,1,d.Properties);});}
                VolumeStereoCapture.Record(graph,resources.activeColorTexture,"composite",descriptor,camera.xr.enabled);
            }
        }
    }
}
