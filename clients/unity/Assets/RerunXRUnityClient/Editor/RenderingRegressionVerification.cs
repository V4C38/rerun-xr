#if UNITY_EDITOR
using System;
using UnityEngine;
using UnityEngine.UI;
using System.IO;
using System.Reflection;
namespace RerunXR.Presentation.Editor
{
    internal static class RenderingRegressionVerification
    {
        const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        static void Adjust(VolumeRenderer volume,float observed,float budget,bool active,bool manipulating,float now)=>typeof(VolumeRenderer).GetMethod("AdjustQuality",Hidden).Invoke(volume,new object[]{observed,budget,active,manipulating,now});
        static float Estimate(float frame,float target,float budget)=>(float)typeof(VolumeRenderer).GetMethod("FrameTimingEstimate",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{frame,target,budget});
        static void Configure(PanelGrabAnchor anchor,MotionSystem workspace,MotionSystem driver)=>typeof(PanelGrabAnchor).GetMethod("Configure",Hidden).Invoke(anchor,new object[]{workspace,driver});
        static void Slot(PanelGrabAnchor anchor)=>typeof(PanelGrabAnchor).GetMethod("SetSlot",Hidden).Invoke(anchor,new object[]{Vector3.forward,Quaternion.identity,(float?).001f});
        static void Need(bool condition,string message){if(!condition)throw new InvalidOperationException("Rendering regression: "+message);}
        internal static void Verify()
        {
            var root=new GameObject("Rendering policy regressions");var theme=ScriptableObject.CreateInstance<RerunTheme>();
            try{
                var volume=root.AddComponent<VolumeRenderer>();
                for(int i=0;i<64;i++)Adjust(volume,.03f,.01f,true,false,i*.1f);
                Need(volume.MaximumSteps==32&&Mathf.Approximately(volume.ResolutionScale,.5f),"volume quality fell below the readable floor");
                for(int i=0;i<32;i++)Adjust(volume,Estimate(1f/72,1f/72,.01f),.01f,true,false,10+i*1.1f);
                Need(volume.MaximumSteps==128&&Mathf.Approximately(volume.ResolutionScale,1),"missing GPU timing prevented quality recovery");
                Adjust(volume,float.NaN,.01f,true,false,100);Need(volume.MaximumSteps==128,"invalid timing degraded quality");
                var workspace=root.AddComponent<MotionSystem>();workspace.theme=theme;
                var panel=new GameObject("Recording panel",typeof(RectTransform));panel.transform.SetParent(root.transform,false);var driver=panel.AddComponent<MotionSystem>();driver.theme=theme;driver.role=MotionRole.Panel;var anchor=panel.AddComponent<PanelGrabAnchor>();Configure(anchor,workspace,driver);Slot(anchor);
                Need(Mathf.Abs(driver.targetScale-.000675f)<.00000001f,"recording panel did not shrink by ten percent");
                driver.role=MotionRole.Timeline;Slot(anchor);Need(Mathf.Abs(driver.targetScale-.0003375f)<.00000001f,"timeline did not shrink by ten percent");
                var standalone=new GameObject("Main menu",typeof(RectTransform));standalone.transform.SetParent(root.transform,false);standalone.transform.localScale=Vector3.one*.001f;var menu=standalone.AddComponent<PanelGrabAnchor>();menu.ConfigureStandalone(theme,null);
                Need(Mathf.Approximately((float)typeof(PanelGrabAnchor).GetProperty("PresentationSizeFactor",Hidden).GetValue(menu),.75f),"main menu was shrunk with recording panels");
                VerifyNarrativeForeground(theme);
                Debug.Log("RERUN_XR_RENDERING_POLICY_PASS bounded quality, missing-GPU recovery, recording/timeline size and unchanged menu");
            }finally{UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(theme);}
        }
        internal static void VerifyNarrativeForeground(RerunTheme theme)
        {
            var cameraObject=new GameObject("Narrative highlight render oracle",typeof(Camera));var camera=cameraObject.GetComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.orthographicSize=.3f;camera.aspect=1;camera.nearClipPlane=.01f;camera.farClipPlane=5;camera.cullingMask=1<<NarrativeBackdropFeature.Layer;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;
            var target=new RenderTexture(256,256,24);target.Create();camera.targetTexture=target;var pixels=new Texture2D(256,256,TextureFormat.RGBA32,false);
            var root=new GameObject("Narrative foreground oracle",typeof(RectTransform),typeof(Canvas));root.transform.position=Vector3.forward;root.transform.localScale=Vector3.one*.001f;var canvas=root.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;canvas.overrideSorting=true;canvas.sortingOrder=1800;
            var backdrop=NarrativeBackdrop.Create(root.transform,new Rect(-230,-90,460,180));var brush=backdrop.GetComponent<NarrativeBrushVolume>();brush.SendMessage("OnEnable");brush.RefreshVisibility();
            var button=RerunPanelChrome.Surface(root.transform,"Hovered narrative action",new Rect(-110,-28,220,56),Color.red,8);var highlight=new Material(Resources.Load<Shader>("RadialHover")){renderQueue=4000};highlight.SetColor("_HoverColor",Color.blue);highlight.SetFloat("_Reveal",1);button.material=highlight;
            var label=RerunPanelChrome.Label(button.transform,"Continue",new Rect(-100,-25,200,50),theme,22);label.alignment=TextAnchor.MiddleCenter;label.color=Color.white;
            MenuOverlay.Apply(root.transform);button.material=highlight;NarrativeBackdropFeature.SetLayer(root.transform);
            var before=RenderTexture.active;
            try{
                Canvas.ForceUpdateCanvases();int prior=NarrativeBackdropFeature.Drawn;camera.Render();RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,256,256),0,0);pixels.Apply();
                Need(NarrativeBackdropFeature.Drawn>prior,"narrative brush pass did not execute");int blue=0,white=0;
                for(int y=120;y<136;y++)for(int x=94;x<162;x++){var c=pixels.GetPixel(x,y);if(c.b>.85f&&c.r<.15f&&c.g<.15f)blue++;if(c.r>.8f&&c.g>.8f&&c.b>.8f)white++;}
                Need(blue>400&&white>20,"swooshes distorted the hovered button or its sharp text: blue="+blue+" white="+white);
                int cloudPixels=0;
                for(int y=0;y<256;y++)for(int x=0;x<256;x++){
                    if(x>=78&&x<=178&&y>=112&&y<=144)continue;
                    var color=pixels.GetPixel(x,y);if(Mathf.Max(color.r,color.g,color.b)>.025f)cloudPixels++;
                }
                Need(cloudPixels>100,"cloud pass ran but its colored backdrop was invisible: pixels="+cloudPixels);
                var opacity=root.AddComponent<CanvasGroup>();opacity.alpha=0;Canvas.ForceUpdateCanvases();brush.RefreshVisibility();
                Need(!brush.GetComponentInChildren<MeshRenderer>(true).enabled,"hidden parent left cloud visible");
                opacity.alpha=1;Canvas.ForceUpdateCanvases();brush.RefreshVisibility();
                Need(brush.GetComponentInChildren<MeshRenderer>(true).enabled,"transparent layout marker disabled cloud after parent reappeared");
                // Repeat an unchanged camera frame: the cloud has no random screen
                // phase or history state that can change its density between draws.
                var stable=pixels.GetPixels32();camera.Render();RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,256,256),0,0);pixels.Apply();var repeated=pixels.GetPixels32();
                for(int i=0;i<stable.Length;i++)Need(Mathf.Abs(stable[i].r-repeated[i].r)<=1&&Mathf.Abs(stable[i].g-repeated[i].g)<=1&&Mathf.Abs(stable[i].b-repeated[i].b)<=1,"an unchanged cloud frame flickered");
                camera.orthographic=false;camera.fieldOfView=2*Mathf.Atan(.3f)*Mathf.Rad2Deg;
                camera.Render();RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,256,256),0,0);pixels.Apply();
                int perspectiveCloudPixels=0;
                for(int y=0;y<256;y++)for(int x=0;x<256;x++){
                    if(x>=78&&x<=178&&y>=112&&y<=144)continue;
                    var color=pixels.GetPixel(x,y);if(Mathf.Max(color.r,color.g,color.b)>.025f)perspectiveCloudPixels++;
                }
                Need(perspectiveCloudPixels>100,"perspective cloud invisible: pixels="+perspectiveCloudPixels);
                var infiniteProjection=camera.projectionMatrix;infiniteProjection.m22=-1;infiniteProjection.m23=-2*camera.nearClipPlane;camera.projectionMatrix=infiniteProjection;
                camera.Render();RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,256,256),0,0);pixels.Apply();
                int infiniteCloudPixels=0;
                for(int y=0;y<256;y++)for(int x=0;x<256;x++){
                    if(x>=78&&x<=178&&y>=112&&y<=144)continue;
                    var color=pixels.GetPixel(x,y);if(Mathf.Max(color.r,color.g,color.b)>.025f)infiniteCloudPixels++;
                }
                Need(infiniteCloudPixels>100,"infinite far-plane cloud invisible: pixels="+infiniteCloudPixels);
                camera.ResetProjectionMatrix();camera.orthographic=true;
                brush.enabled=false;int copies=NarrativeBackdropFeature.Copied;camera.Render();RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,256,256),0,0);pixels.Apply();
                Need(NarrativeBackdropFeature.Copied==copies,"disabled cloud still copied/filtered camera color");
                int sharpWhite=0,sharpBlue=0;for(int y=120;y<136;y++)for(int x=94;x<162;x++){var c=pixels.GetPixel(x,y);if(c.r>.8f&&c.g>.8f&&c.b>.8f)sharpWhite++;if(c.b>.85f&&c.r<.15f&&c.g<.15f)sharpBlue++;}Need(sharpWhite>20&&sharpBlue>400,"foreground text/buttons depended on cloud rendering");
                brush.enabled=true;brush.RefreshVisibility();camera.Render();RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,256,256),0,0);pixels.Apply();
                var builds=Environment.GetEnvironmentVariable("RERUN_XR_BUILDS");if(!string.IsNullOrEmpty(builds)){var output=Path.Combine(builds,"ui-audit");Directory.CreateDirectory(output);File.WriteAllBytes(Path.Combine(output,"narrative-highlight-layering.png"),pixels.EncodeToPNG());}
                Debug.Log("RERUN_XR_NARRATIVE_HIGHLIGHT_PASS sharp hovered action and text above volumetric swooshes");
            }finally{RenderTexture.active=before;camera.targetTexture=null;target.Release();foreach(var item in new UnityEngine.Object[]{root,cameraObject,target,pixels,highlight})UnityEngine.Object.DestroyImmediate(item);}
        }
    }
}
#endif
