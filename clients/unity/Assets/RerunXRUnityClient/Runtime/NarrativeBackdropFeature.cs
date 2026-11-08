using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RendererUtils;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;
namespace RerunXR.Presentation
{
    // Draw narration after copying the complete world, including transparent recording panels.
    public sealed class NarrativeBackdropFeature:ScriptableRendererFeature
    {
        public const int Layer=30;
        public static int Copied,Drawn;
        static readonly List<Transform> nodes=new List<Transform>();
        public static void SetLayer(Transform root){root.GetComponentsInChildren(true,nodes);foreach(var node in nodes)node.gameObject.layer=Layer;}
        BackdropPass pass;
        public override void Create(){pass=new BackdropPass();}
        public override void AddRenderPasses(ScriptableRenderer renderer,ref RenderingData data){if(NarrativeBrushVolume.RefractionVisible&&(data.cameraData.camera.cullingMask&(1<<Layer))!=0)renderer.EnqueuePass(pass);}
        sealed class BackdropPass:ScriptableRenderPass
        {
            static readonly int Scene=Shader.PropertyToID("_NarrativeSceneColor"),Size=Shader.PropertyToID("_NarrativeSceneColor_TexelSize");
            static readonly List<ShaderTagId> tags=new List<ShaderTagId>{new ShaderTagId("SRPDefaultUnlit"),new ShaderTagId("UniversalForward"),new ShaderTagId("UniversalForwardOnly")};
            sealed class MipData{public TextureHandle Scene;}
            sealed class DrawData{public RendererListHandle Renderers;public Vector4 Size;}
            public BackdropPass(){renderPassEvent=RenderPassEvent.AfterRenderingTransparents;requiresIntermediateTexture=true;}
            public override void RecordRenderGraph(RenderGraph graph,ContextContainer frame)
            {
                Copied++;var resources=frame.Get<UniversalResourceData>();var camera=frame.Get<UniversalCameraData>();var rendering=frame.Get<UniversalRenderingData>();var lights=frame.Get<UniversalLightData>();
                var descriptor=graph.GetTextureDesc(resources.activeColorTexture);descriptor.name="Scene behind narrative strokes";descriptor.msaaSamples=MSAASamples.None;descriptor.clearBuffer=false;descriptor.useMipMap=true;descriptor.autoGenerateMips=false;descriptor.filterMode=FilterMode.Trilinear;
                var scene=graph.CreateTexture(descriptor);
                graph.AddBlitPass(resources.activeColorTexture,scene,Vector2.one,Vector2.zero,passName:"Capture world behind narration");
                using(var builder=graph.AddUnsafePass<MipData>("Filter scene for stroke-density blur",out var data)){
                    data.Scene=scene;builder.UseTexture(scene,AccessFlags.ReadWrite);builder.AllowGlobalStateModification(true);builder.SetGlobalTextureAfterPass(scene,Scene);
                    builder.SetRenderFunc((MipData d,UnsafeGraphContext context)=>{RTHandle texture=d.Scene;context.cmd.GenerateMips(texture.rt);});
                }
                var drawing=RenderingUtils.CreateDrawingSettings(tags,rendering,camera,lights,SortingCriteria.CommonTransparent);
                var filtering=new FilteringSettings(RenderQueueRange.transparent,1<<Layer);
                var renderers=graph.CreateRendererList(new RendererListParams(rendering.cullResults,drawing,filtering));
                using(var builder=graph.AddRasterRenderPass<DrawData>("Narrative refraction, strokes and sharp text",out var data)){
                    data.Renderers=renderers;data.Size=new Vector4(1f/descriptor.width,1f/descriptor.height,descriptor.width,descriptor.height);
                    builder.UseRendererList(renderers);builder.UseTexture(scene);builder.SetRenderAttachment(resources.activeColorTexture,0,AccessFlags.ReadWrite);
                    builder.AllowGlobalStateModification(true);builder.AllowPassCulling(false);
                    builder.SetRenderFunc((DrawData d,RasterGraphContext context)=>{Drawn++;context.cmd.SetGlobalVector(Size,d.Size);context.cmd.DrawRendererList(d.Renderers);});
                }
            }
        }
    }
}
