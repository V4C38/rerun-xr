#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEditor;
using UnityEngine;
using TMPro;
namespace RerunXR.Spikes.Editor
{
    public static class UiLocalizationVerification
    {
        public static void Prepare(){RerunXR.Presentation.Editor.RecordedPanelFontAssets.Ensure();AssetDatabase.SaveAssets();}
        static void VerifyOverlayGlyphs(string output){
            var root=new GameObject("Mixed-script overlay",typeof(RectTransform),typeof(Canvas));root.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;root.transform.position=Vector3.forward;root.transform.localScale=Vector3.one*.001f;
            var cameraObject=new GameObject("Overlay glyph camera",typeof(Camera));var camera=cameraObject.GetComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.orthographicSize=.14f;camera.aspect=2;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;camera.cullingMask=1<<29;
            var target=new RenderTexture(1024,512,24);camera.targetTexture=target;target.Create();var pixels=new Texture2D(1024,512,TextureFormat.RGB24,false);
            try{
                var node=new GameObject("Narration glyphs",typeof(RectTransform),typeof(CanvasRenderer),typeof(TextMeshProUGUI));node.transform.SetParent(root.transform,false);var text=node.GetComponent<TextMeshProUGUI>();text.font=Resources.Load<TMP_FontAsset>("RerunXR/Fonts/Inter-Medium-SDF");text.text="Rerun XR 让物理 AI 数据生动呈现。";text.fontSize=36;text.color=new Color(.71f,.55f,1);text.alignment=TextAlignmentOptions.Center;text.rectTransform.sizeDelta=new Vector2(520,200);
                text.ForceMeshUpdate();MenuOverlay.Apply(root.transform);text.ForceMeshUpdate();MenuOverlay.Apply(root.transform);
                var fallback=root.GetComponentsInChildren<TMP_SubMeshUI>();if(fallback.Length==0)throw new Exception("Mixed-script test has no CJK fallback mesh");
                foreach(var glyphs in fallback)if(glyphs.fontAsset!=null&&(!glyphs.sharedMaterial.HasProperty("_GradientScale")||glyphs.sharedMaterial.mainTexture!=glyphs.fontAsset.atlasTextures[0]))throw new Exception("Overlay replaced the CJK SDF shader or atlas");
                foreach(var child in root.GetComponentsInChildren<Transform>(true))child.gameObject.layer=29;
                Canvas.ForceUpdateCanvases();camera.Render();var previous=RenderTexture.active;RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,1024,512),0,0);pixels.Apply();RenderTexture.active=previous;File.WriteAllBytes(Path.Combine(output,"mixed-script-overlay.png"),pixels.EncodeToPNG());
            }finally{UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(cameraObject);UnityEngine.Object.DestroyImmediate(pixels);target.Release();UnityEngine.Object.DestroyImmediate(target);}
        }
        public static void Run(){
            Prepare();
            var en=JObject.Parse(Resources.Load<TextAsset>("RerunXR/Localization/en").text);
            var zh=JObject.Parse(Resources.Load<TextAsset>("RerunXR/Localization/zh-Hans").text);
            if(!en.Properties().Select(p=>p.Name).OrderBy(v=>v).SequenceEqual(zh.Properties().Select(p=>p.Name).OrderBy(v=>v)))throw new Exception("Locale key coverage differs");
            foreach(var locale in new[]{"zh","zh-CN","zh-Hans","zh-TW","zh_HK"})if(!UiLocalization.ChineseLocale(locale))throw new Exception("Chinese locale not recognized: "+locale);
            foreach(var locale in new[]{"en","en-US","ja-JP","de-DE","zhx",null})if(UiLocalization.ChineseLocale(locale))throw new Exception("Unsupported locale selected Chinese");
            var font=Resources.Load<TMP_FontAsset>("RerunXR/Fonts/NotoSansCJKsc-SDF");
            var characters=string.Concat(zh.Properties().Select(p=>(string)p.Value)).Where(c=>c>=0x3400&&c<=0x9fff).Distinct().ToArray();
            foreach(char c in characters)if(!font.HasCharacter(c))throw new Exception("Chinese UI glyph missing: "+c);
            foreach(var key in en.Properties()){
                var pattern=@"\{[0-9]+(?:[^{}]*)\}";
                var left=System.Text.RegularExpressions.Regex.Matches((string)key.Value,pattern).Cast<System.Text.RegularExpressions.Match>().Select(m=>m.Value).OrderBy(v=>v);
                var right=System.Text.RegularExpressions.Regex.Matches((string)zh[key.Name],pattern).Cast<System.Text.RegularExpressions.Match>().Select(m=>m.Value).OrderBy(v=>v);
                if(!left.SequenceEqual(right))throw new Exception("Translated placeholders differ: "+key.Name);
            }
            foreach(var line in AuthoredNarrationCatalogue.Current.Lines.Where(l=>l.Language=="en"))if(!AuthoredNarrationCatalogue.Current.Lines.Any(l=>l.Id==line.Id+".zh"&&l.Language=="zh"))throw new Exception("Chinese speech line missing: "+line.Id);
            // Exercise real language changes without retaining verification preferences.
            UiLocalization.Text("Settings");var previous=UiLocalization.Preference;
            bool saved=PlayerPrefs.HasKey("rerunxr.language");int raw=PlayerPrefs.GetInt("rerunxr.language",0);
            var app=new GameObject("Localized verification caption",typeof(RectTransform),typeof(UnityEngine.UI.Text));
            var source=new GameObject("Original recording text",typeof(RectTransform),typeof(UnityEngine.UI.Text));
            try{
                UiLocalization.SetPreference(UiLanguagePreference.English);
                var cameraGuidance=Go2CameraStatusCopy.Message("marker_too_small");
                if(cameraGuidance!="Move closer to the Go2 marker.")throw new Exception("Small Go2 marker has no actionable guidance");
                app.GetComponent<UnityEngine.UI.Text>().text=UiLocalization.Text("Settings");
                source.GetComponent<UnityEngine.UI.Text>().text=new string("Settings".ToCharArray());
                System.Threading.Tasks.Parallel.For(0,2048,index=>{if(UiLocalization.Text("Checking recording")!="Checking recording")throw new Exception("Worker progress localization changed language");});
                UiLocalization.BindFont(app.GetComponent<UnityEngine.UI.Text>(),Resources.Load<Font>("RerunXR/Fonts/JetBrainsMono-Regular"));
                UiLocalization.SetPreference(UiLanguagePreference.SimplifiedChinese);
                foreach(var reason in new[]{"marker_too_small","no_marker","reprojection","gravity_tilt","Allow camera access to find Go2."})
                    if(Go2CameraStatusCopy.Message(reason)==reason||Go2CameraStatusCopy.Message(reason)==(string)en[UiLocalization.Original(Go2CameraStatusCopy.Message(reason))])throw new Exception("Expected Go2 camera guidance is not translated: "+reason);
                if(Go2CameraStatusCopy.Message("Unexpected camera failure #17")!="Unexpected camera failure #17")throw new Exception("Go2 camera guidance hid an unexpected diagnostic");
                foreach(var fact in new[]{"Navigation completed · looking for marker","Navigation failed · looking for marker","Robot stopped · looking for marker","Robot moving","Stopped · Resume operation","Resuming operation…","Waiting for robot recovery…","Resume timed out. Check robot status and try again."})
                    if(Go2DemoStatusCopy.Message(fact)==fact||Go2DemoStatusCopy.Message(fact)==(string)en[UiLocalization.Original(Go2DemoStatusCopy.Message(fact))])throw new Exception("Known Go2 navigation fact is not translated: "+fact);
                if(Go2DemoStatusCopy.Message("Unexpected backend failure #17")!="Unexpected backend failure #17")throw new Exception("Go2 navigation copy hid an unexpected diagnostic");
                if(app.GetComponent<UnityEngine.UI.Text>().text!="设置"||source.GetComponent<UnityEngine.UI.Text>().text!="Settings")throw new Exception("Language refresh changed source data or missed UI copy");
                if(!app.GetComponent<UnityEngine.UI.Text>().font.name.Contains("Noto"))throw new Exception("Chinese font not applied after language change");
                if(AuthoredNarrationCatalogue.Current.Get("tour.welcome").Language!="zh")throw new Exception("Chinese preference did not select Mandarin PCM");
                UiLocalization.SetPreference(UiLanguagePreference.English);
                if(!app.GetComponent<UnityEngine.UI.Text>().font.name.Contains("JetBrains"))throw new Exception("English technical typography was not restored");
                if(app.GetComponent<UnityEngine.UI.Text>().text!="Settings"||AuthoredNarrationCatalogue.Current.Get("tour.welcome").Language!="en")throw new Exception("English preference did not restore UI and voice");
            }finally{
                UnityEngine.Object.DestroyImmediate(app);UnityEngine.Object.DestroyImmediate(source);
                UiLocalization.SetPreference(previous);if(saved)PlayerPrefs.SetInt("rerunxr.language",raw);else PlayerPrefs.DeleteKey("rerunxr.language");PlayerPrefs.Save();
            }
            var output=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"ui-audit");Directory.CreateDirectory(output);
            VerifyOverlayGlyphs(output);
            File.WriteAllText(Path.Combine(output,"localization.json"),new JObject{["passed"]=true,["keys"]=en.Count,["chinese_glyphs"]=characters.Length,["speech_lines"]=AuthoredNarrationCatalogue.Current.Lines.Count(),["language"]=UiLocalization.SpeechLanguage,["hardware_verified"]=false}.ToString());
            Debug.Log("RERUN_XR_LOCALIZATION_PASS");
        }
    }
}
#endif
