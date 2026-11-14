#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json;
using RerunXR.Client;
using RerunXR.Presentation;
using RerunXR.Presentation.Connectivity;
using UnityEditor;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Default Home stays ahead of the fitted MRI; saved free placement and scale remain user-owned.</summary>
    public static class MenuDepthVerification
    {
        sealed class MemoryStore:IWorkspacePreferenceStore
        {
            readonly Dictionary<string,string> values=new Dictionary<string,string>();
            public string Read(string key)=>values.TryGetValue(key,out var value)?value:null;
            public void Write(string key,string value)=>values[key]=value;
            public void Flush(){}
        }
        static void Need(bool value,string reason){if(!value)throw new InvalidOperationException("Menu depth: "+reason);}
        static void Evaluate(MotionSystem motion,double start){motion.enabled=false;motion.SetReducedMotion(true);for(int i=0;i<80;i++)motion.EvaluateAt(start+i*.05);}
        public static void Run()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,UnityEditor.SceneManagement.NewSceneMode.Single);
            var preferences=new WorkspacePreferences(new MemoryStore());using var isolated=UnityWorkspacePreferences.OverrideForVerification(preferences);
            var theme=ScriptableObject.CreateInstance<RerunTheme>();var cameraObject=new GameObject("Menu depth head",typeof(Camera));var menuObject=new GameObject("Menu depth Home",typeof(RectTransform));
            try
            {
                var camera=cameraObject.GetComponent<Camera>();camera.enabled=false;cameraObject.tag="MainCamera";camera.transform.position=new Vector3(0,1.3f,0);
                var menu=menuObject.AddComponent<ConnectWizard>();menu.Initialize(theme,(_,__)=>Task.CompletedTask);
                var anchor=menu.GetComponent<PanelGrabAnchor>();Need(anchor!=null,"standalone root anchor missing");
                var show=typeof(ConnectWizard).GetMethod("Show",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
                int placements=0;
                foreach(var position in new[]{new Vector3(0,1.3f,0),new Vector3(3,1.65f,-2)})foreach(float yaw in new[]{0f,45f,-70f})foreach(float pitch in new[]{0f,60f,-60f}){
                    camera.transform.SetPositionAndRotation(position,Quaternion.Euler(pitch,yaw,0));
                    preferences.SavePanelOffset(anchor.PreferenceApplication,anchor.PreferenceIdentity,new SavedPanelOffset(0,0,0,1.4f));anchor.ReloadSavedOffset();
                    menu.Reopen();menu.Place(camera.transform);var forward=Vector3.ProjectOnPlane(camera.transform.forward,Vector3.up).normalized;var expected=position+forward*ConnectWizard.DefaultDistance-Vector3.up*.12f;
                    Need(Vector3.Distance(menu.transform.position,expected)<.0001f,"menu did not snap in front on reopen");
                    foreach(string page in new[]{"manual","settings","home"}){show.Invoke(menu,new object[]{page});Need(menu.GetComponent<PanelGrabAnchor>()==anchor,"page change replaced menu anchor");Need(Vector3.Distance(menu.GetComponent<MotionSystem>().targetPosition,expected)<.0001f,"page resizing changed menu pose");}
                    Evaluate(menu.GetComponent<MotionSystem>(),100+placements*10);Need(Vector3.Distance(menu.transform.position,expected)<.0001f,"before-render motion pulled the menu back inside the head");placements++;
                }
                var driver=menu.GetComponent<MotionSystem>();var placed=driver.targetPosition;
                anchor.BeginGrab(menu.transform.position);anchor.EndGrab();camera.transform.position+=Vector3.right*.03f;
                menu.Reopen();menu.Place(camera.transform);Need(Vector3.Distance(driver.targetPosition,placed)<.0001f,"reopening discarded a manual grab");
                anchor.PinToDefault();anchor.SendMessage("BeforeRender");var expectedFollow=camera.transform.position+Vector3.ProjectOnPlane(camera.transform.forward,Vector3.up).normalized*ConnectWizard.DefaultDistance-Vector3.up*.12f;
                Need(Vector3.Distance(driver.targetPosition,expectedFollow)<.0001f,"Pin did not restore continuous following");
                camera.transform.rotation=Quaternion.Euler(0,camera.transform.eulerAngles.y+5,0);anchor.SendMessage("BeforeRender");expectedFollow=camera.transform.position+Vector3.ProjectOnPlane(camera.transform.forward,Vector3.up).normalized*ConnectWizard.DefaultDistance-Vector3.up*.12f;
                Need(Vector3.Distance(driver.targetPosition,expectedFollow)<.0001f,"small head turns still have a follow deadzone");
                var navigationObject=new GameObject("Menu HUD admission proof");
                try{
                    bool expanded=true;var navigation=navigationObject.AddComponent<AppNavigationPanel>();navigation.Initialize(theme,camera,()=>expanded,()=>{},()=>{});navigation.SendMessage("PlaceHud");
                    Need(!navigation.Interactive&&!navigationObject.transform.Find("Screen menu").GetComponent<Canvas>().enabled,"screen HUD remained beside expanded main menu");
                    expanded=false;navigation.SendMessage("PlaceHud");Need(navigation.Interactive,"screen recovery HUD did not return after closing menu");
                }finally{UnityEngine.Object.DestroyImmediate(navigationObject);}
                string output=Environment.GetEnvironmentVariable("RERUN_XR_MENU_DEPTH_OUTPUT")??Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"standalone/menu-depth");Directory.CreateDirectory(output);
                File.WriteAllText(Path.Combine(output,"verification.json"),JsonConvert.SerializeObject(new{passed=true,placements,default_distance=ConnectWizard.DefaultDistance,translated_head_poses=true,stable_anchor_across_pages=true,expanded_menu_hides_screen_hud=true,stale_saved_placement_ignored_on_reopen=true,hardware_verified=false},Formatting.Indented));
                Debug.Log("RERUN_XR_MENU_DEPTH_PASS");EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);throw;}
            finally{UnityEngine.Object.DestroyImmediate(menuObject);UnityEngine.Object.DestroyImmediate(cameraObject);UnityEngine.Object.DestroyImmediate(theme);}
        }
    }
}
#endif
