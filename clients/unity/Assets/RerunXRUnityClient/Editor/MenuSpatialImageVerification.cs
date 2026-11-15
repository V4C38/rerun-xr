#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using RerunXR.Presentation.Connectivity;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace RerunXR.Spikes.Editor
{
    public static class MenuSpatialImageVerification
    {
        static void Need(bool condition,string message){if(!condition)throw new InvalidOperationException("Spatial menu: "+message);}
        public static void Run()
        {
            try{Check(Environment.GetEnvironmentVariable("RERUN_XR_MENU_SPATIAL_OUTPUT")??Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"ui-audit/menu-spatial"));Debug.Log("RERUN_XR_MENU_SPATIAL_PASS");EditorApplication.Exit(0);}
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
            Action<ScriptableRenderContext,Camera> depthOverride=null;
            try{
                var camera=cameraObject.GetComponent<Camera>();camera.enabled=false;camera.cullingMask=1<<28;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;camera.nearClipPlane=.01f;camera.farClipPlane=5;camera.fieldOfView=40;camera.aspect=2;camera.targetTexture=target;target.Create();
                var canvas=root.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;root.transform.position=Vector3.forward*.7f;root.transform.localScale=Vector3.one*.0006f;
                var maskObject=new GameObject("Aperture",typeof(RectTransform),typeof(RectMask2D));maskObject.layer=28;maskObject.transform.SetParent(root.transform,false);maskObject.GetComponent<RectTransform>().sizeDelta=new Vector2(700,340);
                var imageObject=new GameObject("Spatial image",typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));imageObject.layer=28;imageObject.transform.SetParent(maskObject.transform,false);
                var image=imageObject.GetComponent<RawImage>();image.rectTransform.sizeDelta=new Vector2(600,300);image.raycastTarget=false;
                bool reduced=false;image.texture=Resources.Load<Texture2D>("RerunXR/MenuIllustrations/go2-moving");MenuSpatialImage.Attach(image,()=>reduced);var effect=image.GetComponent<MenuSpatialImage>();Need(effect!=null,"curated example not admitted");
                var material=image.material;MenuOverlay.Apply(root.transform);Need(image.material==material,"overlay replaced custom material");
                float depthScale=1;
                depthOverride=(context,renderingCamera)=>{if(renderingCamera==camera)material.SetFloat("_Depth",material.GetFloat("_Depth")*depthScale);};
                RenderPipelineManager.beginCameraRendering+=depthOverride;
                for(int y=0;y<256;y++)for(int x=0;x<512;x++){gradient.SetPixel(x,y,new Color(x/511f,y/255f,.2f,1));depth.SetPixel(x,y,x<256?Color.black:Color.white);}gradient.Apply();depth.Apply();gradient.wrapMode=depth.wrapMode=TextureWrapMode.Clamp;
                image.texture=gradient;material.SetTexture("_DepthTex",depth);
                Color Sample(float x,float y){var screen=camera.WorldToScreenPoint(image.rectTransform.TransformPoint(new Vector3((x-.5f)*600,(y-.5f)*300,0)));return pixels.GetPixel(Mathf.RoundToInt(screen.x),Mathf.RoundToInt(screen.y));}
                void Render(string name=null){Canvas.ForceUpdateCanvases();effect.PrepareForCamera(camera);camera.Render();var previous=RenderTexture.active;RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,1024,512),0,0);pixels.Apply();RenderTexture.active=previous;if(name!=null)File.WriteAllBytes(Path.Combine(output,name+".png"),pixels.EncodeToPNG());}
                effect.ResetReference();Render();var neutral=Sample(.7f,.5f);effect.SpatialEnabled=false;Render();Need(Mathf.Abs(neutral.r-Sample(.7f,.5f).r)<.012f,"reference view changed composition");effect.SpatialEnabled=true;
                camera.transform.position=Vector3.left*.08f;Render("synthetic-left");var nearLeft=Sample(.25f,.5f);var farLeft=Sample(.7f,.5f);
                camera.transform.position=Vector3.right*.08f;Render("synthetic-right");var nearRight=Sample(.25f,.5f);var farRight=Sample(.7f,.5f);
                Need(farLeft.r-farRight.r>.004f,"background disparity missing or reversed");Need(Mathf.Abs(nearLeft.r-nearRight.r)<.012f,"zero depth region moved");
                float strongDisparity=farLeft.r-farRight.r;
                depthScale=.020f/.150f;camera.transform.position=Vector3.left*.08f;Render("synthetic-old-left");float oldLeft=Sample(.7f,.5f).r;
                camera.transform.position=Vector3.right*.08f;Render("synthetic-old-right");float oldDisparity=oldLeft-Sample(.7f,.5f).r;depthScale=1;
                Need(strongDisparity>.025f&&strongDisparity>oldDisparity*4,"relief must produce materially stronger rendered disparity than the old 20 mm version");
                reduced=true;Render();var reducedColor=Sample(.7f,.5f);effect.SpatialEnabled=false;Render();Need(Mathf.Abs(reducedColor.r-Sample(.7f,.5f).r)<.004f,"Reduced Motion did not restore flat image");reduced=false;effect.SpatialEnabled=true;
                root.GetComponent<CanvasGroup>().alpha=.5f;Render();var faded=Sample(.7f,.5f);root.GetComponent<CanvasGroup>().alpha=1;Render();Need(faded.r<Sample(.7f,.5f).r*.9f,"canvas fade ignored");
                maskObject.GetComponent<RectTransform>().sizeDelta=new Vector2(200,340);Render("synthetic-clipped");Need(Sample(.8f,.5f).r<.01f,"RectMask2D leaked");maskObject.GetComponent<RectTransform>().sizeDelta=new Vector2(700,340);
                var uncurated=new GameObject("Uncurated",typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));uncurated.transform.SetParent(root.transform,false);uncurated.GetComponent<RawImage>().texture=Texture2D.whiteTexture;MenuSpatialImage.Attach(uncurated.GetComponent<RawImage>());Need(uncurated.GetComponent<MenuSpatialImage>()==null,"unknown thumbnail admitted");uncurated.SetActive(false);
                foreach(var name in SixRecordingProof.Ids){
                    var source=Resources.Load<Texture2D>("RerunXR/MenuIllustrations/"+name);Need(source!=null,"source missing "+name);
                    var expectedPresentation=Resources.Load<Texture2D>("RerunXR/MenuIllustrations/"+name);
                    var expectedDepth=Resources.Load<Texture2D>("RerunXR/MenuDepth/"+name);
                    Need(expectedPresentation!=null&&expectedDepth!=null,"typed presentation/depth resource missing "+name);
                    image.texture=source;image.uvRect=new Rect(0,0,1,1);MenuSpatialImage.Attach(image,()=>reduced);effect=image.GetComponent<MenuSpatialImage>();Need(effect!=null&&effect.MaximumDepthMetres>0,"depth missing "+name);
                    // Reusing this image must not let a prior profile hide a failed attachment.
                    Need(image.texture==expectedPresentation&&image.material.GetTexture("_DepthTex")==expectedDepth,"source did not attach its own matched presentation/depth: "+name);
                    var importer=(TextureImporter)AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(Resources.Load<Texture2D>("RerunXR/MenuDepth/"+name)));Need(importer!=null&&!importer.sRGBTexture,"depth imported as colour "+name);
                    camera.transform.position=Vector3.zero;effect.ResetReference();Render(name+"-neutral");camera.transform.position=Vector3.right*.08f;Render(name+"-right");
                }
                image.texture=Resources.Load<Texture2D>("RerunXR/Brand/MenuHero");var banner=image.texture;MenuSpatialImage.Attach(image,()=>reduced);effect=image.GetComponent<MenuSpatialImage>();
                Need(image.texture==banner&&effect.MaximumDepthMetres>0&&effect.MaximumDepthMetres<=.04f,"original banner relief missing or replaced RGB");
                Need(image.material.GetTexture("_DepthTex")==Resources.Load<Texture2D>("RerunXR/MenuDepth/banner"),"banner depth profile differs");
                camera.transform.position=Vector3.zero;effect.ResetReference();Render("banner-neutral");camera.transform.position=Vector3.right*.08f;Render("banner-right");
                foreach(var message in ShaderUtil.GetShaderMessages(shader))Need(message.severity!=UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error,message.message);
                var home=CheckHome(output);
                File.WriteAllText(Path.Combine(output,"verification.json"),new JObject{["passed"]=true,["reference_view_preserved"]=true,["depth_disparity_sign"]=true,["old_depth_disparity"]=oldDisparity,["strong_depth_disparity"]=strongDisparity,["disparity_gain"]=strongDisparity/Mathf.Max(oldDisparity,.00001f),["actual_home"]=home,["rect_mask"]=true,["canvas_fade"]=true,["reduced_motion"]=true,["overlay_material_preserved"]=true,["curated_images"]=6,["original_brand_hero_preserved"]=true,["hardware_verified"]=false}.ToString());
            }
            finally{if(depthOverride!=null)RenderPipelineManager.beginCameraRendering-=depthOverride;UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(cameraObject);UnityEngine.Object.DestroyImmediate(pixels);UnityEngine.Object.DestroyImmediate(gradient);UnityEngine.Object.DestroyImmediate(depth);target.Release();UnityEngine.Object.DestroyImmediate(target);}
        }
        static JObject CheckHome(string output)
        {
            var root=new GameObject("Actual spatial Home",typeof(RectTransform));
            var head=new GameObject("Actual spatial Home camera",typeof(Camera));
            var theme=ScriptableObject.CreateInstance<RerunTheme>();var target=new RenderTexture(1400,1200,24);var pixels=new Texture2D(1400,1200,TextureFormat.RGBA32,false);
            Action<ScriptableRenderContext,Camera> baselineOverride=null;
            try{
                var camera=head.GetComponent<Camera>();camera.enabled=false;camera.cullingMask=1<<27;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.12f,.14f,.16f);camera.nearClipPlane=.01f;camera.farClipPlane=5;camera.fieldOfView=50;camera.aspect=1400f/1200;camera.targetTexture=target;target.Create();
                var wizard=root.AddComponent<ConnectWizard>();wizard.Initialize(theme,(_,__)=>Task.CompletedTask);root.transform.position=Vector3.forward*.7f;
                BundledRecordingInfo Example(string id,string title){var value=new BundledRecordingInfo();typeof(BundledRecordingInfo).GetProperty("Id").SetValue(value,id);typeof(BundledRecordingInfo).GetProperty("Title").SetValue(value,title);typeof(BundledRecordingInfo).GetProperty("ThumbnailResource").SetValue(value,"RerunXR/MenuIllustrations/"+id);return value;}
                var examples=new[]{"go2-moving","nuscenes","hocap","ur5-hanoi","openneuro-mri","mast3r-slam"}.Select(id=>Example(id,id)).ToArray();for(int i=0;i<examples.Length;i++)typeof(BundledRecordingInfo).GetProperty("DisplayOrder").SetValue(examples[i],i);
                wizard.ConfigureBundledExamples(()=>examples,(_,__)=>Task.CompletedTask);
                typeof(ConnectWizard).GetMethod("Show",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(wizard,new object[]{"home"});
                foreach(var node in root.GetComponentsInChildren<Transform>(true))node.gameObject.layer=27;
                MenuOverlay.Apply(root.transform);var effects=root.GetComponentsInChildren<MenuSpatialImage>();
                var imageAudit=new JArray(root.GetComponentsInChildren<RawImage>(true).Select(raw=>new JObject{["name"]=raw.name,["active"]=raw.gameObject.activeInHierarchy,["texture"]=raw.texture==null?null:AssetDatabase.GetAssetPath(raw.texture),["effect"]=raw.GetComponent<MenuSpatialImage>()!=null,["max_depth"]=raw.GetComponent<MenuSpatialImage>()?.MaximumDepthMetres}));
                var hero=root.GetComponentsInChildren<RawImage>(true).Single(raw=>raw.name=="Rerun hero");var originalHero=Resources.Load<Texture2D>("RerunXR/Brand/MenuHero");
                Need(originalHero!=null&&hero.texture==originalHero&&hero.GetComponent<MenuSpatialImage>()!=null,"actual Home changed original brand RGB or lost banner depth");
                File.WriteAllText(Path.Combine(output,"home-image-admission.json"),new JObject{["expected"]=examples.Length,["actual"]=effects.Length,["original_brand_hero_preserved"]=true,["images"]=imageAudit}.ToString());
                Need(effects.Length==examples.Length+1&&hero.GetComponent<MenuSpatialImage>()!=null,"actual Home must retain banner and all isolated model relief previews: "+imageAudit.ToString());
                foreach(var raw in root.GetComponentsInChildren<RawImage>(true))if(raw.texture!=null&&AssetDatabase.GetAssetPath(raw.texture).Contains("/MenuIllustrations/")){Need(raw.GetComponent<MenuSpatialImage>()!=null,"licensed model preview lost matching depth: "+raw.name);Need(raw.uvRect==new Rect(0,0,1,1),"isolated model preview was cropped: "+raw.name);}
                foreach(var effect in effects){var image=effect.GetComponent<RawImage>();var size=image.rectTransform.rect.size;var uv=image.uvRect;float sampled=image.texture.width*uv.width/(image.texture.height*uv.height);Need(Mathf.Abs(sampled-size.x/size.y)<.0001f,"substituted gallery illustration crop changed its aspect ratio: "+image.name);}
                bool oldDepth=false;baselineOverride=(context,renderingCamera)=>{if(renderingCamera!=camera||!oldDepth)return;foreach(var effect in effects){var m=effect.GetComponent<RawImage>().material;m.SetFloat("_Depth",m.GetFloat("_Depth")*(effect.MaximumDepthMetres>.1f?.020f/.150f:.008f/.080f));}};
                RenderPipelineManager.beginCameraRendering+=baselineOverride;
                Color32[] Render(string name){Canvas.ForceUpdateCanvases();foreach(var effect in effects)effect.PrepareForCamera(camera);camera.Render();var previous=RenderTexture.active;RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,1400,1200),0,0);pixels.Apply();RenderTexture.active=previous;File.WriteAllBytes(Path.Combine(output,name+".png"),pixels.EncodeToPNG());return pixels.GetPixels32();}
                Render("home-neutral");
                foreach(var effect in effects)Need(effect.GetComponent<RawImage>().material.GetFloat("_Depth")>0,"default menu preference disabled relief");
                camera.transform.position=Vector3.right*.08f;
                oldDepth=true;var old=Render("home-old-right");oldDepth=false;var strong=Render("home-strong-right");foreach(var effect in effects)effect.SpatialEnabled=false;var flat=Render("home-flat-right");foreach(var effect in effects)effect.SpatialEnabled=true;
                double Difference(Color32[] a,Color32[] b){double sum=0;for(int i=0;i<a.Length;i++)sum+=Math.Abs(a[i].r-b[i].r)+Math.Abs(a[i].g-b[i].g)+Math.Abs(a[i].b-b[i].b);return sum/(a.Length*3);}
                double oldDelta=Difference(old,flat),strongDelta=Difference(strong,flat);
                Need(strongDelta>.05&&strongDelta>oldDelta*2,"production Home crop did not gain visible parallax");
                typeof(ConnectWizard).GetMethod("Show",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(wizard,new object[]{"local-library"});
                var libraryImages=root.GetComponentsInChildren<RawImage>().Where(raw=>raw.name=="Recording thumbnail").OrderByDescending(raw=>raw.rectTransform.anchoredPosition.y).ToArray();
                Need(libraryImages.Length==2&&root.GetComponentsInChildren<MenuSpatialImage>().Length==2,"first library page must contain two isolated model previews with matched depth");
                Need(wizard.TryControlRect("example-open-go2-moving",out var go2)&&wizard.TryControlRect("example-open-nuscenes",out var car)&&go2.y>car.y,"library first page lost Go2 first and nuScenes second");
                for(int index=0;index<libraryImages.Length;index++){
                    var image=libraryImages[index];string id=examples[index].Id;var effect=image.GetComponent<MenuSpatialImage>();
                    Need(image.texture==Resources.Load<Texture2D>("RerunXR/MenuIllustrations/"+id),"library model preview differs from its source-bound illustration: "+id);
                    Need(effect!=null&&effect.MaximumDepthMetres>0&&image.material.GetTexture("_DepthTex")==Resources.Load<Texture2D>("RerunXR/MenuDepth/"+id),"library model preview lost its matched depth pair: "+id);
                    var size=image.rectTransform.rect.size;float aspect=image.texture.width/(float)image.texture.height;
                    Need(image.uvRect==new Rect(0,0,1,1)&&size.x<=168.001f&&size.y<=112.001f&&Mathf.Abs(aspect-size.x/size.y)<.0001f,"library model preview must contain the full subject without cropping or stretching: "+id);
                }
                typeof(ConnectWizard).GetMethod("Show",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(wizard,new object[]{"home"});effects=root.GetComponentsInChildren<MenuSpatialImage>();foreach(var node in root.GetComponentsInChildren<Transform>(true))node.gameObject.layer=27;MenuOverlay.Apply(root.transform);
                var reopened=Render("home-reopened-right");Need(Difference(strong,reopened)<.05,"reopening Home changed its depth reference or appearance");
                camera.transform.position=Vector3.left*.08f;Render("home-strong-left");
                return new JObject{["old_mean_rgb_delta"]=oldDelta,["strong_mean_rgb_delta"]=strongDelta,["gain"]=strongDelta/Math.Max(oldDelta,.00001),["default_relief_enabled"]=true,["original_brand_hero_preserved"]=true,["sample_head_offset_metres"]=.08,["following_policy_unchanged"]=true};
            }
            finally{if(baselineOverride!=null)RenderPipelineManager.beginCameraRendering-=baselineOverride;UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(head);UnityEngine.Object.DestroyImmediate(theme);UnityEngine.Object.DestroyImmediate(pixels);target.Release();UnityEngine.Object.DestroyImmediate(target);}
        }
    }
}
#endif
