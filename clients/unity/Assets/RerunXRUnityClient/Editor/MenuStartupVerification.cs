#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Production Home without a source, including the view exposed by walking behind the initial head.</summary>
    [InitializeOnLoad]
    public static class MenuStartupVerification
    {
        const string Active="rerunxr.menu.startup.active",Deadline="rerunxr.menu.startup.deadline";
        static PreferenceVerificationScope preferences;
        static int stage,afterFrame;
        static bool originalReady;
        static string Output=>Environment.GetEnvironmentVariable("RERUN_XR_MENU_STARTUP_OUTPUT")??Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"menu-startup");
        static bool Legacy=>Environment.GetEnvironmentVariable("RERUN_XR_MENU_STARTUP_EXPECT_LEGACY")=="1";
        static MenuStartupVerification(){if(SessionState.GetBool(Active,false))Install();EditorApplication.update+=Update;}
        static void Install(){if(preferences==null)preferences=new PreferenceVerificationScope();}
        static void Need(bool value,string reason){if(!value)throw new InvalidOperationException("Menu startup: "+reason);}
        static void Invoke(object owner,string name)=>owner.GetType().GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic).Invoke(owner,null);
        public static void Run()
        {
            Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),"{\"result\":\"running\"}");
            Environment.SetEnvironmentVariable("RERUN_XR_TOKEN",null);Environment.SetEnvironmentVariable("RERUN_XR_CONNECT_CODE",null);
            EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();p.token="";p.endpoint="ws://127.0.0.1:1/ws";
            SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(3).Ticks.ToString());Install();EditorApplication.isPlaying=true;
        }
        static bool Visible(Graphic graphic)
        {
            if(!graphic.gameObject.scene.IsValid()||!graphic.isActiveAndEnabled||graphic.color.a<.001f||graphic.canvas==null||!graphic.canvas.isActiveAndEnabled||!graphic.canvas.rootCanvas.isActiveAndEnabled)return false;
            return !graphic.GetComponentsInParent<CanvasGroup>().Any(group=>group.alpha<.001f);
        }
        static float WorldSpan(Graphic graphic)
        {
            var corners=new Vector3[4];graphic.rectTransform.GetWorldCorners(corners);return Mathf.Max(Vector3.Distance(corners[0],corners[1]),Vector3.Distance(corners[1],corners[2]));
        }
        static string HierarchyPath(Transform value)=>value.parent==null?value.name:HierarchyPath(value.parent)+"/"+value.name;
        static JArray Oversized()
        {
            return new JArray(Resources.FindObjectsOfTypeAll<Graphic>().Where(Visible).Where(graphic=>WorldSpan(graphic)>2).Select(graphic=>new JObject{["path"]=HierarchyPath(graphic.transform),["world_span_metres"]=WorldSpan(graphic),["sprite"]=(graphic as Image)?.sprite?.name,["canvas"]=graphic.canvas.name}));
        }
        static void LegacyLifecycle(WorkspacePresenter p)
        {
            var obj=new GameObject("Explicit legacy wrist lifecycle");
            try
            {
                var legacy=obj.AddComponent<WristTogglePresentation>();legacy.Configure(p.theme);
                var canvas=obj.GetComponentInChildren<Canvas>();var group=canvas.GetComponent<CanvasGroup>();
                Need(!canvas.enabled&&group.alpha==0,"legacy Configure exposed its canvas before tracking");
                var rect=canvas.GetComponent<RectTransform>();var corners=new Vector3[4];rect.GetWorldCorners(corners);
                Need(Mathf.Abs(Vector3.Distance(corners[0],corners[1])-p.theme.wristDiameter)<1e-6f,"legacy canvas initialized at world scale");
                foreach(var driver in obj.GetComponentsInChildren<MotionSystem>()){driver.SetReducedMotion(true);driver.EvaluateAt(Time.realtimeSinceStartupAsDouble+.1);}
                rect.GetWorldCorners(corners);Need(Mathf.Abs(Vector3.Distance(corners[0],corners[1])-p.theme.wristDiameter)<1e-6f,"legacy motion restored unit world scale");
                canvas.enabled=true;group.alpha=1;legacy.enabled=false;Need(!canvas.enabled&&group.alpha==0,"disabled legacy component left its canvas visible");
                legacy.enabled=true;canvas.enabled=true;group.alpha=1;legacy.ResetTracking();Need(!canvas.enabled&&group.alpha==0,"tracking reset left a legacy canvas visible");
                canvas.enabled=true;group.alpha=1;
                Need(!legacy.UpdateTracking(null,default,default,p.view,true,false,true),"untracked legacy wrist unexpectedly pressed");
                Need(!canvas.enabled&&group.alpha==0,"tracking loss reopened the legacy canvas");
            }
            finally{UnityEngine.Object.DestroyImmediate(obj);}
        }
        static void CurrentMenu(WorkspacePresenter p)
        {
            var menu=p.NavigationMenu;Need(menu!=null&&menu.isActiveAndEnabled&&menu.ScreenHud&&menu.Interactive,"viewport Menu lost its production surface");
            var hud=menu.transform.Find("Screen menu");var left=menu.transform.Find("Left palm menu");var right=menu.transform.Find("Right palm menu");
            Need(hud!=null&&hud.GetComponent<Canvas>().enabled&&left!=null&&right!=null,"independent viewport/either-palm menu surfaces missing");
            Need(Mathf.Abs(hud.localScale.x-.001f)<1e-7f&&Mathf.Abs(left.localScale.x-.001f)<1e-7f&&Mathf.Abs(right.localScale.x-.001f)<1e-7f,"current Menu/palm scales changed");
            Need(!menu.LeftPalmVisible&&!menu.RightPalmVisible&&!left.GetComponent<Canvas>().enabled&&!right.GetComponent<Canvas>().enabled,"untracked palm menu remained visible");
            // Both existing palm surfaces still use their own production visibility gate.
            var gate=typeof(AppNavigationPanel).GetMethod("UpdatePalm",BindingFlags.Instance|BindingFlags.NonPublic);Need(gate!=null,"either-palm update route missing");
            var center=hud.position;var ray=new Ray(center-hud.forward*.15f,hud.forward);
            menu.Pointer(ray,true,true);menu.Pointer(ray,false,false);Need(!p.ConnectionWizard.Interactive,"viewport Menu failed to close Home");
            menu.Pointer(ray,true,true);menu.Pointer(ray,false,false);Need(p.ConnectionWizard.Interactive,"viewport Menu failed to reopen Home");
        }
        static void Update()
        {
            if(!SessionState.GetBool(Active,false))return;
            try
            {
                Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0")),"deadline at stage "+stage);if(!EditorApplication.isPlaying)return;
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p?.ConnectionWizard==null||p.NavigationMenu==null)return;
                if(stage==0)
                {
                    Need(p.Session==null&&!p.Ready&&p.ConnectionWizard.Page=="home","startup unexpectedly opened a recording");originalReady=p.Ready;
                    foreach(var behaviour in p.view.GetComponents<Behaviour>())if(behaviour.GetType().Name.Contains("TrackedPoseDriver"))behaviour.enabled=false;
                    p.view.transform.SetPositionAndRotation(new Vector3(0,1.3f,-2),Quaternion.identity);p.view.clearFlags=CameraClearFlags.SolidColor;p.view.backgroundColor=new Color(.12f,.19f,.23f,1);p.view.fieldOfView=90;
                    afterFrame=Time.frameCount+15;stage=1;return;
                }
                if(Time.frameCount<afterFrame)return;
                Canvas.ForceUpdateCanvases();var oversized=Oversized();var wrists=UnityEngine.Object.FindObjectsByType<WristTogglePresentation>(FindObjectsSortMode.None);
                Go2ReplayVerification.Capture(p,System.IO.Path.Combine(Output,"home-behind-origin.png"));
                if(Legacy)Need(wrists.Length==1&&oversized.OfType<JObject>().Any(value=>value["path"].Value<string>().Contains("Wrist viewport")),"legacy giant wrist icon was not reproduced");
                else{Need(wrists.Length==0&&p.Manipulator.wrist==null,"startup still constructs obsolete wrist toggle");Need(oversized.Count==0,"startup has oversized visible UI geometry: "+oversized);CurrentMenu(p);LegacyLifecycle(p);}
                Need(p.Session==null&&p.Ready==originalReady,"Menu verification opened or replaced a source");
                var report=new JObject{["result"]="passed",["mode"]=Legacy?"legacy_icon_plane_reproduced":"fixed_home_verified",["camera_position"]=new JArray(p.view.transform.position.x,p.view.transform.position.y,p.view.transform.position.z),["recording_opened"]=false,["startup_legacy_wrist_components"]=wrists.Length,["oversized_visible_graphics"]=oversized,["current_viewport_menu_preserved"]=!Legacy,["independent_palm_surfaces_preserved"]=!Legacy,["legacy_configure_hidden_and_scaled"]=!Legacy,["legacy_disable_reset_tracking_loss_hidden"]=!Legacy,["hardware_verified"]=false};
                File.WriteAllText(System.IO.Path.Combine(Output,"verification.json"),report.ToString(Formatting.Indented));SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_MENU_STARTUP_PASS "+report["mode"]);EditorApplication.Exit(0);
            }
            catch(Exception error){SessionState.SetBool(Active,false);File.WriteAllText(System.IO.Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="failed",stage,error=error.ToString(),hardware_verified=false},Formatting.Indented));Debug.LogException(error);EditorApplication.Exit(1);}
        }
    }
}
#endif
