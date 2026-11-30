using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RendererUtils;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;
using UnityEngine.Experimental.Rendering;
namespace RerunXR.Presentation
{
    // Draw narration after copying the complete world, including transparent recording panels.
    public sealed class NarrativeBackdropFeature:ScriptableRendererFeature
    {
        public const int Layer=30;
        public const int CloudQueue=3999;
        public const int OrbLayer=29;
        public const int PointerLayer=26; // Reserved exclusively for beam/tip renderers.
        public static int Copied,Drawn;
        public static int OrbDrawn,PointerDrawn;
        public static int PointerDrawnFrame=-1,PointerDrawsThisFrame,PointerCameraId;
        static readonly Dictionary<int,int> pointerCameraDraws=new();
        public static int PointerDrawsForCamera(int cameraId,int frame)=>frame==PointerDrawnFrame&&pointerCameraDraws.TryGetValue(cameraId,out var draws)?draws:0;
        static void CountPointerDraw(int cameraId)
        {
            int frame=Time.frameCount;
            if(PointerDrawnFrame!=frame){PointerDrawnFrame=frame;PointerDrawsThisFrame=0;pointerCameraDraws.Clear();}
            PointerCameraId=cameraId;PointerDrawsThisFrame++;PointerDrawn++;
            pointerCameraDraws.TryGetValue(cameraId,out int count);pointerCameraDraws[cameraId]=count+1;
        }
        static readonly List<Transform> nodes=new List<Transform>();
        public static void SetLayer(Transform root){root.GetComponentsInChildren(true,nodes);foreach(var node in nodes)node.gameObject.layer=Layer;}
        BackdropPass pass;ForegroundPass foreground;OrbPass orbPass;
        TrackedHandPass trackedHandPass;
        PointerPass pointers;
        public override void Create(){pass=new BackdropPass();foreground=new ForegroundPass();orbPass=new OrbPass();trackedHandPass=new TrackedHandPass();pointers=new PointerPass();}
        public override void AddRenderPasses(ScriptableRenderer renderer,ref RenderingData data)
        {
            int mask=data.cameraData.camera.cullingMask;
            if((mask&(1<<Layer))!=0){if(NarrativeBrushVolume.HasVisibleClouds)renderer.EnqueuePass(pass);renderer.EnqueuePass(foreground);}
            if(NarratorCoordinator.Active?.SphereRenderingReady==true&&(mask&(1<<OrbLayer))!=0)renderer.EnqueuePass(orbPass);
            if (TrackedHandPresentation.TryGet(data.cameraData.camera, out _, out _, out _))
                renderer.EnqueuePass(trackedHandPass);
            if((mask&(1<<PointerLayer))!=0)renderer.EnqueuePass(pointers);
        }
        // Use the existing pointer shader and camera XR renderer-list path on
        // the same eye target as the hand pass, before postprocessing/final blit.
        // The dedicated layer is excluded from ordinary transparents: one draw,
        // preserving authored alpha instead of blending the pointer twice.
        sealed class PointerPass : ScriptableRenderPass
        {
            static readonly List<ShaderTagId> tags=new(){new ShaderTagId("SRPDefaultUnlit")};
            sealed class DrawData { public RendererListHandle Renderers; public int CameraId; }
            public PointerPass(){renderPassEvent=(RenderPassEvent)((int)RenderPassEvent.AfterRenderingTransparents+6);requiresIntermediateTexture=true;}
            public override void RecordRenderGraph(RenderGraph graph,ContextContainer frame)
            {
                var resources=frame.Get<UniversalResourceData>();var camera=frame.Get<UniversalCameraData>();var rendering=frame.Get<UniversalRenderingData>();var lights=frame.Get<UniversalLightData>();
                var drawing=RenderingUtils.CreateDrawingSettings(tags,rendering,camera,lights,SortingCriteria.CommonTransparent);
                var renderers=graph.CreateRendererList(new RendererListParams(rendering.cullResults,drawing,new FilteringSettings(RenderQueueRange.transparent,1<<PointerLayer)));
                LaserStereoCapture.Record(graph,resources.activeColorTexture,camera,"before-pointers");
                using(var builder=graph.AddRasterRenderPass<DrawData>("Hand beams and tips after application overlays",out var data))
                {
                    data.Renderers=renderers;data.CameraId=camera.camera.GetInstanceID();builder.UseRendererList(renderers);
                    builder.SetRenderAttachment(resources.activeColorTexture,0,AccessFlags.ReadWrite);
                    if(camera.xr.enabled)
                    {
                        // Match URP DrawObjectsPass and BeginRenderGraphXRRendering:
                        // mobile XR intermediates support foveation only at the default viewport.
                        var platform=Application.platform;
                        bool mobile=platform==RuntimePlatform.Android||platform==RuntimePlatform.WSAPlayerX86||platform==RuntimePlatform.WSAPlayerX64||platform==RuntimePlatform.WSAPlayerARM;
                        bool intermediateCompatible=!mobile||XRSystem.GetRenderViewportScale()==1f;
                        builder.EnableFoveatedRasterization(camera.xr.supportsFoveatedRendering&&(intermediateCompatible||resources.isActiveTargetBackBuffer));
                        builder.SetExtendedFeatureFlags(ExtendedFeatureFlags.MultiviewRenderRegionsCompatible);
                    }
                    // No depth attachment; the unchanged shader is ZTest Always/ZWrite Off.
                    builder.AllowPassCulling(false);
                    builder.SetRenderFunc((DrawData d,RasterGraphContext context)=>{CountPointerDraw(d.CameraId);context.cmd.DrawRendererList(d.Renderers);});
                }
                LaserStereoCapture.Record(graph,resources.activeColorTexture,camera,"after-pointers");
            }
        }
        sealed class TrackedHandPass : ScriptableRenderPass
        {
            sealed class DrawData
            {
                public SkinnedMeshRenderer Left, Right;
                public Material Material;
            }

