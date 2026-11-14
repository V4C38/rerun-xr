#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Presentation.Editor
{
    /// <summary>Two-layer GPU oracle for the three production volume shaders.
    /// Explicit stereo globals exercise actual eye selection without starting an XR
    /// provider. This does not qualify URP XRPass scheduling or physical headset output.</summary>
    public static class VolumeStereoVerification
    {
        const int Size=128;
        static void Need(bool value,string why){if(!value)throw new InvalidOperationException("Volume stereo: "+why);}
        public static void Run(){try{Check();EditorApplication.Exit(0);}catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}}
        public static void Check()
        {
            Need(SystemInfo.supports2DArrayTextures,"Texture arrays unavailable; stereo oracle cannot run");
            var volume=new Material(Shader.Find("RerunXR/Volume")){enableInstancing=true};
            var depth=new Material(Resources.Load<Shader>("VolumePanelDepth")){enableInstancing=true};
            var composite=new Material(Resources.Load<Shader>("VolumeComposite")){enableInstancing=true};
            var density=new Texture3D(16,16,16,TextureFormat.RFloat,false){filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp};
            density.SetPixelData(Enumerable.Repeat(.7f,16*16*16).ToArray(),0);density.Apply();
            var sceneDepth=new Texture2DArray(Size,Size,2,TextureFormat.RFloat,false,true){filterMode=FilterMode.Point};
            float far=SystemInfo.usesReversedZBuffer?0:1;for(int eye=0;eye<2;eye++)sceneDepth.SetPixelData(Enumerable.Repeat(far,Size*Size).ToArray(),0,eye);sceneDepth.Apply();
            var cube=Cube();var panel=Panel();
            var projection=GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(42,1,.01f,10),true);
            var positions=new[]{new Vector4(.45f,.5f,-2,1),new Vector4(.55f,.5f,-2,1)};
            var views=positions.Select(p=>Matrix4x4.Scale(new Vector3(1,1,-1))*Matrix4x4.Translate(-(Vector3)p)).ToArray();
            var projections=new[]{projection,projection};var viewProjection=views.Select(v=>projection*v).ToArray();var inverse=viewProjection.Select(v=>v.inverse).ToArray();
            var results=new System.Collections.Generic.List<object>();
            try{
                volume.SetTexture("_Density",density);volume.SetMatrix("_WorldFromVolume",Matrix4x4.identity);volume.SetMatrix("_VolumeFromWorld",Matrix4x4.identity);volume.SetVector("_Dimensions",new Vector4(16,16,16,0));volume.SetVector("_Range",new Vector4(0,1,0,0));volume.SetFloat("_Gamma",1);volume.SetFloat("_OpticalDensity",3);volume.SetFloat("_Opacity",1);volume.SetFloat("_VisibleHeightFraction",1);volume.SetInt("_Colormap",1);volume.SetInt("_MaximumSteps",128);
                depth.SetTexture("_MainTex",Texture2D.whiteTexture);depth.SetFloat("_InheritedAlpha",1);depth.SetFloat("_Overlay",0);
                foreach(float scale in new[]{1f,.5f}){
                    int lowSize=Mathf.RoundToInt(Size*scale);var panelDepth=Target(Size,RenderTextureFormat.RFloat);var low=Target(lowSize,RenderTextureFormat.ARGBFloat);var output=Target(Size,RenderTextureFormat.ARGBFloat);var lowHandle=RTHandles.Alloc(low);
                    try{
                        Color[][] baseline=null;
                        foreach(bool occluded in new[]{false,true}){
                            using var cmd=new CommandBuffer{name="Two-eye production volume shader oracle"};
                            cmd.EnableShaderKeyword("STEREO_INSTANCING_ON");cmd.DisableShaderKeyword("STEREO_MULTIVIEW_ON");cmd.SetInstanceMultiplier(2);
                            cmd.SetGlobalMatrixArray("unity_StereoMatrixV",views);cmd.SetGlobalMatrixArray("unity_StereoMatrixP",projections);cmd.SetGlobalMatrixArray("unity_StereoMatrixVP",viewProjection);cmd.SetGlobalMatrixArray("unity_StereoMatrixInvVP",inverse);cmd.SetGlobalMatrixArray("unity_StereoCameraToWorld",views.Select(v=>v.inverse).ToArray());cmd.SetGlobalVectorArray("unity_StereoWorldSpaceCameraPos",positions);
                            cmd.SetGlobalVector("unity_OrthoParams",Vector4.zero);cmd.SetGlobalVector("_ProjectionParams",new Vector4(1,.01f,10,.1f));float ratio=10/.01f;cmd.SetGlobalVector("_ZBufferParams",SystemInfo.usesReversedZBuffer?new Vector4(ratio-1,1,(ratio-1)/10,.1f):new Vector4(1-ratio,ratio,(1-ratio)/10,ratio/10));
                            cmd.SetGlobalTexture("_CameraDepthTexture",sceneDepth);cmd.SetGlobalVector("_ScaledScreenParams",new Vector4(Size,Size,1+1f/Size,1+1f/Size));
                            cmd.SetRenderTarget(panelDepth,0,CubemapFace.Unknown,-1);cmd.SetViewport(new Rect(0,0,Size,Size));cmd.ClearRenderTarget(false,true,new Color(65504,65504,65504,65504));if(occluded)cmd.DrawMesh(panel,Matrix4x4.identity,depth);
                            cmd.SetGlobalTexture("_VolumePanelDepth",panelDepth);cmd.SetGlobalFloat("_VolumePanelDepthAvailable",1);cmd.SetGlobalFloat("_VolumeLowResPass",1);cmd.SetGlobalVector("_VolumeTargetSize",new Vector4(lowSize,lowSize,1f/lowSize,1f/lowSize));
                            cmd.SetRenderTarget(low,0,CubemapFace.Unknown,-1);cmd.SetViewport(new Rect(0,0,lowSize,lowSize));cmd.ClearRenderTarget(false,true,Color.clear);cmd.DrawMesh(cube,Matrix4x4.identity,volume);
                            cmd.SetRenderTarget(output,0,CubemapFace.Unknown,-1);cmd.SetViewport(new Rect(0,0,Size,Size));cmd.ClearRenderTarget(false,true,Color.clear);Blitter.BlitTexture(cmd,lowHandle,new Vector4(1,1,0,0),composite,0);
                            cmd.SetInstanceMultiplier(1);cmd.DisableShaderKeyword("STEREO_INSTANCING_ON");cmd.SetGlobalFloat("_VolumePanelDepthAvailable",0);cmd.SetGlobalFloat("_VolumeLowResPass",0);Graphics.ExecuteCommandBuffer(cmd);
                            var pixels=Read(output);var raymarch=Read(low);
                            for(int eye=0;eye<2;eye++){Need(pixels[eye].Count(c=>c.a>.01f)>100,"Composite empty in eye "+eye+" scale "+scale);Need(raymarch[eye].Count(c=>c.a>.01f)>25,"Raymarch empty in eye "+eye+" scale "+scale);}
                            if(!occluded){baseline=pixels;double disparity=Math.Abs(Centroid(pixels[0])-Centroid(pixels[1]));Need(disparity>.4,"Both eye layers used the same projection");results.Add(new{scale,disparity_pixels=disparity,left_nonzero=pixels[0].Count(c=>c.a>.01f),right_nonzero=pixels[1].Count(c=>c.a>.01f)});}
                            else{
                                var privateDepth=AsyncGPUReadback.Request(panelDepth,0,TextureFormat.RFloat);privateDepth.WaitForCompletion();Need(!privateDepth.hasError,"Private panel depth readback failed");var samples=privateDepth.GetData<float>();Need(samples.Length==Size*Size*2,"Private depth lost its second eye layer");
                                for(int eye=0;eye<2;eye++){
                                    int left=64*Size+42,right=64*Size+87;Need(samples[eye*Size*Size+left]<5,"Panel depth absent from eye "+eye);Need(samples[eye*Size*Size+right]>100,"Panel depth leaked across uncovered eye pixels");Need(baseline[eye][left].a>.05f&&pixels[eye][left].a<.005f,"Panel did not terminate volume in eye "+eye);Need(pixels[eye][right].a>.05f,"Uncovered volume vanished in eye "+eye);
                                }
                            }
                        }
                    }finally{lowHandle.Release();Destroy(panelDepth);Destroy(low);Destroy(output);}
                }
                string folder=Environment.GetEnvironmentVariable("RERUN_XR_VOLUME_STEREO_OUTPUT");if(!string.IsNullOrEmpty(folder)){Directory.CreateDirectory(folder);File.WriteAllText(Path.Combine(folder,"stereo-shaders.json"),JsonConvert.SerializeObject(new{scope="production-three-shader-two-layer-GPU-oracle",passed=true,synthetic_stereo_globals=true,urp_xrpass_scheduling_verified=false,physical_headset_verified=false,results},Formatting.Indented));}
                Debug.Log("RERUN_XR_VOLUME_STEREO_SHADERS_PASS both actual GPU eye layers, disparity, private depth and occlusion at full/reduced resolution; XR provider scheduling remains separate");
            }finally{Shader.DisableKeyword("STEREO_INSTANCING_ON");Shader.SetGlobalFloat("_VolumeLowResPass",0);Shader.SetGlobalFloat("_VolumePanelDepthAvailable",0);Destroy(volume);Destroy(depth);Destroy(composite);Destroy(density);Destroy(sceneDepth);Destroy(cube);Destroy(panel);}
        }
        static RenderTexture Target(int size,RenderTextureFormat format){var target=new RenderTexture(size,size,0,format,RenderTextureReadWrite.Linear){dimension=TextureDimension.Tex2DArray,volumeDepth=2,vrUsage=VRTextureUsage.TwoEyes,filterMode=FilterMode.Bilinear};Need(target.Create(),"Two-eye target allocation failed");return target;}
        static void Destroy(UnityEngine.Object value){if(value is RenderTexture target)target.Release();UnityEngine.Object.DestroyImmediate(value);}
        static Color[][] Read(RenderTexture texture){var request=AsyncGPUReadback.Request(texture,0,TextureFormat.RGBAFloat);request.WaitForCompletion();Need(!request.hasError,"Eye layer readback failed");var values=request.GetData<Color>();int count=texture.width*texture.height;Need(values.Length==count*2,"Raymarch/composite target lost its second layer");return new[]{values.Take(count).ToArray(),values.Skip(count).Take(count).ToArray()};}
        static double Centroid(Color[] pixels){double sum=0,weight=0;for(int i=0;i<pixels.Length;i++){sum+=(i%Size)*pixels[i].a;weight+=pixels[i].a;}return sum/weight;}
        static Mesh Cube(){var go=GameObject.CreatePrimitive(PrimitiveType.Cube);var mesh=UnityEngine.Object.Instantiate(go.GetComponent<MeshFilter>().sharedMesh);UnityEngine.Object.DestroyImmediate(go);mesh.vertices=mesh.vertices.Select(v=>v+Vector3.one*.5f).ToArray();mesh.RecalculateBounds();return mesh;}
        static Mesh Panel(){var mesh=new Mesh();mesh.vertices=new[]{new Vector3(-.2f,-.2f,-.1f),new Vector3(.5f,-.2f,-.1f),new Vector3(.5f,1.2f,-.1f),new Vector3(-.2f,1.2f,-.1f)};mesh.uv=new[]{Vector2.zero,Vector2.right,Vector2.one,Vector2.up};mesh.colors=Enumerable.Repeat(Color.white,4).ToArray();mesh.triangles=new[]{0,1,2,0,2,3};mesh.RecalculateBounds();return mesh;}
    }
}
#endif
