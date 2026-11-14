using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
namespace RerunXR.Presentation
{
    /// <summary>Opt-in development capture of actual XR RenderGraph stage textures.
    /// A request token in persistentDataPath/capture-volume-stereo.request captures
    /// each stage once. No request means no additional render passes or readbacks.</summary>
    public static class VolumeStereoCapture
    {
        sealed class Data { public TextureHandle Source;public string Folder,Stage;public bool Xr;public RenderTextureDescriptor Descriptor; }
        static readonly Dictionary<string,string> captured=new Dictionary<string,string>();
        public static void Record(RenderGraph graph,TextureHandle source,string stage,RenderTextureDescriptor descriptor,bool xrEnabled)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            var request=Path.Combine(Application.persistentDataPath,"capture-volume-stereo.request");if(!File.Exists(request))return;
            string token=File.ReadAllText(request).Trim();if(token.Length==0||token.Length>64||token.Any(c=>!char.IsLetterOrDigit(c)&&c!='-'&&c!='_'))return;
            if(captured.TryGetValue(stage,out var previous)&&previous==token)return;captured[stage]=token;
            string folder=Path.Combine(Application.persistentDataPath,"volume-stereo-captures",token);Directory.CreateDirectory(folder);
            using(var builder=graph.AddUnsafePass<Data>("Capture actual XR volume "+stage,out var data)){
                data.Source=source;data.Stage=stage;data.Folder=folder;data.Xr=xrEnabled;data.Descriptor=descriptor;builder.UseTexture(source,AccessFlags.Read);builder.AllowPassCulling(false);
                builder.SetRenderFunc((Data d,UnsafeGraphContext context)=>{
                    RTHandle target=d.Source;var texture=target.rt;
                    if(texture==null||!d.Xr||texture.dimension!=TextureDimension.Tex2DArray||texture.volumeDepth!=2){Write(d,false,"Actual XR two-eye texture array required",null);return;}
                    int width=texture.width,height=texture.height;if((long)width*height*2>16L*1024*1024){Write(d,false,"Actual stage exceeds bounded diagnostic readback",null);return;}
                    context.cmd.RequestAsyncReadback(texture,0,TextureFormat.RGBAFloat,request=>{
                        if(request.hasError){Write(d,false,"GPU readback failed",null);return;}
                        var pixels=request.GetData<Color>();int count=width*height;if(pixels.Length!=count*2){Write(d,false,"Readback did not retain both eye layers",null);return;}
                        var eyes=new List<object>();for(int eye=0;eye<2;eye++){
                            var values=pixels.Skip(eye*count).Take(count).ToArray();var image=new Texture2D(width,height,TextureFormat.RGBA32,false,true);
                            try{image.SetPixels(values);image.Apply();File.WriteAllBytes(Path.Combine(d.Folder,d.Stage+"-"+(eye==0?"left":"right")+".png"),image.EncodeToPNG());}
                            finally{UnityEngine.Object.Destroy(image);}
                            eyes.Add(new{eye,width,height,alpha_pixels=values.Count(pixel=>pixel.a>.01f),finite_red_pixels=values.Count(pixel=>!float.IsNaN(pixel.r)&&!float.IsInfinity(pixel.r)),minimum_red=values.Min(pixel=>pixel.r),maximum_red=values.Max(pixel=>pixel.r)});
                        }
                        Write(d,true,null,eyes);
                    });
                });
            }
#endif
        }
        static void Write(Data data,bool passed,string error,object eyes)=>File.WriteAllText(Path.Combine(data.Folder,data.Stage+".json"),JsonConvert.SerializeObject(new{scope="actual-XR-RenderGraph-stage-readback",passed,error,stage=data.Stage,actual_xr_enabled=data.Xr,descriptor=new{data.Descriptor.width,data.Descriptor.height,data.Descriptor.volumeDepth,dimension=data.Descriptor.dimension.ToString(),vr_usage=data.Descriptor.vrUsage.ToString()},eyes,visual_stereo_qualification_required=true},Formatting.Indented));
    }
}