            public TrackedHandPass()
            {
                renderPassEvent = (RenderPassEvent)((int)RenderPassEvent.AfterRenderingTransparents + 5);
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
            {
                var camera = frame.Get<UniversalCameraData>().camera;
                if (!TrackedHandPresentation.TryGet(camera, out var material, out var left, out var right))
                    return;
                var resources = frame.Get<UniversalResourceData>();
                // Use a private depth buffer so the two hands occlude each other without
                // altering the camera depth used by later rendering passes.
                var color = graph.GetRenderTargetInfo(resources.activeColorTexture);
                var depth = graph.CreateTexture(new TextureDesc(color.width, color.height)
                {
                    name = "Tracked hand depth",
                    format = CoreUtils.GetDefaultDepthStencilFormat(),
                    slices = color.volumeDepth,
                    dimension = color.volumeDepth > 1 ? TextureDimension.Tex2DArray : TextureDimension.Tex2D,
                    msaaSamples = (MSAASamples)color.msaaSamples,
                    clearBuffer = true,
                    memoryless = RenderTextureMemoryless.Depth,
                });

                using (var builder = graph.AddRasterRenderPass<DrawData>("Tracked hand silhouettes", out var data))
                {
                    data.Left = left;
                    data.Right = right;
                    data.Material = material;
                    builder.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.ReadWrite);
                    builder.SetRenderAttachmentDepth(depth, AccessFlags.ReadWrite);
                    builder.SetRenderFunc((DrawData draw, RasterGraphContext context) =>
                    {
                        // Both hands populate depth before their nearest surfaces are shaded.
                        for (int pass = 0; pass < 2; pass++)
                        {
                            if (draw.Left != null) context.cmd.DrawRenderer(draw.Left, draw.Material, 0, pass);
                            if (draw.Right != null) context.cmd.DrawRenderer(draw.Right, draw.Material, 0, pass);
                        }
                    });
                }
            }
        }

