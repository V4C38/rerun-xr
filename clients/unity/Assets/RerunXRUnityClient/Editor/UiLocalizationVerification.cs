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
        public static void Prepare(){
            // Existing-APK qualification inspects shipped font assets without rebuilding them.
            // Run still checks their complete glyph corpus and serialized fallback rendering.
            if(Environment.GetEnvironmentVariable("RERUN_XR_VERIFY_EXISTING_APK")=="1")return;
            var path=RerunXR.Presentation.Editor.RecordedPanelFontAssets.CjkPath;var prior=AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(path);
            var identity=AssetDatabase.AssetPathToGUID(path);var existing=prior?.characterTable?.Select(character=>character.unicode).ToArray()??Array.Empty<uint>();
            RerunXR.Presentation.Editor.RecordedPanelFontAssets.Ensure();
            var prepared=AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(path);
            if(!string.IsNullOrEmpty(identity)&&identity!=AssetDatabase.AssetPathToGUID(path)||existing.Any(scalar=>!prepared.HasCharacter((int)scalar)))throw new Exception("CJK preparation replaced the existing font or lost retained glyphs");
            AssetDatabase.SaveAssets();
        }
        static string GlyphCorpus(bool chinese,System.Collections.Generic.IEnumerable<string> english){
            if(chinese)return RerunXR.Presentation.Editor.RecordedPanelFontAssets.CjkPrewarmCorpus();
            return string.Concat(Enumerable.Range(32,95).Select(value=>char.ConvertFromUtf32(value)))+string.Concat(english)+string.Concat(AuthoredNarrationCatalogue.Current.Lines.Where(line=>line.Language=="en").Select(line=>line.Text));
        }
        static void VerifyOverlayGlyphs(string output,bool chinese){
            var root=new GameObject("Mixed-script overlay",typeof(RectTransform),typeof(Canvas));root.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;root.transform.position=Vector3.forward;root.transform.localScale=Vector3.one*.001f;
            var cameraObject=new GameObject("Overlay glyph camera",typeof(Camera));var camera=cameraObject.GetComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.orthographicSize=.14f;camera.aspect=2;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;camera.cullingMask=1<<29;
            var target=new RenderTexture(1024,512,24);camera.targetTexture=target;target.Create();var pixels=new Texture2D(1024,512,TextureFormat.RGB24,false);
            try{
                var node=new GameObject("Narration glyphs",typeof(RectTransform),typeof(CanvasRenderer),typeof(TextMeshProUGUI));node.transform.SetParent(root.transform,false);var text=node.GetComponent<TextMeshProUGUI>();text.font=Resources.Load<TMP_FontAsset>("RerunXR/Fonts/Inter-Medium-SDF");text.text=chinese?"Rerun XR 让物理 AI 数据生动呈现。":"Rerun XR brings physical AI data to life.";text.fontSize=36;text.color=new Color(.71f,.55f,1);text.alignment=TextAlignmentOptions.Center;text.rectTransform.sizeDelta=new Vector2(520,200);
                text.ForceMeshUpdate();MenuOverlay.Apply(root.transform);text.ForceMeshUpdate();MenuOverlay.Apply(root.transform);
                var fallback=root.GetComponentsInChildren<TMP_SubMeshUI>();if(chinese&&fallback.Length==0)throw new Exception("Mixed-script test has no CJK fallback mesh");
                if(text.textInfo.characterCount==0||text.textInfo.meshInfo.All(mesh=>mesh.vertexCount==0))throw new Exception("Selected-language overlay produced no glyph geometry");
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
            bool chinese=UiLocalization.ChineseLocale(Environment.GetEnvironmentVariable("RERUN_XR_UI_LANGUAGE")??"en");
            var font=Resources.Load<TMP_FontAsset>(chinese?"RerunXR/Fonts/NotoSansCJKsc-SDF":"RerunXR/Fonts/Inter-Medium-SDF");
            if(font==null)throw new Exception("Selected-language packaged font is missing");
            var corpus=GlyphCorpus(chinese,en.Properties().Select(property=>(string)property.Value));var scalars=new System.Collections.Generic.List<int>();
            for(int index=0;index<corpus.Length;index++){int scalar=char.ConvertToUtf32(corpus,index);if(scalar>=32&&scalar!=127)scalars.Add(scalar);if(scalar>0xffff)index++;}
            var characters=scalars.Where(c=>c>=0x3400&&c<=0x9fff).ToArray();
            foreach(int scalar in scalars)if(!font.HasCharacters(char.ConvertFromUtf32(scalar),out uint[] missing,true,false))throw new Exception("Selected-language packaged app glyph missing before qualification: U+"+scalar.ToString("X"));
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
                app.GetComponent<UnityEngine.UI.Text>().text=UiLocalization.Text("Settings");
                source.GetComponent<UnityEngine.UI.Text>().text=new string("Settings".ToCharArray());
                System.Threading.Tasks.Parallel.For(0,2048,index=>{if(UiLocalization.Text("Checking recording")!="Checking recording")throw new Exception("Worker progress localization changed language");});
                UiLocalization.BindFont(app.GetComponent<UnityEngine.UI.Text>(),Resources.Load<Font>("RerunXR/Fonts/JetBrainsMono-Regular"));
                if(chinese){
                    UiLocalization.SetPreference(UiLanguagePreference.SimplifiedChinese);
                    if(app.GetComponent<UnityEngine.UI.Text>().text!="设置"||source.GetComponent<UnityEngine.UI.Text>().text!="Settings")throw new Exception("Language refresh changed source data or missed UI copy");
                    if(!app.GetComponent<UnityEngine.UI.Text>().font.name.Contains("Noto"))throw new Exception("Chinese font not applied after language change");
                    if(AuthoredNarrationCatalogue.Current.Get("tour.welcome").Language!="zh")throw new Exception("Chinese preference did not select Mandarin PCM");
                }
                UiLocalization.SetPreference(UiLanguagePreference.English);
                if(!app.GetComponent<UnityEngine.UI.Text>().font.name.Contains("JetBrains"))throw new Exception("English technical typography was not restored");
                if(app.GetComponent<UnityEngine.UI.Text>().text!="Settings"||AuthoredNarrationCatalogue.Current.Get("tour.welcome").Language!="en")throw new Exception("English preference did not restore UI and voice");
            }finally{
                UnityEngine.Object.DestroyImmediate(app);UnityEngine.Object.DestroyImmediate(source);
                UiLocalization.SetPreference(previous);if(saved)PlayerPrefs.SetInt("rerunxr.language",raw);else PlayerPrefs.DeleteKey("rerunxr.language");PlayerPrefs.Save();
            }
            var output=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"ui-audit");Directory.CreateDirectory(output);
            VerifyOverlayGlyphs(output,chinese);
            File.WriteAllText(Path.Combine(output,"localization.json"),new JObject{["passed"]=true,["keys"]=en.Count,["chinese_glyphs"]=characters.Length,["chinese_runtime_qualification"]=chinese,["prewarmed_app_scalars"]=scalars.Count,["speech_lines"]=AuthoredNarrationCatalogue.Current.Lines.Count(),["language"]=UiLocalization.SpeechLanguage,["hardware_verified"]=false}.ToString());
            Debug.Log("RERUN_XR_LOCALIZATION_PASS");
        }
    }
}
#endif
