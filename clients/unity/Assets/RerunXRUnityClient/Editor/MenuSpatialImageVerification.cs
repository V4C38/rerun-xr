#if UNITY_EDITOR
using System;
using System.IO;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace RerunXR.Spikes.Editor
{
    public static class MenuSpatialImageVerification
    {
        static void Need(bool condition,string message){if(!condition)throw new InvalidOperationException("Spatial menu: "+message);}
        public static void Run()
        {
            try{Check(Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"ui-audit/menu-spatial"));Debug.Log("RERUN_XR_MENU_SPATIAL_PASS");EditorApplication.Exit(0);}
            catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}
        }
        public static void Check(string output)
        {
            Directory.CreateDirectory(output);
            var shader=Resources.Load<Shader>("MenuSpatialImage");Need(shader!=null&&shader.isSupported,"shader unavailable");
            foreach(var message in ShaderUtil.GetShaderMessages(shader))Need(message.severity!=UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error,message.message);
            var root=new GameObject("Spatial verification",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));root.layer=28;
            var cameraObject=new GameObject("Spatial verification camera",typeof(Camera));
            var target=new RenderTexture(1024,512,24);var pixels=new Texture2D(1024,512,TextureFormat.RGBA32,false);
            var gradient=new Texture2D(512,256,TextureFormat.RGBA32,false,true);var depth=new Texture2D(512,256,TextureFormat.RGBA32,false,true);
            try{
                var camera=cameraObject.GetComponent<Camera>();camera.enabled=false;camera.cullingMask=1<<28;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;camera.nearClipPlane=.01f;camera.farClipPlane=5;camera.fieldOfView=40;camera.aspect=2;camera.targetTexture=target;target.Create();
                var canvas=root.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;root.transform.position=Vector3.forward*.7f;root.transform.localScale=Vector3.one*.0006f;
                var maskObject=new GameObject("Aperture",typeof(RectTransform),typeof(RectMask2D));maskObject.layer=28;maskObject.transform.SetParent(root.transform,false);maskObject.GetComponent<RectTransform>().sizeDelta=new Vector2(700,340);
                var imageObject=new GameObject("Spatial image",typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));imageObject.layer=28;imageObject.transform.SetParent(maskObject.transform,false);
                var image=imageObject.GetComponent<RawImage>();image.rectTransform.sizeDelta=new Vector2(600,300);image.raycastTarget=false;
                bool reduced=false;image.texture=Resources.Load<Texture2D>("RerunXR/Brand/MenuHero");MenuSpatialImage.Attach(image,()=>reduced);var effect=image.GetComponent<MenuSpatialImage>();Need(effect!=null,"hero not admitted");
                var material=image.material;MenuOverlay.Apply(root.transform);Need(image.material==material,"overlay replaced custom material");
                for(int y=0;y<256;y++)for(int x=0;x<512;x++){gradient.SetPixel(x,y,new Color(x/511f,y/255f,.2f,1));depth.SetPixel(x,y,x<256?Color.black:Color.white);}gradient.Apply();depth.Apply();gradient.wrapMode=depth.wrapMode=TextureWrapMode.Clamp;
                image.texture=gradient;material.SetTexture("_DepthTex",depth);
                Color Sample(float x,float y){var screen=camera.WorldToScreenPoint(image.rectTransform.TransformPoint(new Vector3((x-.5f)*600,(y-.5f)*300,0)));return pixels.GetPixel(Mathf.RoundToInt(screen.x),Mathf.RoundToInt(screen.y));}
                void Render(string name=null){Canvas.ForceUpdateCanvases();effect.PrepareForCamera(camera);camera.Render();var previous=RenderTexture.active;RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,1024,512),0,0);pixels.Apply();RenderTexture.active=previous;if(name!=null)File.WriteAllBytes(Path.Combine(output,name+".png"),pixels.EncodeToPNG());}
                effect.ResetReference();Render();var neutral=Sample(.7f,.5f);effect.SpatialEnabled=false;Render();Need(Mathf.Abs(neutral.r-Sample(.7f,.5f).r)<.012f,"reference view changed composition");effect.SpatialEnabled=true;
                camera.transform.position=Vector3.left*.08f;Render("synthetic-left");var nearLeft=Sample(.25f,.5f);var farLeft=Sample(.7f,.5f);
                camera.transform.position=Vector3.right*.08f;Render("synthetic-right");var nearRight=Sample(.25f,.5f);var farRight=Sample(.7f,.5f);
                Need(farLeft.r-farRight.r>.004f,"background disparity missing or reversed");Need(Mathf.Abs(nearLeft.r-nearRight.r)<.012f,"zero depth region moved");
                reduced=true;Render();var reducedColor=Sample(.7f,.5f);effect.SpatialEnabled=false;Render();Need(Mathf.Abs(reducedColor.r-Sample(.7f,.5f).r)<.004f,"Reduced Motion did not restore flat image");reduced=false;effect.SpatialEnabled=true;
                root.GetComponent<CanvasGroup>().alpha=.5f;Render();var faded=Sample(.7f,.5f);root.GetComponent<CanvasGroup>().alpha=1;Render();Need(faded.r<Sample(.7f,.5f).r*.9f,"canvas fade ignored");
                maskObject.GetComponent<RectTransform>().sizeDelta=new Vector2(200,340);Render("synthetic-clipped");Need(Sample(.8f,.5f).r<.01f,"RectMask2D leaked");maskObject.GetComponent<RectTransform>().sizeDelta=new Vector2(700,340);
                var uncurated=new GameObject("Uncurated",typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));uncurated.transform.SetParent(root.transform,false);uncurated.GetComponent<RawImage>().texture=Texture2D.whiteTexture;MenuSpatialImage.Attach(uncurated.GetComponent<RawImage>());Need(uncurated.GetComponent<MenuSpatialImage>()==null,"unknown thumbnail admitted");uncurated.SetActive(false);
                foreach(var name in new[]{"MenuHero","go2-moving","arkit-scenes","dicom-mri","urdf"}){
                    var source=Resources.Load<Texture2D>((name=="MenuHero"?"RerunXR/Brand/":"RerunXR/Examples/")+name);Need(source!=null,"source missing "+name);
                    image.texture=source;image.uvRect=new Rect(0,0,1,1);MenuSpatialImage.Attach(image,()=>reduced);effect=image.GetComponent<MenuSpatialImage>();Need(effect.MaximumDepthMetres>0,"depth missing "+name);
                    var importer=(TextureImporter)AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(Resources.Load<Texture2D>("RerunXR/MenuDepth/"+name)));Need(importer!=null&&!importer.sRGBTexture,"depth imported as colour "+name);
                    camera.transform.position=Vector3.zero;effect.ResetReference();Render(name+"-neutral");camera.transform.position=Vector3.right*.08f;Render(name+"-right");
                }
                foreach(var message in ShaderUtil.GetShaderMessages(shader))Need(message.severity!=UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error,message.message);
                File.WriteAllText(Path.Combine(output,"verification.json"),new JObject{["passed"]=true,["reference_view_preserved"]=true,["depth_disparity_sign"]=true,["rect_mask"]=true,["canvas_fade"]=true,["reduced_motion"]=true,["overlay_material_preserved"]=true,["curated_images"]=5,["hardware_verified"]=false}.ToString());
            }
            finally{UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(cameraObject);UnityEngine.Object.DestroyImmediate(pixels);UnityEngine.Object.DestroyImmediate(gradient);UnityEngine.Object.DestroyImmediate(depth);target.Release();UnityEngine.Object.DestroyImmediate(target);}
        }
    }
}
#endif
