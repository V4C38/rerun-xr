#if UNITY_ANDROID && DEVELOPMENT_BUILD
using System;
using System.Collections;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UI;
using RerunXR.Presentation.Connectivity;
namespace RerunXR.Presentation
{
    // Explicit development intent, used to inspect the production UI on emulator.
    public sealed class UiReviewProbe:MonoBehaviour
    {
        public static bool Active;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Initialize()
        {
            using var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer");using var activity=player.GetStatic<AndroidJavaObject>("currentActivity");using var intent=activity.Call<AndroidJavaObject>("getIntent");
            if(intent.Call<bool>("getBooleanExtra","rerun_xr_ui_review",false))new GameObject("UI review").AddComponent<UiReviewProbe>();
        }
        IEnumerator Start()
        {
            Active=true;yield return new WaitForSecondsRealtime(3);
            var owner=FindFirstObjectByType<WorkspacePresenter>();var wizard=owner?.ConnectionWizard;if(wizard==null)yield break;
            var show=typeof(ConnectWizard).GetMethod("Show",BindingFlags.NonPublic|BindingFlags.Instance);
            var controlsField=typeof(ConnectWizard).GetField("controls",BindingFlags.NonPublic|BindingFlags.Instance);
            var report=new JArray();var output=Path.Combine(Application.persistentDataPath,"ui-review");Directory.CreateDirectory(output);
            foreach(var page in new[]{"home","connect","manual","pin-hosts","scan","local-library","opening","settings","recent-hosts","panels","resource-cache","recording-catalogue","recordings","compare"})
            {
                wizard.Reopen();typeof(ConnectWizard).GetField("input",BindingFlags.NonPublic|BindingFlags.Instance).SetValue(wizard,page=="relay"?"pin":"host");if(page=="opening")typeof(ConnectWizard).GetField("busy",BindingFlags.NonPublic|BindingFlags.Instance).SetValue(wizard,true);show.Invoke(wizard,new object[]{page=="opening"?"local-library":page});yield return null;yield return new WaitForEndOfFrame();
                ScreenCapture.CaptureScreenshot("ui-review/"+page+".png");
                var controls=new JArray();var list=(IEnumerable)controlsField.GetValue(wizard);
                foreach(var item in list)
                {
                    var type=item.GetType();var flags=BindingFlags.NonPublic|BindingFlags.Instance;var name=(string)type.GetField("Name",flags).GetValue(item);var rect=(Rect)type.GetField("Rect",flags).GetValue(item);var graphic=(Graphic)type.GetField("Background",flags).GetValue(item);var before=graphic.color;
                    var point=wizard.transform.TransformPoint(rect.center);var ray=new Ray(point-wizard.transform.forward*.3f,wizard.transform.forward);wizard.Pointer(ray,false,false);var after=graphic.color;
                    controls.Add(new JObject{["name"]=name,["rect"]=new JArray(rect.x,rect.y,rect.width,rect.height),["hover_changes_color"]=before!=after});
                }
                report.Add(new JObject{["page"]=page,["controls"]=controls});wizard.Release();
                yield return new WaitForSecondsRealtime(.2f);
            }
            show.Invoke(wizard,new object[]{"home"});File.WriteAllText(Path.Combine(output,"review.json"),report.ToString());Active=false;
            var request=Path.Combine(output,"request.json");
            while(true)
            {
                if(File.Exists(request))
                {
                    var raw=File.ReadAllText(request);File.Delete(request);
                    if(raw.Length<=4096)
                    {
                        var command=JObject.Parse(raw);Active=(bool?)command["hold"]??true;
                        if(command["page"]!=null){wizard.Reopen();var pageName=(string)command["page"];typeof(ConnectWizard).GetField("input",BindingFlags.NonPublic|BindingFlags.Instance).SetValue(wizard,pageName=="relay"?"pin":"host");if(pageName=="opening")typeof(ConnectWizard).GetField("busy",BindingFlags.NonPublic|BindingFlags.Instance).SetValue(wizard,true);show.Invoke(wizard,new object[]{pageName=="opening"?"local-library":pageName});}
                        if(command["control"]!=null&&wizard.TryControlRect((string)command["control"],out var rect))
                        {var point=wizard.transform.TransformPoint(rect.center);var ray=new Ray(point-wizard.transform.forward*.3f,wizard.transform.forward);bool click=(bool?)command["click"]??false;wizard.Pointer(ray,click,click);if(click)wizard.Pointer(ray,false,false);}
                        yield return null;yield return new WaitForEndOfFrame();
                        File.WriteAllText(Path.Combine(output,"response.json"),new JObject{["id"]=command["id"],["page"]=wizard.Page}.ToString());
                    }
                }
                yield return new WaitForSecondsRealtime(.1f);
            }
        }
    }
}
#endif
