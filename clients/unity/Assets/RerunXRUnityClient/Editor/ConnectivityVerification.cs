#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Connectivity;
using RerunXR.Presentation;
using RerunXR.Presentation.Connectivity;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Production camera orientation/QR decoder plus actual wizard ray/UI pixels.
    /// Physical camera permission/access, mDNS and Wi-Fi remain separate device gates.</summary>
    public static class ConnectivityVerification
    {
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException("Connectivity: "+message);}
        public static void Run()
        {
            var output=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"connectivity-next","unity");Directory.CreateDirectory(output);
            try{WalkingSkeletonBuild.Configure();Verify(output);EditorApplication.Exit(0);}catch(Exception error){File.WriteAllText(Path.Combine(output,"verification.json"),new JObject{{"result","failed"},{"error",error.ToString()},{"hardware_verified",false}}.ToString());Debug.LogException(error);EditorApplication.Exit(1);}
        }
        public static void Verify(string output)
        {
            using var preferences=new PreferenceVerificationScope();
            var manifest=XDocument.Parse("<manifest xmlns:android='http://schemas.android.com/apk/res/android'><application><activity android:name='ActualPicoUnityActivity'><intent-filter><action android:name='android.intent.action.MAIN'/></intent-filter></activity></application></manifest>");
            Need(ConnectivityAndroidBuild.AddConnectIntent(manifest),"actual launcher manifest connect intent");Need((string)manifest.Root.Element("application").Attribute(XNamespace.Get("http://schemas.android.com/apk/res/android")+"usesCleartextTraffic")=="true","release APK must allow plain LAN connections");var once=manifest.ToString();Need(ConnectivityAndroidBuild.AddConnectIntent(manifest)&&manifest.ToString()==once,"connect intent must be idempotent");
            var missing=XDocument.Parse("<manifest><application><activity name='Other'/></application></manifest>");Need(!ConnectivityAndroidBuild.AddConnectIntent(missing),"never invent a launcher when generated manifest has none");
            var source=new byte[]{4,5,6,1,2,3}.Select(value=>new Color32(value,value,value,255)).ToArray();
            var expected=new[]{new byte[]{1,2,3,4,5,6},new byte[]{4,1,5,2,6,3},new byte[]{6,5,4,3,2,1},new byte[]{3,6,2,5,1,4},new byte[]{4,5,6,1,2,3},new byte[]{1,4,2,5,3,6},new byte[]{3,2,1,6,5,4},new byte[]{6,3,5,2,4,1}};
            byte[] luma=null;
            for(var mirrored=0;mirrored<2;mirrored++)for(var rotation=0;rotation<4;rotation++)
            {CameraQrScanner.PrepareFrame(source,3,2,rotation*90,mirrored==1,ref luma,out var width,out var height);Need(luma.SequenceEqual(expected[mirrored*4+rotation]),"actual camera orientation mapping "+rotation+"/"+mirrored);Need(width*height==6,"camera dimensions");}
            var qr=JObject.Parse(File.ReadAllText(Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"connectivity-next","managed","qr-fixture.json")));var modules=(int)qr["width"];const int scale=4;var side=(modules+8)*scale;
            var rgba=Enumerable.Repeat(new Color32(255,255,255,255),side*side).ToArray();
            for(var y=0;y<modules;y++)for(var x=0;x<modules;x++)if((bool)qr["modules"][y*modules+x])for(var dy=0;dy<scale;dy++)for(var dx=0;dx<scale;dx++)rgba[(side-1-((y+4)*scale+dy))*side+(x+4)*scale+dx]=new Color32(0,0,0,255);
            CameraQrScanner.PrepareFrame(rgba,side,side,0,false,ref luma,out var columns,out var rows);var credentials=new QrFrameDecoder().Decode(luma,columns,rows);Need(credentials!=null&&credentials.Endpoint.Scheme=="ws"&&credentials.Endpoint.AbsolutePath=="/rerun-xr","actual host QR pixels through camera conversion and production decoder");
            var theme=AssetDatabase.LoadAssetAtPath<RerunTheme>("Assets/RerunXRUnityClient/Settings/RerunTheme.asset");Need(theme!=null,"packaged theme");
            var root=new GameObject("Connection wizard proof",typeof(RectTransform));var wizard=root.AddComponent<ConnectWizard>();var cameraRoot=new GameObject("Connection UI pixel camera",typeof(Camera));var camera=cameraRoot.GetComponent<Camera>();var target=new RenderTexture(720,1080,24);target.Create();var pixels=new Texture2D(720,1080,TextureFormat.RGBA32,false);
            try
            {
                wizard.Initialize(theme,(_,__)=>Task.CompletedTask);root.transform.position=Vector3.zero;root.transform.rotation=Quaternion.identity;
                camera.transform.position=new Vector3(0,0,-2);camera.orthographic=true;camera.orthographicSize=.58f;camera.aspect=720f/1080;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;camera.cullingMask=1<<29;camera.targetTexture=target;
                void ClickName(string name){Need(wizard.TryControlRect(name,out var rect),"missing wizard control "+name);Click(rect.center.x,rect.center.y);}
                void Click(float x,float y){var ray=new Ray(root.transform.TransformPoint(new Vector3(x,y,-100)),root.transform.forward);Need(wizard.Pointer(ray,true,true),"production wizard ray missed");wizard.Pointer(ray,false,false);}
                Need(wizard.TryControlRect("connect-rerun",out var connectChoice),"main menu has no Rerun route");Click(connectChoice.center.x,connectChoice.center.y);Need(wizard.Page=="connect","main menu did not open connection options");
                ClickName("manual");Need(wizard.Page=="manual","manual route does not use pointer");ClickName("key-1");Need(root.GetComponentsInChildren<Text>().Any(label=>label.text=="1"),"on-screen host keyboard");wizard.ShowConnectionOptions();ClickName("pin-connect");Need(wizard.Page=="pin","PIN entry asks for address");ClickName("key-2");Need(root.GetComponentsInChildren<Text>().Any(label=>label.text=="2"),"on-screen PIN keyboard");
                Need(root.GetComponentsInChildren<Text>().All(label=>!label.supportRichText),"untrusted host metadata can inject rich text");
                foreach(var item in root.GetComponentsInChildren<Transform>())item.gameObject.layer=29;Canvas.ForceUpdateCanvases();camera.Render();var prior=RenderTexture.active;RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,720,1080),0,0);pixels.Apply();RenderTexture.active=prior;
                var withText=pixels.GetPixels32();File.WriteAllBytes(Path.Combine(output,"connect-wizard.png"),pixels.EncodeToPNG());
                var labels=root.GetComponentsInChildren<Text>();foreach(var label in labels)label.enabled=false;Canvas.ForceUpdateCanvases();camera.Render();prior=RenderTexture.active;RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,720,1080),0,0);pixels.Apply();RenderTexture.active=prior;var noText=pixels.GetPixels32();foreach(var label in labels)label.enabled=true;
                var ink=Enumerable.Range(0,withText.Length).Count(i=>Math.Abs(withText[i].r-noText[i].r)+Math.Abs(withText[i].g-noText[i].g)+Math.Abs(withText[i].b-noText[i].b)>20);Need(ink>250,"actual uGUI wizard text produced no glyph pixels");
                Need(wizard.GetComponentsInChildren<Transform>().Length<300,"wizard resources exceed bounded controls");wizard.gameObject.SetActive(false);Need(!wizard.Interactive,"closed wizard still routes pointer");wizard.Reopen();Need(wizard.Page=="home"&&wizard.RecentHostCount==0,"reopen retained credentials or stale page");
                File.WriteAllText(Path.Combine(output,"verification.json"),new JObject{{"result","passed"},{"android_generated_manifest_idempotent",true},{"camera_orientation_cases",8},{"rust_qr_to_actual_camera_conversion_to_zxing",true},{"production_pointer_manual_and_pin",true},{"actual_ui_ink_pixels",ink},{"bounded_controls",true},{"no_rich_text_injection",true},{"physical_camera_verified",false},{"hardware_verified",false}}.ToString());
            }
            finally{UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(cameraRoot);UnityEngine.Object.DestroyImmediate(pixels);target.Release();UnityEngine.Object.DestroyImmediate(target);}
        }
    }
}
#endif
