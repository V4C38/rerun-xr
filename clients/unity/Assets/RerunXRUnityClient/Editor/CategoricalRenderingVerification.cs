using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using TMPro;
using UnityEditor;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Supplemental synthetic pixel/interaction proof of the actual bounded uGUI renderers.</summary>
    public static class CategoricalRenderingVerification
    {
        static void Need(bool value,string detail){if(!value)throw new InvalidOperationException("Categorical graphics: "+detail);}
        public static void VerifyAndExit(){try{Verify();EditorApplication.Exit(0);}catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}}
        public static void Verify()
        {
            string output=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"categorical");Directory.CreateDirectory(output);
            var theme=ScriptableObject.CreateInstance<RerunTheme>();var font=AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(RerunXR.Presentation.Editor.LabelFontAssets.Ensure());var stateObject=new GameObject("Synthetic production state proof",typeof(Canvas),typeof(CanvasGroup));var barObject=new GameObject("Synthetic production bar proof",typeof(Canvas),typeof(CanvasGroup));
            try{
                var states=stateObject.AddComponent<StateTimelinePanelRenderer>();states.Initialize(theme,font,"Synthetic states");
                JObject Content(string value,params byte[] rgba)=>new JObject{["value"]=value,["label"]=value,["rgba"]=new JArray(rgba.Select(channel=>(int)channel))};
                JObject Phase(long lo,long hi,JObject content)=>new JObject{["start"]=lo,["end"]=hi,["source_start"]=lo,["source_end"]=hi,["content"]=content};
                var stateJson=new JObject{["version"]=1,["epoch"]="graphics_states",["window"]=new JArray(0,100),["lane_offset"]=0,["total_lanes"]=1,["groups"]=new JArray(new JObject{["entity_idx"]=7,["entity_path"]="/synthetic/states",["component"]="StateChange:state",["static_data"]=false,["source_instance_count"]=1,["lanes"]=new JArray(new JObject{["source_instance"]=0,["phases"]=new JArray(Phase(0,35,Content("red",255,0,0,255)),Phase(35,70,Content("mid",75,160,245,255)),Phase(70,100,Content("blue alpha",0,0,255,128)))})})};
                states.Apply(StateTimelinePanel.Parse(16,7,stateJson),"Production state colors",100);stateObject.transform.localScale=Vector3.one*.001f;
                var stateCapture=Capture(states,Path.Combine(output,"production-state-colors.png"));
                try{Check(stateCapture,states,new Vector2(-62,130),new Color(1,0,0,1),"opaque red original interval");UnityEngine.Color mid=new Color32(75,160,245,255);if(QualitySettings.activeColorSpace==ColorSpace.Linear)mid=mid.linear;Check(stateCapture,states,new Vector2(68,130),mid,"pinned sRGB byte color in linear presentation");Check(stateCapture,states,new Vector2(202,130),new Color(0,0,128f/255,1),"source alpha over black well");}finally{UnityEngine.Object.DestroyImmediate(stateCapture.Image);UnityEngine.Object.DestroyImmediate(stateCapture.Camera.gameObject);stateCapture.Target.Release();UnityEngine.Object.DestroyImmediate(stateCapture.Target);}
                Need(states.TraceVertexCount<=32768*12+256&&states.LabelPoolCount==48,"State geometry/labels escaped bounded pools");
                uint selected=0;states.SelectionRequested+=key=>selected=key.EntityIndex;var ray=new Ray(states.transform.TransformPoint(new Vector3(-62,130,-100)),states.transform.forward);states.Pointer(ray,true,true);Need(states.Captured,"State surface did not capture pointer16");states.Pointer(ray,false,false);Need(selected==7&&!states.Captured,"Original state source selection failed");long lo=0,hi=0;states.WindowRequested+=(a,b,_)=>{lo=a;hi=b;};var zoom=new Ray(states.transform.TransformPoint(new Vector3(-151,182,-100)),states.transform.forward);states.Pointer(zoom,true,true);states.Pointer(zoom,false,false);Need(hi>lo&&hi-lo<100,"State zoom did not emit an authoritative narrower exact window");
                var bars=barObject.AddComponent<BarChartPanelRenderer>();bars.Initialize(theme,font,"Synthetic bars");
                var barJson=new JObject{["version"]=1,["epoch"]="graphics_bars",["x_range"]=new JArray(0,4),["y_range"]=new JArray(-4,4),["legend"]=false,["charts"]=new JArray(new JObject{["entity_idx"]=8,["entity_path"]="/synthetic/bars",["source_time"]=0,["source_row_id"]="row_00000000000000000000000000000001",["source_dtype"]="F64",["rgba"]=new JArray(0,255,0,255),["x_range"]=new JArray(0,4),["y_range"]=new JArray(-4,4),["reduced"]=new JObject{["source_count"]=2,["invalid_count"]=0,["density_method"]="source",["bars"]=new JArray(new JObject{["source_index"]=0,["left"]=0,["width"]=1,["value"]=3},new JObject{["source_index"]=1,["left"]=3,["width"]=-1,["value"]=-3}),["buckets"]=new JArray()}})};
                bars.Apply(BarChartPanel.Parse(17,8,barJson),"Production left-edge signed-width bars");barObject.transform.localScale=Vector3.one*.001f;stateObject.SetActive(false);
                var barCapture=Capture(bars,Path.Combine(output,"production-signed-bars.png"));try{
                    // Plot bounds independently specified by the panel contract: x[-290,326],y[-148,146], plus well centre(0,-20).
                    Check(barCapture,bars,new Vector2(-213,16),Color.green,"left edge0 width1 positive bar");Check(barCapture,bars,new Vector2(95,-94),Color.green,"left edge3 width-1 negative bar");Check(barCapture,bars,new Vector2(-59,16),Color.black,"unoccupied abscissa gap");
                }finally{UnityEngine.Object.DestroyImmediate(barCapture.Image);UnityEngine.Object.DestroyImmediate(barCapture.Camera.gameObject);barCapture.Target.Release();UnityEngine.Object.DestroyImmediate(barCapture.Target);}
                Need(bars.TraceVertexCount<1024&&bars.LabelPoolCount==48,"Bar source geometry or label pool grew");
                uint barSource=0;bars.SelectionRequested+=key=>barSource=key.EntityIndex;ray=new Ray(bars.transform.TransformPoint(new Vector3(-213,16,-100)),bars.transform.forward);bars.Pointer(ray,true,true);Need(bars.Captured,"Bar pointer17 did not capture");bars.Pointer(ray,false,false);Need(barSource==8,"Bar source selection changed original identity");
                File.WriteAllText(Path.Combine(output,"production-gpu-verification.json"),new JObject{["result"]="passed",["synthetic_supplement"]=true,["actual_uGUI_source_color_reads"]=6,["source_alpha"]=true,["signed_left_edge_widths"]=true,["pointer16_17"]=true,["bounded_label_pool_per_panel"]=48,["hardware_verified"]=false}.ToString());Debug.Log("RERUN_XR_CATEGORICAL_GPU_PASS production_uGUI_colors_alpha_geometry_pointer16_17");
            }finally{UnityEngine.Object.DestroyImmediate(stateObject);UnityEngine.Object.DestroyImmediate(barObject);UnityEngine.Object.DestroyImmediate(theme);}
        }
        sealed class ImageCapture{public Camera Camera;public RenderTexture Target;public Texture2D Image;}
        static ImageCapture Capture(CategoricalPanelRenderer panel,string path){var root=new GameObject("Categorical isolated camera");var camera=root.AddComponent<Camera>();camera.transform.SetPositionAndRotation(panel.transform.position-panel.transform.forward*.7f,panel.transform.rotation);camera.orthographic=true;camera.orthographicSize=230*panel.transform.lossyScale.y*1.02f;camera.aspect=720f/460;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.magenta;var layers=panel.GetComponentsInChildren<Transform>(true).ToDictionary(t=>t,t=>t.gameObject.layer);foreach(var t in layers.Keys)t.gameObject.layer=28;camera.cullingMask=1<<28;var target=new RenderTexture(720,460,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;var previous=RenderTexture.active;try{Canvas.ForceUpdateCanvases();foreach(var text in panel.GetComponentsInChildren<TMP_Text>())text.ForceMeshUpdate();camera.Render();RenderTexture.active=target;var image=new Texture2D(720,460,TextureFormat.RGBA32,false,true);image.ReadPixels(new Rect(0,0,720,460),0,0);image.Apply();File.WriteAllBytes(path,image.EncodeToPNG());return new ImageCapture{Camera=camera,Target=target,Image=image};}finally{RenderTexture.active=previous;foreach(var layer in layers)if(layer.Key!=null)layer.Key.gameObject.layer=layer.Value;}}
        static void Check(ImageCapture capture,CategoricalPanelRenderer panel,Vector2 local,Color expected,string detail){var pixel=capture.Camera.WorldToScreenPoint(panel.transform.TransformPoint(local));int x=Mathf.Clamp(Mathf.RoundToInt(pixel.x),0,719),y=Mathf.Clamp(Mathf.RoundToInt(pixel.y),0,459);var actual=capture.Image.GetPixel(x,y);Need(Mathf.Max(Mathf.Abs(actual.r-expected.r),Mathf.Abs(actual.g-expected.g),Mathf.Abs(actual.b-expected.b))<.025f,detail+" expected "+expected+" actual "+actual+" @"+x+","+y);}
    }
}