        // Independent of refraction: no camera-color copy, mip chain, sampling or full-screen work for the orb.
        sealed class OrbPass:ScriptableRenderPass
        {
            static readonly List<ShaderTagId> tags=new List<ShaderTagId>{new ShaderTagId("NarratorOrb")};
            sealed class DrawData{public RendererListHandle Renderers;}
            public OrbPass(){renderPassEvent=(RenderPassEvent)((int)RenderPassEvent.AfterRenderingTransparents+4);}
            public override void RecordRenderGraph(RenderGraph graph,ContextContainer frame)
            {
                var resources=frame.Get<UniversalResourceData>();var camera=frame.Get<UniversalCameraData>();var rendering=frame.Get<UniversalRenderingData>();var lights=frame.Get<UniversalLightData>();
                var drawing=RenderingUtils.CreateDrawingSettings(tags,rendering,camera,lights,SortingCriteria.CommonTransparent);
                var renderers=graph.CreateRendererList(new RendererListParams(rendering.cullResults,drawing,new FilteringSettings(RenderQueueRange.transparent,1<<OrbLayer)));
                using(var builder=graph.AddRasterRenderPass<DrawData>("Persistent narrator above narrative and menu UI",out var data))
                {
                    data.Renderers=renderers;builder.UseRendererList(renderers);builder.SetRenderAttachment(resources.activeColorTexture,0,AccessFlags.ReadWrite);builder.AllowPassCulling(false);
                    builder.SetRenderFunc((DrawData d,RasterGraphContext context)=>{OrbDrawn++;context.cmd.DrawRendererList(d.Renderers);});
                }
            }
        }
        // Foreground has no dependency on a cloud, refraction material or scene copy.
        sealed class ForegroundPass:ScriptableRenderPass
        {
            static readonly List<ShaderTagId> tags=new(){new ShaderTagId("SRPDefaultUnlit"),new ShaderTagId("UniversalForward"),new ShaderTagId("UniversalForwardOnly")};
            sealed class Data{public RendererListHandle Models,Ui;}
            public ForegroundPass(){renderPassEvent=(RenderPassEvent)((int)RenderPassEvent.AfterRenderingTransparents+3);}
            public override void RecordRenderGraph(RenderGraph graph,ContextContainer frame)
            {
                var resources=frame.Get<UniversalResourceData>();var camera=frame.Get<UniversalCameraData>();var rendering=frame.Get<UniversalRenderingData>();var lights=frame.Get<UniversalLightData>();
                var drawing=RenderingUtils.CreateDrawingSettings(tags,rendering,camera,lights,SortingCriteria.CommonTransparent);
                var models=graph.CreateRendererList(new RendererListParams(rendering.cullResults,drawing,new FilteringSettings(new RenderQueueRange(0,CloudQueue-1),1<<Layer)));
                var ui=graph.CreateRendererList(new RendererListParams(rendering.cullResults,drawing,new FilteringSettings(new RenderQueueRange(CloudQueue+1,5000),1<<Layer)));
                using(var builder=graph.AddRasterRenderPass<Data>("Independent sharp narrative foreground",out var data)){
                    data.Models=models;data.Ui=ui;builder.UseRendererList(models);builder.UseRendererList(ui);builder.SetRenderAttachment(resources.activeColorTexture,0,AccessFlags.ReadWrite);
                    builder.SetRenderFunc((Data d,RasterGraphContext context)=>{context.cmd.DrawRendererList(d.Models);context.cmd.DrawRendererList(d.Ui);});
                }
            }
        }
        sealed class BackdropPass:ScriptableRenderPass
        {
            static readonly int Scene=Shader.PropertyToID("_NarrativeSceneColor"),Size=Shader.PropertyToID("_NarrativeSceneColor_TexelSize");
            static readonly List<ShaderTagId> tags=new List<ShaderTagId>{new ShaderTagId("SRPDefaultUnlit"),new ShaderTagId("UniversalForward"),new ShaderTagId("UniversalForwardOnly")};
            sealed class MipData{public TextureHandle Scene;}
            sealed class DrawData{public RendererListHandle Renderers;public Vector4 Size;}
            public BackdropPass(){renderPassEvent=(RenderPassEvent)((int)RenderPassEvent.AfterRenderingTransparents+2);requiresIntermediateTexture=true;}
            public override void RecordRenderGraph(RenderGraph graph,ContextContainer frame)
            {
                Copied++;var resources=frame.Get<UniversalResourceData>();var camera=frame.Get<UniversalCameraData>();var rendering=frame.Get<UniversalRenderingData>();var lights=frame.Get<UniversalLightData>();
                var descriptor=graph.GetTextureDesc(resources.activeColorTexture);descriptor.name="Scene behind narrative strokes";descriptor.msaaSamples=MSAASamples.None;descriptor.bindTextureMS=false;descriptor.depthBufferBits=DepthBits.None;descriptor.enableRandomWrite=false;descriptor.memoryless=RenderTextureMemoryless.None;descriptor.clearBuffer=false;descriptor.useMipMap=true;descriptor.autoGenerateMips=false;descriptor.filterMode=FilterMode.Trilinear;
                var scene=graph.CreateTexture(descriptor);
                graph.AddBlitPass(resources.activeColorTexture,scene,Vector2.one,Vector2.zero,passName:"Capture world behind narration");
                using(var builder=graph.AddUnsafePass<MipData>("Filter scene for stroke-density blur",out var data)){
                    data.Scene=scene;builder.UseTexture(scene,AccessFlags.ReadWrite);builder.AllowGlobalStateModification(true);builder.SetGlobalTextureAfterPass(scene,Scene);
                    builder.SetRenderFunc((MipData d,UnsafeGraphContext context)=>{RTHandle texture=d.Scene;context.cmd.GenerateMips(texture.rt);});
                }
                var drawing=RenderingUtils.CreateDrawingSettings(tags,rendering,camera,lights,SortingCriteria.CommonTransparent);
                var filtering=new FilteringSettings(new RenderQueueRange(CloudQueue,CloudQueue),1<<Layer);
                var renderers=graph.CreateRendererList(new RendererListParams(rendering.cullResults,drawing,filtering));
                using(var builder=graph.AddRasterRenderPass<DrawData>("Physical narrative clouds",out var data)){
                    data.Renderers=renderers;data.Size=new Vector4(1f/descriptor.width,1f/descriptor.height,descriptor.width,descriptor.height);
                    builder.UseRendererList(renderers);builder.UseTexture(scene);builder.SetRenderAttachment(resources.activeColorTexture,0,AccessFlags.ReadWrite);
                    builder.AllowGlobalStateModification(true);builder.AllowPassCulling(false);
                    builder.SetRenderFunc((DrawData d,RasterGraphContext context)=>{Drawn++;context.cmd.SetGlobalVector(Size,d.Size);context.cmd.DrawRendererList(d.Renderers);});
                }

            }
        }
    }
}
