using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using UnityEngine.UI;
using TMPro;
using Newtonsoft.Json.Linq;
using UnityEngine;
namespace RerunXR.Presentation
{
    public enum UiLanguagePreference { Headset, English, SimplifiedChinese }
    /// <summary>Explicit English source keys. Only app-authored copy calls Text; source data is never rewritten.</summary>
    public static class UiLocalization
    {
        const string PreferenceKey="rerunxr.language";
        static Dictionary<string,string> chinese;
        sealed class Origin {public string Source;public Func<string> Render;public Origin(string source,Func<string> render=null){Source=source;Render=render;}}
        sealed class FontOrigin {public Font Font;public FontOrigin(Font font){Font=font;}}
        static readonly ConditionalWeakTable<Text,FontOrigin> originalFonts=new ConditionalWeakTable<Text,FontOrigin>();
        public static void BindFont(Text label,Font original){originalFonts.Remove(label);originalFonts.Add(label,new FontOrigin(original));label.font=FontFor(original,label.text);}
        static readonly ConditionalWeakTable<string,Origin> origins=new ConditionalWeakTable<string,Origin>();
        static readonly ConcurrentDictionary<string,string> emittedEnglish=new ConcurrentDictionary<string,string>(),emittedChinese=new ConcurrentDictionary<string,string>();
        static volatile bool initialized;
        public static event Action Changed;
        public static UiLanguagePreference Preference {get;private set;}
        public static bool IsChinese {get;private set;}
        public static string SpeechLanguage {get{Ensure();return IsChinese?"zh":"en";}}
        public static string PreferenceCaption {get{Ensure();return Preference==UiLanguagePreference.Headset?Text("Headset language"):Preference==UiLanguagePreference.English?"English":"简体中文";}}
        public static bool ChineseLocale(string locale)=>!string.IsNullOrEmpty(locale)&&(locale.Equals("zh",StringComparison.OrdinalIgnoreCase)||locale.StartsWith("zh-",StringComparison.OrdinalIgnoreCase)||locale.StartsWith("zh_",StringComparison.OrdinalIgnoreCase));
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Initialize(){initialized=false;Ensure();var go=new GameObject("Language lifecycle");UnityEngine.Object.DontDestroyOnLoad(go);go.AddComponent<UiLanguageLifecycle>();}
        static void Ensure(){if(initialized)return;Preference=(UiLanguagePreference)Mathf.Clamp(PlayerPrefs.GetInt(PreferenceKey,(int)UiLanguagePreference.Headset),0,2);
#if UNITY_EDITOR
            if(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RERUN_XR_UI_LANGUAGE")))Preference=UiLanguagePreference.Headset;
#endif
            var asset=Resources.Load<TextAsset>("RerunXR/Localization/zh-Hans");if(asset==null)throw new InvalidOperationException("Chinese UI catalogue missing");
            chinese=JObject.Parse(asset.text).ToObject<Dictionary<string,string>>();initialized=true;
            Refresh();}
        public static void SetPreference(UiLanguagePreference value){Ensure();if(!Enum.IsDefined(typeof(UiLanguagePreference),value))throw new ArgumentOutOfRangeException(nameof(value));Preference=value;PlayerPrefs.SetInt(PreferenceKey,(int)value);PlayerPrefs.Save();Refresh();}
        public static void Refresh(){if(!initialized){Ensure();return;}bool next=Preference==UiLanguagePreference.SimplifiedChinese||Preference==UiLanguagePreference.Headset&&SystemChinese();if(next==IsChinese)return;IsChinese=next;RefreshVisibleCopy();Changed?.Invoke();}
        static bool SystemChinese(){
#if UNITY_EDITOR
            string forced=Environment.GetEnvironmentVariable("RERUN_XR_UI_LANGUAGE");if(!string.IsNullOrEmpty(forced))return ChineseLocale(forced);
#endif
#if UNITY_ANDROID && !UNITY_EDITOR
            try{using var resources=new AndroidJavaClass("android.content.res.Resources");using var system=resources.CallStatic<AndroidJavaObject>("getSystem");using var config=system.Call<AndroidJavaObject>("getConfiguration");using var locales=config.Call<AndroidJavaObject>("getLocales");using var locale=locales.Call<AndroidJavaObject>("get",0);return ChineseLocale(locale.Call<string>("toLanguageTag"));}catch(Exception){ }
#endif
            return Application.systemLanguage==SystemLanguage.Chinese||Application.systemLanguage==SystemLanguage.ChineseSimplified||Application.systemLanguage==SystemLanguage.ChineseTraditional;
        }
        public static string Text(string source){Ensure();if(string.IsNullOrEmpty(source))return source;
            bool useChinese=IsChinese;var emitted=useChinese?emittedChinese:emittedEnglish;
            return emitted.GetOrAdd(source,key=>{
                var value=useChinese&&chinese.TryGetValue(key,out var translated)?translated:key;
                var result=new string(value.ToCharArray());origins.Add(result,new Origin(key));return result;
            });
        }
        // Reference identity keeps arbitrary recorded text out of localization, even when its value matches UI copy.
        static void RefreshVisibleCopy(){
            foreach(var label in Resources.FindObjectsOfTypeAll<Text>())if(label.gameObject.scene.IsValid()){
                if(!string.IsNullOrEmpty(label.text)&&origins.TryGetValue(label.text,out var origin))label.text=origin.Render!=null?origin.Render():Text(origin.Source);
                var original=originalFonts.GetValue(label,item=>new FontOrigin(item.font!=null&&item.font.name.Contains("Noto")?Resources.Load<Font>("RerunXR/Fonts/Inter-Medium"):item.font));
                label.font=FontFor(original.Font,label.text);label.SetAllDirty();
            }
            foreach(var label in Resources.FindObjectsOfTypeAll<TMP_Text>())if(label.gameObject.scene.IsValid()&&!string.IsNullOrEmpty(label.text)&&origins.TryGetValue(label.text,out var origin)){label.text=origin.Render!=null?origin.Render():Text(origin.Source);label.ForceMeshUpdate();}
        }
        public static string Original(string value)=>value!=null&&origins.TryGetValue(value,out var origin)?origin.Source:value;
        public static string Relocalize(string value)=>value!=null&&origins.TryGetValue(value,out var origin)?origin.Render!=null?origin.Render():Text(origin.Source):value;
        public static string Format(string source,params object[] values){
            var args=(object[])values.Clone();var localized=new object[args.Length];var original=new object[args.Length];
            for(int i=0;i<args.Length;i++){localized[i]=args[i] is string text?Relocalize(text):args[i];original[i]=args[i] is string raw?Original(raw):args[i];}
            var result=new string(string.Format(CultureInfo.InvariantCulture,Text(source),localized).ToCharArray());if(result.Length==0)return result;
            origins.Add(result,new Origin(string.Format(CultureInfo.InvariantCulture,source,original),()=>Format(source,args)));return result;
        }
        public static Font FontFor(Font original,string text){Ensure();return IsChinese||HasChinese(text)?Resources.Load<Font>("RerunXR/Fonts/NotoSansCJKsc-Regular"):original!=null&&original.name.Contains("Noto")?Resources.Load<Font>("RerunXR/Fonts/Inter-Medium"):original;}
        static bool HasChinese(string text){if(text==null)return false;foreach(char c in text)if(c>=0x3400&&c<=0x9fff)return true;return false;}
    }
    public sealed class UiLanguageLifecycle:MonoBehaviour
    {
        void OnApplicationFocus(bool focused){if(focused)UiLocalization.Refresh();}
        void OnApplicationPause(bool paused){if(!paused)UiLocalization.Refresh();}
    }
}
