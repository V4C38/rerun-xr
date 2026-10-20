using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace RerunXR.Presentation.Editor
{
    /// <summary>Checks the imported assets and packaged notices against the pinned provenance manifest.</summary>
    public static class PresentationAssetVerification
    {
        static string Hash(byte[] bytes){using var sha=SHA256.Create();return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
        static void Require(bool condition,string message){if(!condition)throw new InvalidOperationException("Presentation assets: "+message);}
        public static void VerifyRestoreViews(ReplayWorkspacePanels browser,uint activeView,uint inactiveView,uint sourceId)
        {
            browser.SetViewVisible(activeView,false);browser.SetViewVisible(inactiveView,false);browser.SetSourceVisible(sourceId,false);
            int changes=0;Action count=()=>changes++;browser.VisibilityChanged+=count;
            try {
                browser.RestoreViews();
                Require(changes==1&&browser.HiddenViewCount==0,"restore views must emit one subscription update");
                Require(browser.VisibleViews.Contains(activeView)&&!browser.VisibleViews.Contains(inactiveView),"restore views changed active tab membership");
                Require(!browser.SourceVisible(sourceId),"restore views reset independent source visibility");
            } finally {browser.VisibilityChanged-=count;browser.SetSourceVisible(sourceId,true);}
        }
        public static void Verify(RerunTheme theme)
        {
            var manifest=Resources.Load<TextAsset>("RerunXR/Provenance");Require(manifest!=null,"packaged manifest missing");
            var provenance=JObject.Parse(manifest.text);Require((string)provenance["rerun_revision"]=="da3164fcb09437b5b32375460a8626cd3f960ddd","unexpected upstream Rerun revision");
            Require(theme.BodyFont!=null&&theme.MonoFont!=null,"fonts must load without system fallback");
            foreach(var entry in ((JArray)provenance["fonts"]).OfType<JObject>()){
                var name=(string)entry["asset"];var font=name.StartsWith("Inter-",StringComparison.Ordinal)?theme.BodyFont:theme.MonoFont;
                var path=AssetDatabase.GetAssetPath(font);Require(!string.IsNullOrEmpty(path)&&Path.GetFileName(path)==name,"font role resolves to a different asset: "+name);
                Require(Hash(File.ReadAllBytes(path))==(string)entry["sha256"],"font hash mismatch: "+name);
                Require(font.dynamic&&font.material!=null,"dynamic font data missing: "+name);
            }
            var notices=(JArray)provenance["notices"];Require(notices!=null&&notices.Count==4,"four pinned notices required");
            foreach(var entry in notices.OfType<JObject>()){
                var resource=(string)entry["resource"];var notice=Resources.Load<TextAsset>(resource);
                Require(notice!=null&&Hash(notice.bytes)==(string)entry["sha256"],"packaged notice mismatch: "+resource);
            }
            foreach(var entry in ((JArray)provenance["icons"]).OfType<JObject>()){
                var name=(string)entry["asset"];var texture=Resources.Load<Texture2D>("RerunXR/Icons/"+name);
                Require(texture!=null&&texture.width==56&&texture.height==56,"icon dimensions: "+name+" actual="+(texture==null?"missing":texture.width+"x"+texture.height)+" expected=56x56");
                Require(Hash(File.ReadAllBytes(AssetDatabase.GetAssetPath(texture)))==(string)entry["texture_sha256"],"icon hash mismatch: "+name);
                var source=Path.Combine(Application.dataPath,"RerunXRUnityClient/UI/Sources/Icons",Path.GetFileName((string)entry["source"]));
                Require(Hash(File.ReadAllBytes(source))==(string)entry["sha256"],"retained SVG differs from pinned source: "+name);
            }
            foreach(PanelIcon icon in Enum.GetValues(typeof(PanelIcon))){var sprite=theme.Icon(icon);Require(sprite!=null&&ReferenceEquals(sprite,theme.Icon(icon)),"icon allocation is not shared: "+icon);}
            Debug.Log("RERUN_XR_M3_ASSETS_PASS: pinned font/SVG/PNG hashes, four packaged notices, font role loads and shared icons");
        }
    }
}
