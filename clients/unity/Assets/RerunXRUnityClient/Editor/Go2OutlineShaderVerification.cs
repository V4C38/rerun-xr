#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Production URP draw visibility plus actual two-layer single-pass-instanced shader rendering, without an XR runtime.</summary>
    public static class Go2OutlineShaderVerification
    {
        static void Need(bool value,string reason){if(!value)throw new InvalidOperationException("Go2 outline shader: "+reason);}
        static T Field<T>(Go2RobotOutlinePresenter owner,string name)=>(T)typeof(Go2RobotOutlinePresenter).GetField(name,BindingFlags.NonPublic|BindingFlags.Instance).GetValue(owner);
        readonly struct Pixels
        {
            internal readonly int Count,Area;internal readonly double CenterX;
            internal Pixels(int count,int area,double center){Count=count;Area=area;CenterX=center;}
        }
        static Pixels Analyze(Texture2D texture)
        {
            var pixels=texture.GetPixels32();int count=0,minX=texture.width,maxX=-1,minY=texture.height,maxY=-1;long sumX=0;
            for(int y=0;y<texture.height;y++)for(int x=0;x<texture.width;x++){var c=pixels[y*texture.width+x];if(c.g<70||c.b<80||c.g<c.r*1.25f)continue;count++;sumX+=x;minX=Math.Min(minX,x);maxX=Math.Max(maxX,x);minY=Math.Min(minY,y);maxY=Math.Max(maxY,y);}
            return new Pixels(count,count>0?(maxX-minX+1)*(maxY-minY+1):0,count>0?sumX/(double)count:0);
        }
        static void CheckContour(Pixels pixels,string label)
        {
            Need(pixels.Count>=40,label+" has no readable cyan contour ("+pixels.Count+" pixels)");
            Need(pixels.Area>0&&pixels.Count<pixels.Area*.45,label+" filled the robot instead of outlining its silhouette");
        }
        public static void Prepare(Go2RobotOutlinePresenter owner)
        {
            foreach(var material in new[]{Field<Material>(owner,"maskMaterial"),Field<Material>(owner,"material")})
            {Need(material.passCount==1,"production materials must each route one URP pass");ShaderUtil.CompilePass(material,0,true);Need(!ShaderUtil.GetShaderMessages(material.shader).Any(m=>m.severity==UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error),material.shader.name+" failed mono compilation");}
        }
        public static int VerifyProductionCapture(string path)
        {
            var texture=new Texture2D(2,2,TextureFormat.RGB24,false);
            try{Need(texture.LoadImage(File.ReadAllBytes(path)),"could not decode production capture");var pixels=Analyze(texture);CheckContour(pixels,"production URP RenderMesh");return pixels.Count;}
            finally{UnityEngine.Object.DestroyImmediate(texture);}
        }
        public static JObject VerifyStereo(Go2RobotOutlinePresenter owner,Camera camera,string output)
        {
            Need(SystemInfo.supports2DArrayTextures&&SystemInfo.supportsInstancing&&SystemInfo.supportsRenderTargetArrayIndexFromVertexShader,"verification GPU cannot draw instanced stereo texture layers");
            var mesh=Field<Mesh>(owner,"torso");var mask=Field<Material>(owner,"maskMaterial");var outline=Field<Material>(owner,"material");
            Need(mask.enableInstancing&&outline.enableInstancing,"XR materials do not enable instancing");
            Need(mask.passCount==1&&outline.passCount==1&&mask.renderQueue<outline.renderQueue,"mask and shell must be independently routed URP passes in strict queue order");
            var target=new RenderTexture(512,512,24,RenderTextureFormat.ARGB32){dimension=TextureDimension.Tex2DArray,volumeDepth=2,vrUsage=VRTextureUsage.TwoEyes,antiAliasing=1,name="Go2 instanced stereo verification"};
            var previous=RenderTexture.active;var commands=new CommandBuffer{name="Go2 production shaders in instanced stereo"};bool wasStereo=Shader.IsKeywordEnabled("STEREO_INSTANCING_ON");
            string[] names={"unity_StereoMatrixV","unity_StereoMatrixInvV","unity_StereoMatrixP","unity_StereoMatrixInvP","unity_StereoMatrixVP","unity_StereoMatrixInvVP","unity_StereoCameraProjection","unity_StereoCameraInvProjection"};
            var previousMatrices=names.Select(Shader.GetGlobalMatrixArray).ToArray();var previousPositions=Shader.GetGlobalVectorArray("unity_StereoWorldSpaceCameraPos");
            try
            {
                Need(target.Create(),"two-layer color/depth/stencil target creation failed");
                Shader.EnableKeyword("STEREO_INSTANCING_ON");ShaderUtil.CompilePass(mask,0,true);ShaderUtil.CompilePass(outline,0,true);
                foreach(var shader in new[]{mask.shader,outline.shader})Need(!ShaderUtil.GetShaderMessages(shader).Any(m=>m.severity==UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error),shader.name+" failed stereo variant compilation");
                var projection=Matrix4x4.Perspective(camera.fieldOfView,1,.02f,10);var gpuProjection=GL.GetGPUProjectionMatrix(projection,true);var views=new Matrix4x4[2];var positions=new Vector4[2];
                for(int eye=0;eye<2;eye++){var position=camera.transform.position+camera.transform.right*(eye==0?-.032f:.032f);views[eye]=Matrix4x4.Scale(new Vector3(1,1,-1))*Matrix4x4.TRS(position,camera.transform.rotation,Vector3.one).inverse;positions[eye]=new Vector4(position.x,position.y,position.z,1);}
                commands.SetRenderTarget(new RenderTargetIdentifier(target),0,CubemapFace.Unknown,-1);commands.ClearRenderTarget(true,true,Color.black);commands.SetViewport(new Rect(0,0,512,512));
                commands.SetGlobalMatrixArray(names[0],views);commands.SetGlobalMatrixArray(names[1],views.Select(v=>v.inverse).ToArray());commands.SetGlobalMatrixArray(names[2],new[]{gpuProjection,gpuProjection});commands.SetGlobalMatrixArray(names[3],new[]{gpuProjection.inverse,gpuProjection.inverse});
                commands.SetGlobalMatrixArray(names[4],views.Select(v=>gpuProjection*v).ToArray());commands.SetGlobalMatrixArray(names[5],views.Select(v=>(gpuProjection*v).inverse).ToArray());commands.SetGlobalMatrixArray(names[6],new[]{projection,projection});commands.SetGlobalMatrixArray(names[7],new[]{projection.inverse,projection.inverse});commands.SetGlobalVectorArray("unity_StereoWorldSpaceCameraPos",positions);
                // These are the same keyword and multiplier used by URP XRPass.StartSinglePass on instanced backends.
                commands.EnableShaderKeyword("STEREO_INSTANCING_ON");commands.SetInstanceMultiplier(2);commands.DrawMesh(mesh,owner.WorldFromBase,mask,0,0);commands.DrawMesh(mesh,owner.WorldFromBase,outline,0,0);commands.SetInstanceMultiplier(1);commands.DisableShaderKeyword("STEREO_INSTANCING_ON");Graphics.ExecuteCommandBuffer(commands);
                var stats=new Pixels[2];for(int eye=0;eye<2;eye++)
                {
                    Graphics.SetRenderTarget(target,0,CubemapFace.Unknown,eye);var texture=new Texture2D(512,512,TextureFormat.RGB24,false);
                    try{texture.ReadPixels(new Rect(0,0,512,512),0,0);texture.Apply();stats[eye]=Analyze(texture);CheckContour(stats[eye],eye==0?"left stereo layer":"right stereo layer");File.WriteAllBytes(Path.Combine(output,"stationary-outline-stereo-"+(eye==0?"left":"right")+".png"),texture.EncodeToPNG());}
                    finally{UnityEngine.Object.DestroyImmediate(texture);}
                }
                Need(Math.Abs(stats[0].CenterX-stats[1].CenterX)>1,"stereo layers reused the same eye projection");
                return new JObject{["instanced_stereo_layers"]=2,["left_contour_pixels"]=stats[0].Count,["right_contour_pixels"]=stats[1].Count,["eye_parallax_px"]=Math.Abs(stats[0].CenterX-stats[1].CenterX),["separate_urp_draws"]=true,["hardware_verified"]=false};
            }
            finally
            {
                commands.Dispose();RenderTexture.active=previous;for(int i=0;i<names.Length;i++)Shader.SetGlobalMatrixArray(names[i],previousMatrices[i]?.Length>0?previousMatrices[i]:new[]{Matrix4x4.identity,Matrix4x4.identity});Shader.SetGlobalVectorArray("unity_StereoWorldSpaceCameraPos",previousPositions?.Length>0?previousPositions:new[]{Vector4.zero,Vector4.zero});if(wasStereo)Shader.EnableKeyword("STEREO_INSTANCING_ON");else Shader.DisableKeyword("STEREO_INSTANCING_ON");target.Release();UnityEngine.Object.DestroyImmediate(target);
            }
        }
    }
}
#endif
