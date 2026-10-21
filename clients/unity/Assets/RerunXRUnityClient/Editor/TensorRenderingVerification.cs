#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
namespace RerunXR.Presentation.Editor
{
    /// <summary>Production scalar upload/readback, actual uGUI shader pixels and independent pinned WGSL palette oracle.</summary>
    public static class TensorRenderingVerification
    {
        public static void Run(){try{RerunXR.Spikes.Editor.WalkingSkeletonBuild.Configure();Verify();EditorApplication.Exit(0);}catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}}
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException("Tensor GPU: "+message);}
        static byte[] Frame(ulong id,uint[] bits,int width=2,int height=2)
        {
            using var stream=new MemoryStream();using var writer=new BinaryWriter(stream);writer.Write(new[]{(byte)'I',(byte)'M',(byte)'G',(byte)' '});writer.Write((ushort)1);writer.Write((ushort)0);writer.Write(id);writer.Write(17u);writer.Write((uint)(8+4*bits.Length));writer.Write((ushort)width);writer.Write((ushort)height);writer.Write(new byte[]{5,0,0,0});foreach(var value in bits)writer.Write(value);return stream.ToArray();
        }
        public static void Verify()
        {
            using var residency=new TensorResidency();var bits=new[]{0x80000000u,0xbf800000u,0x7fc00123u,0x7f800000u};var tile=new ScalarImageTile(Frame(1,bits));residency.Retain(new[]{1UL});Need(residency.Admit(tile),"admission");Need(residency.Get(1)==null,"partial published");Need(residency.Pump(0,1000)==0,"zero allowance uploaded");Need(residency.Pump(8,1000)==8&&residency.Get(1)==null,"half upload published");Need(residency.Pump(8,1000)==8,"remaining transfer");var original=residency.Get(1);var read=AsyncGPUReadback.Request(original.Buffer);read.WaitForCompletion();Need(!read.hasError&&read.GetData<uint>().ToArray().SequenceEqual(bits),"original signed zero/NaN/infinity GPU bits changed");Need(original.Tile.Frame.Length==0,"encoded resource retained");
            var cameraObject=new GameObject("Tensor production pixel camera",typeof(Camera));var camera=cameraObject.GetComponent<Camera>();camera.orthographic=true;camera.orthographicSize=128.5f;camera.aspect=1;camera.nearClipPlane=.01f;camera.farClipPlane=20;camera.transform.position=new Vector3(0,0,-10);camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;camera.cullingMask=1<<30;
            var target=new RenderTexture(257,257,24,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;var capture=new Texture2D(257,257,TextureFormat.RGBAFloat,false,true);
            var root=new GameObject("Production tensor canvas",typeof(Canvas));root.layer=30;var canvas=root.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;root.GetComponent<RectTransform>().sizeDelta=new Vector2(257,257);var go=new GameObject("Production tensor scalar graphic",typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));go.layer=30;go.transform.SetParent(root.transform,false);var image=go.GetComponent<RawImage>();image.rectTransform.sizeDelta=new Vector2(257,257);image.texture=Texture2D.whiteTexture;var material=new Material(Shader.Find("RerunXR/TensorPanel"));image.material=material;
            int paletteCases=0,filterCases=0;
            try {
                var scalar=new ScalarImageTile(Frame(2,new[]{0f,0f,0f,8f}.Select(v=>unchecked((uint)BitConverter.SingleToInt32Bits(v))).ToArray()));residency.Retain(new[]{1UL,2UL});Need(residency.Admit(scalar),"filter sample admission");residency.Pump(16,1000);var resource=residency.Get(2);var uniform=new ScalarImageTile(Frame(3,Enumerable.Repeat(unchecked((uint)BitConverter.SingleToInt32Bits(2f)),4).ToArray()));residency.Retain(new[]{1UL,2UL,3UL});Need(residency.Admit(uniform),"uniform palette admission");residency.Pump(16,1000);material.SetBuffer("_Scalars",residency.Get(3).Buffer);material.SetInteger("_Width",2);material.SetInteger("_Height",2);material.SetVector("_Range",new Vector4(0,4,0,0));material.SetFloat("_Gamma",1);material.SetInteger("_Filter",2);
                var fixtureRoot=Path.GetFullPath(Path.Combine(Application.dataPath,"../../../tests/fixtures/colormaps"));var oracle=JObject.Parse(File.ReadAllText(Path.Combine(fixtureRoot,"pinned-wgsl.json")));var inputs=(JArray)oracle["input_t"];var expected=File.ReadAllBytes(Path.Combine(fixtureRoot,"pinned-wgsl-f32.bin"));int half=inputs.Select((v,i)=>(v,i)).First(p=>p.v.Value<float>()==.5f).i;
                for(int palette=1;palette<=12;palette++){material.SetInteger("_Colormap",palette);var actual=Draw();int offset=((palette-1)*inputs.Count+half)*32+16;var wanted=new Color(BitConverter.ToSingle(expected,offset),BitConverter.ToSingle(expected,offset+4),BitConverter.ToSingle(expected,offset+8),BitConverter.ToSingle(expected,offset+12));Need(Difference(actual,wanted)<.003f,$"pinned palette{palette} scalar-before-colormap: {actual} versus{wanted}");paletteCases++;}
                material.SetBuffer("_Scalars",resource.Buffer);material.SetInteger("_Colormap",1);
                foreach(int filter in new[]{1,2,3})foreach(float gamma in new[]{1f,2f}){
                    material.SetInteger("_Filter",filter);material.SetFloat("_Gamma",gamma);var actual=Draw();if(filter==1)actual=capture.GetPixel(192,64);float normalized=filter==1?1f:.5f;float srgb=Mathf.Pow(normalized,gamma);float linear=srgb<=.04045f?srgb/12.92f:Mathf.Pow((srgb+.055f)/1.055f,2.4f);Need(Difference(actual,new Color(linear,linear,linear,1))<.003f,$"filter{filter}/gamma{gamma} filtered colors instead of scalar values: {actual}");filterCases++;
                }
                // Top source row is dark, bottom is bright. A vertical flip is immediately visible.
                material.SetInteger("_Filter",1);material.SetFloat("_Gamma",1);Draw();Need(capture.GetPixel(192,64).r>.95f&&capture.GetPixel(192,192).r<.01f,"top-down scalar row orientation");
                var output=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"tensors");Directory.CreateDirectory(output);File.WriteAllBytes(Path.Combine(output,"production-filter.png"),capture.EncodeToPNG());
                // Shared immutable cache must reject aggregate pressure before allocating, then evict unborrowed buffers.
                residency.Clear();var largeBits=new uint[921600];var ids=new[]{10UL,11UL,12UL,13UL,14UL};residency.Retain(ids);
                foreach(var id in ids.Take(4))Need(residency.Admit(new ScalarImageTile(Frame(id,largeBits,1280,720))),"bounded large admission");Need(!residency.Admit(new ScalarImageTile(Frame(14,largeBits,1280,720))),"required aggregate pressure exceeded16MiB");Need(residency.ResidentBytes==4*921600*4,"GPU accounting mismatch");
                residency.Retain(new[]{14UL});Need(residency.ResidentBytes==0,"obsolete partial epochs were not cancelled");Need(residency.Admit(new ScalarImageTile(Frame(14,largeBits,1280,720))),"post-cancellation admission");Need(residency.Pump(65536,1000)==65536&&residency.Get(14)==null,"partial upload bound");residency.Clear();Need(residency.ResidentBytes==0&&residency.Count==0,"disposal leaked scalar buffers");
                File.WriteAllText(Path.Combine(output,"production-gpu-verification.json"),new JObject{["result"]="passed",["hardware_verified"]=false,["original_gpu_bit_checks"]=bits.Length,["pinned_palette_cases"]=paletteCases,["scalar_filter_gamma_cases"]=filterCases,["gpu_byte_cap"]=TensorResidency.MaximumBytes,["partial_cancel_eviction_disposal"]=true}.ToString());Debug.Log("TENSOR_PRODUCTION_GPU_PASS");
                Color Draw(){Canvas.ForceUpdateCanvases();camera.Render();var prior=RenderTexture.active;RenderTexture.active=target;capture.ReadPixels(new Rect(0,0,257,257),0,0);capture.Apply();RenderTexture.active=prior;return capture.GetPixel(128,128);}
            }finally{UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(cameraObject);UnityEngine.Object.DestroyImmediate(material);UnityEngine.Object.DestroyImmediate(capture);target.Release();UnityEngine.Object.DestroyImmediate(target);}
        }
        static float Difference(Color a,Color b)=>Mathf.Max(Mathf.Abs(a.r-b.r),Mathf.Max(Mathf.Abs(a.g-b.g),Mathf.Max(Mathf.Abs(a.b-b.b),Mathf.Abs(a.a-b.a))));
    }
}
#endif
