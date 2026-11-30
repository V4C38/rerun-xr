using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;

namespace RerunXR.Presentation
{
    /// <summary>Opt-in development readback of the real XR pointer stage, never a simulated eye camera.
    /// Write a fresh token to persistentDataPath/capture-laser-stereo.request. No request means no GPU work.</summary>
    public static class LaserStereoCapture
    {
        sealed class Data { public TextureHandle Source,Snapshot; public UniversalCameraData Camera; public Matrix4x4[] Projections; public string Folder,Stage; public JObject Receipt; public int[] Slices; public int CameraId,Frame; }
        static readonly Dictionary<string,string> captured = new Dictionary<string,string>();
        static readonly Dictionary<string,string> pending = new Dictionary<string,string>();
        const long MaximumPixels = 16L * 1024 * 1024;

        public static void Record(RenderGraph graph,TextureHandle source,UniversalCameraData camera,string stage)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            string requestPath=Path.Combine(Application.persistentDataPath,"capture-laser-stereo.request");
            string token;
            try {
                if(!File.Exists(requestPath))return;
                token=File.ReadAllText(requestPath).Trim();
            } catch(Exception error) { Debug.LogWarning("LASER_STEREO_CAPTURE request unavailable: "+error.GetType().Name);return; }
            if(token.Length==0||token.Length>64||token.Any(c=>!char.IsLetterOrDigit(c)&&c!='-'&&c!='_'))return;
            // Only the application's actual main view may consume a token. An offscreen recording view cannot steal it.
            if(camera.camera==null||camera.camera!=Camera.main)return;
            if(captured.TryGetValue(stage,out var previous)&&previous==token)return;
            captured[stage]=token;
            string folder=Path.Combine(Application.persistentDataPath,"laser-stereo-captures",token);
            var receipt=new JObject {
                ["schema"]=1,["token"]=token,["stage"]=stage,["frame"]=Time.frameCount,
                ["utc"]=DateTime.UtcNow.ToString("O"),["application_identifier"]=Application.identifier,["application_build_guid"]=Application.buildGUID,["unity_version"]=Application.unityVersion,
                ["scope"]="actual-XR-rendergraph-pointer-stage",["qualified"]=false,
                ["capture_supported"]=false,["capture_completed"]=false,["wearer_acceptance_verified"]=false,
                ["graphics_api"]=SystemInfo.graphicsDeviceType.ToString(),["graphics_device"]=SystemInfo.graphicsDeviceName,
                ["narrative_clouds_visible"]=NarrativeBrushVolume.HasVisibleClouds,
                ["camera_name"]=camera.camera.name,["camera_instance_id"]=camera.camera.GetInstanceID(),
                ["camera_culling_mask"]=camera.camera.cullingMask,["stereo_enabled"]=camera.camera.stereoEnabled,
                ["actual_xr_enabled"]=camera.xr.enabled,["single_pass_enabled"]=camera.xr.singlePassEnabled,
                ["xr_view_count"]=camera.xr.viewCount,["multipass_id"]=camera.xr.multipassId,
                ["xr_supports_foveated_rendering"]=camera.xr.supportsFoveatedRendering,["device_foveated_rendering_caps"]=SystemInfo.foveatedRenderingCaps.ToString(),
                ["graphics_uv_starts_at_top"]=SystemInfo.graphicsUVStartsAtTop,
                ["color_encoding"]="linear RGB quantized to RGBA8 diagnostic snapshot",
                ["limitations"]=new JArray("Stage capture is not compositor or physical appearance acceptance","No mono or paired-perspective fallback is accepted")
            };
            try {
                Directory.CreateDirectory(folder);
                var descriptor=graph.GetTextureDesc(source);var info=graph.GetRenderTargetInfo(source);
                receipt["source"]=new JObject {
                    ["name"]=descriptor.name,["width"]=info.width,["height"]=info.height,
                    ["array_slices"]=info.volumeDepth,["dimension"]=descriptor.dimension.ToString(),
                    ["format"]=info.format.ToString(),["msaa_samples"]=info.msaaSamples,["bind_ms"]=descriptor.bindTextureMS
                };
                if(!SystemInfo.supportsAsyncGPUReadback){Unsupported(folder,stage,receipt,"Async GPU readback unavailable");return;}
                if(!camera.xr.enabled||!camera.xr.singlePassEnabled||camera.xr.viewCount!=2||
                    descriptor.dimension!=TextureDimension.Tex2DArray||info.volumeDepth!=2){
                    Unsupported(folder,stage,receipt,"Actual single-pass XR two-eye texture array required");return;
                }
                var slices=new[]{camera.xr.GetTextureArraySlice(0),camera.xr.GetTextureArraySlice(1)};
                if(slices.Any(slice=>slice<0||slice>=2)||slices[0]==slices[1]){Unsupported(folder,stage,receipt,"XR view-to-slice mapping is not two distinct array layers");return;}
                if(info.width<=0||info.height<=0||(long)info.width*info.height*2>MaximumPixels){Unsupported(folder,stage,receipt,"Stage exceeds bounded diagnostic readback");return;}
                // URP's utility blit resolves color MSAA through its ordinary resolved sampling path.
                // Explicit multisample binding needs a dedicated resolve shader; never silently sample it as Texture2DArray.
                if(info.msaaSamples>1&&descriptor.bindTextureMS){Unsupported(folder,stage,receipt,"Explicitly bound multisample color source cannot use the audited resolved-sampling capture path");return;}
                var pointerRenderers=PointerRenderers();receipt["visible_pointer_renderers"]=pointerRenderers;
                if(pointerRenderers.Count==0){
                    if(!pending.TryGetValue(stage,out var waiting)||waiting!=token){receipt["status"]="awaiting-visible-pointer";Write(folder,stage,receipt);pending[stage]=token;}
                    captured.Remove(stage);return;
                }
                var pattern=AndroidNativeLaserProbe.ActivePattern;
                bool patternMatches=pattern!=null&&(int?)pattern["camera_instance_id"]==camera.camera.GetInstanceID()&&
                    (int?)pattern["frame"]==Time.frameCount&&(bool?)pattern["fixture_visible"]==true;
                receipt["native_probe_pattern_status"]=patternMatches?"available-same-camera-frame":"unavailable";
                if(patternMatches)receipt["native_probe_pattern"]=pattern.DeepClone();
                else receipt["native_probe_pattern_unavailable_reason"]=pattern==null?"No active diagnostic pattern":"Pattern is hidden or belongs to a different camera/frame";
                var projections=new[]{camera.GetProjectionMatrix(0),camera.GetProjectionMatrix(1)};
                var views=new JArray();for(int eye=0;eye<2;eye++)views.Add(new JObject {
                    ["eye_index"]=eye,["texture_array_slice"]=slices[eye],
                    ["view_matrix"]=Matrix(camera.xr.GetViewMatrix(eye)),["projection_matrix"]=Matrix(camera.xr.GetProjMatrix(eye)),
                    ["camera_projection_matrix"]=Matrix(projections[eye]),["viewport"]=new JArray(camera.xr.GetViewport(eye).x,camera.xr.GetViewport(eye).y,camera.xr.GetViewport(eye).width,camera.xr.GetViewport(eye).height)
                });receipt["views"]=views;
                var snapshotDescriptor=descriptor;
                snapshotDescriptor.name="Actual XR pointer diagnostic snapshot";
                snapshotDescriptor.format=GraphicsFormat.R8G8B8A8_UNorm;
                snapshotDescriptor.msaaSamples=MSAASamples.None;snapshotDescriptor.bindTextureMS=false;
                snapshotDescriptor.depthBufferBits=DepthBits.None;snapshotDescriptor.memoryless=RenderTextureMemoryless.None;
                snapshotDescriptor.useMipMap=false;snapshotDescriptor.autoGenerateMips=false;
                snapshotDescriptor.enableRandomWrite=false;snapshotDescriptor.clearBuffer=false;
                var snapshot=graph.CreateTexture(snapshotDescriptor);
                receipt["snapshot"]=new JObject { ["array_slices"]=2,["msaa_samples"]=1,["format"]=snapshotDescriptor.format.ToString(),
                    ["resolve"]=info.msaaSamples>1?"URP AddBlitPass resolved color sampling, all two slices":"URP AddBlitPass, all two slices" };
                graph.AddBlitPass(source,snapshot,Vector2.one,Vector2.zero,numSlices:2,passName:"Snapshot actual XR pointer eye layers");
                using(var builder=graph.AddUnsafePass<Data>("Read back actual XR pointer eye layers",out var data)) {
                    data.Source=source;data.Camera=camera;data.Projections=projections;data.Snapshot=snapshot;data.Folder=folder;data.Stage=stage;data.Receipt=receipt;data.Slices=slices;data.CameraId=camera.camera.GetInstanceID();data.Frame=Time.frameCount;
                    builder.UseTexture(source,AccessFlags.Read);builder.UseTexture(snapshot,AccessFlags.Read);builder.AllowPassCulling(false);
                    builder.SetRenderFunc((Data d,UnsafeGraphContext context)=> {
                        RTHandle sourceHandle=d.Source;
                        bool flipped=d.Camera.IsRenderTargetProjectionMatrixFlipped(sourceHandle);
                        d.Receipt["projection_matrix_flipped"]=flipped;
                        d.Receipt["gpu_projection_method"]="URP public RenderGraph target flip + GL.GetGPUProjectionMatrix(camera.GetProjectionMatrix(eye),flip)";
                        var capturedViews=(JArray)d.Receipt["views"];
                        for(int eye=0;eye<2;eye++)capturedViews[eye]["gpu_projection_matrix"]=Matrix(GL.GetGPUProjectionMatrix(d.Projections[eye],flipped));
                        RTHandle handle=d.Snapshot;var texture=handle.rt;
                        d.Receipt["pointer_pass_execution_total"]=NarrativeBackdropFeature.PointerDrawn;
                        d.Receipt["pointer_pass_draws_this_camera_frame"]=NarrativeBackdropFeature.PointerDrawsForCamera(d.CameraId,d.Frame);
                        d.Receipt["pointer_pass_frame"]=NarrativeBackdropFeature.PointerDrawnFrame;
                        d.Receipt["pointer_draws_all_cameras_frame"]=NarrativeBackdropFeature.PointerDrawsThisFrame;
                        if(texture==null||texture.dimension!=TextureDimension.Tex2DArray||texture.volumeDepth!=2||texture.antiAliasing!=1){Unsupported(d.Folder,d.Stage,d.Receipt,"Snapshot is not an accessible resolved two-layer render texture");return;}
                        int width=texture.width,height=texture.height;
                        try {
                            context.cmd.RequestAsyncReadback(texture,0,TextureFormat.RGBA32,readback=> {
                                try {
                                    if(readback.hasError){Unsupported(d.Folder,d.Stage,d.Receipt,"GPU readback failed");return;}
                                    if(readback.layerCount!=2||readback.layerDataSize!=width*height*4){Unsupported(d.Folder,d.Stage,d.Receipt,"GPU readback did not expose two complete RGBA8 layers");return;}
                                    var eyes=new JArray();
                                    for(int eye=0;eye<2;eye++) {
                                        // GetData defaults to layer zero. Request the mapped layer explicitly; never split layer zero into pretend eyes.
                                        var values=readback.GetData<Color32>(d.Slices[eye]);
                                        if(values.Length!=width*height)throw new InvalidOperationException("Unexpected XR layer pixel count");
                                        var image=new Texture2D(width,height,TextureFormat.RGBA32,false,true);
                                        string file=d.Stage+(eye==0?"-left.png":"-right.png");
                                        try { image.SetPixelData(values,0);image.Apply();File.WriteAllBytes(Path.Combine(d.Folder,file),image.EncodeToPNG()); }
                                        finally { UnityEngine.Object.Destroy(image); }
                                        eyes.Add(new JObject{["eye_index"]=eye,["texture_array_slice"]=d.Slices[eye],["width"]=width,["height"]=height,["file"]=file,["pixels"]=values.Length});
                                    }
                                    d.Receipt["capture_supported"]=true;d.Receipt["capture_completed"]=true;
                                    d.Receipt["eyes"]=eyes;d.Receipt["status"]="captured-actual-XR-eye-layers";
                                    Write(d.Folder,d.Stage,d.Receipt);
                                } catch(Exception error){Unsupported(d.Folder,d.Stage,d.Receipt,"Readback processing: "+error.Message);}
                            });
                        } catch(Exception error){Unsupported(d.Folder,d.Stage,d.Receipt,"Readback submission: "+error.Message);}
                    });
                }
            } catch(Exception error){Unsupported(folder,stage,receipt,"Capture setup: "+error.Message);}
#endif
        }
        static JArray Matrix(Matrix4x4 value){var result=new JArray();for(int row=0;row<4;row++)for(int column=0;column<4;column++)result.Add(value[row,column]);return result;}
        static JArray Point(Vector3 value)=>new JArray(value.x,value.y,value.z);
        static JArray PointerRenderers()
        {
            var result=new JArray();
            foreach(var renderer in UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None)) {
                if(renderer.gameObject.layer!=NarrativeBackdropFeature.PointerLayer||!renderer.enabled||!renderer.gameObject.activeInHierarchy)continue;
                if(renderer.sharedMaterial!=null&&renderer.sharedMaterial.HasProperty("_Color")&&renderer.sharedMaterial.GetColor("_Color").a<=.0001f)continue;
                var item=new JObject{["name"]=renderer.name,["type"]=renderer.GetType().Name,["bounds_center"]=Point(renderer.bounds.center),["bounds_size"]=Point(renderer.bounds.size)};
                if(renderer.sharedMaterial!=null&&renderer.sharedMaterial.HasProperty("_Color")){var color=renderer.sharedMaterial.GetColor("_Color");item["material_color_linear"]=new JArray(color.r,color.g,color.b,color.a);}
                if(renderer is LineRenderer line&&line.positionCount>=2){Vector3 Position(int index)=>line.useWorldSpace?line.GetPosition(index):line.transform.TransformPoint(line.GetPosition(index));item["beam_start"]=Point(Position(0));item["beam_end"]=Point(Position(line.positionCount-1));item["width_multiplier"]=line.widthMultiplier;}
                result.Add(item);
            }return result;
        }
        static void Unsupported(string folder,string stage,JObject receipt,string reason){receipt["status"]="unsupported";receipt["unsupported_reason"]=reason;receipt["capture_completed"]=false;Write(folder,stage,receipt);}
        static void Write(string folder,string stage,JObject receipt)
        {
            try {Directory.CreateDirectory(folder);File.WriteAllText(Path.Combine(folder,stage+".json"),receipt.ToString());Debug.Log("LASER_STEREO_CAPTURE "+receipt["status"]+" "+stage);}
            catch(Exception error){Debug.LogWarning("LASER_STEREO_CAPTURE receipt unavailable: "+error.GetType().Name);}
        }
    }
}
