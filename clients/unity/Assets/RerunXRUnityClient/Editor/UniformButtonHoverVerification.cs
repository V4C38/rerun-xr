#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation.Editor
{
    /// <summary>Production button fade at controlled presentation times, without a gaze-origin mask.</summary>
    public static class UniformButtonHoverVerification
    {
        const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException("Whole-button hover: "+message);}
        public static void Run(){try{Verify();EditorApplication.Exit(0);}catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}}
        public static void Verify()
        {
            string output=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")??Path.GetTempPath(),"ui-audit","whole-button-hover");Directory.CreateDirectory(output);
            var root=new GameObject("Whole-button hover render",typeof(RectTransform),typeof(Canvas));
            var cameraObject=new GameObject("Whole-button hover camera",typeof(Camera));var camera=cameraObject.GetComponent<Camera>();
            var theme=ScriptableObject.CreateInstance<RerunTheme>();theme.hover=Color.blue;theme.hoverIn=.1f;theme.hoverOut=.075f;
            var target=new RenderTexture(512,256,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);target.Create();
            var pixels=new Texture2D(512,256,TextureFormat.RGBA32,false,true);var previousTarget=RenderTexture.active;
            bool previousCapturing=PresentationTime.Capturing;float previousDelta=PresentationTime.CaptureFrameDeltaTime;
            var report=new JObject{["scope"]="Actual production button shader and hover component in Unity; no headset claim",["captures"]=new JArray()};
            try{
                camera.enabled=false;camera.orthographic=true;camera.orthographicSize=.15f;camera.aspect=2;camera.nearClipPlane=.01f;camera.farClipPlane=5;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;camera.cullingMask=1<<28;camera.targetTexture=target;
                root.layer=28;root.transform.position=Vector3.forward;root.transform.localScale=Vector3.one*.001f;root.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;
                var button=RerunPanelChrome.Surface(root.transform,"Shared hover button",new Rect(-210,-60,420,120),Color.red,14);button.gameObject.layer=28;
                var hover=button.gameObject.AddComponent<RadialHoverFeedback>();hover.Initialize(theme,Color.red,Color.blue);typeof(RadialHoverFeedback).GetMethod("Start",Hidden).Invoke(hover,null);
                var material=button.material;Need(!material.HasProperty("_Origin")&&!material.HasProperty("_Aspect"),"material still exposes gaze-origin/spread properties");
                PresentationTime.Capturing=true;
                Capture("idle",0);
                Advance(true,.025f);Capture("fade-in-25",.25f);
                Advance(true,.025f);Capture("fade-in-50",.5f);
                Advance(true,.05f);Capture("full",1);
                Advance(false,.0375f);Capture("fade-out-50",.5f);
                Advance(false,.0375f);Capture("released",0);
                Advance(true,.1f);typeof(RadialHoverFeedback).GetMethod("OnApplicationFocus",Hidden).Invoke(hover,new object[]{false});Capture("focus-reset",0);
                Advance(true,.1f);typeof(RadialHoverFeedback).GetMethod("OnDisable",Hidden).Invoke(hover,null);Capture("hidden-reset",0);
                report["result"]="passed";report["hover_in_seconds"]=theme.hoverIn;report["hover_out_seconds"]=theme.hoverOut;report["footprint_independent_of_gaze_origin"]=true;
                File.WriteAllText(Path.Combine(output,"verification.json"),report.ToString());
                Debug.Log("RERUN_XR_WHOLE_BUTTON_HOVER_PASS uniform full-surface fade, short in/out, focus and visibility reset");
                void Advance(bool selected,float delta){button.color=selected?theme.hover:Color.red;PresentationTime.CaptureFrameDeltaTime=delta;typeof(RadialHoverFeedback).GetMethod("LateUpdate",Hidden).Invoke(hover,null);}
                void Capture(string name,float expected){
                    Need(Mathf.Abs(material.GetFloat("_Reveal")-expected)<.001f,name+" intensity");Canvas.ForceUpdateCanvases();camera.Render();RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,512,256),0,0);pixels.Apply();RenderTexture.active=previousTarget;
                    float blend=Mathf.SmoothStep(0,1,expected);var expectedColor=Color.Lerp(Color.red,Color.blue,blend);var center=pixels.GetPixel(256,128);
                    foreach(var probe in new[]{new Vector2Int(110,100),new Vector2Int(400,100),new Vector2Int(110,156),new Vector2Int(400,156)}){
                        var color=pixels.GetPixel(probe.x,probe.y);Need(Mathf.Abs(color.r-center.r)<.025f&&Mathf.Abs(color.b-center.b)<.025f,name+" grew from a point instead of fading uniformly");
                    }
                    Need(Mathf.Abs(center.r-expectedColor.r)<.035f&&Mathf.Abs(center.b-expectedColor.b)<.035f,name+" incorrect render intensity: "+center);
                    File.WriteAllBytes(Path.Combine(output,name+".png"),pixels.EncodeToPNG());((JArray)report["captures"]).Add(name);
                }
            }finally{
                PresentationTime.Capturing=previousCapturing;PresentationTime.CaptureFrameDeltaTime=previousDelta;RenderTexture.active=previousTarget;camera.targetTexture=null;target.Release();
                foreach(var item in new UnityEngine.Object[]{root,cameraObject,theme,pixels,target})UnityEngine.Object.DestroyImmediate(item);
            }
        }
    }
}
#endif
