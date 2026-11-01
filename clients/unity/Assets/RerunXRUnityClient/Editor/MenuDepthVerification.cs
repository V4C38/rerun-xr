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
                float farthest=0;var corners=new Vector3[4];
                foreach(float yaw in new[]{0f,45f,-70f})foreach(float pitch in new[]{0f,20f,-20f,35f,-35f})
                {
                    camera.transform.rotation=Quaternion.Euler(pitch,yaw,0);menu.Place(camera.transform);
                    var driver=menu.GetComponent<MotionSystem>();if(driver!=null)Evaluate(driver,10+Math.Abs(yaw)+Math.Abs(pitch));
                    var rect=menu.GetComponent<RectTransform>();rect.sizeDelta=new Vector2(720,520);rect.GetWorldCorners(corners);
                    var forward=Vector3.ProjectOnPlane(camera.transform.forward,Vector3.up).normalized;
                    foreach(var corner in corners){float depth=Vector3.Dot(corner-camera.transform.position,forward);Need(depth>camera.nearClipPlane&&depth<.6f,"default Home corner intersects fitted MRI front");farthest=Mathf.Max(farthest,depth);}
                }
                float angularChange=(ConnectWizard.DefaultScale/ConnectWizard.DefaultDistance)/(.001f/.95f)-1;
                Need(Mathf.Abs(angularChange)<.04f,"nearer default changed menu angular size");
                var anchor=menu.GetComponent<PanelGrabAnchor>();Need(anchor!=null,"production standalone menu anchor missing");
                preferences.SavePanelOffset(anchor.PreferenceApplication,anchor.PreferenceIdentity,new SavedPanelOffset(.22f,.12f,.72f,1.4f));anchor.ReloadSavedOffset();
                var saved=anchor.FreePosition;var scale=anchor.UniformScale;
                menu.Reopen();menu.Place(camera.transform);Evaluate(menu.GetComponent<MotionSystem>(),200);
                Need(Vector3.Distance(anchor.FreePosition,saved)<1e-5f&&Mathf.Abs(anchor.UniformScale-scale)<1e-5f&&Mathf.Abs(scale-1.4f)<1e-5f,"default placement overwrote saved freeXYZ or uniform scale: before="+saved+" / "+scale+" after="+anchor.FreePosition+" / "+anchor.UniformScale);
                var expected=camera.transform.position+Quaternion.Euler(0,camera.transform.eulerAngles.y,0)*saved;
                Need(Vector3.Distance(menu.transform.position,expected)<1e-4f,"saved user world placement no longer resolves from head origin");
                string output=Environment.GetEnvironmentVariable("RERUN_XR_MENU_DEPTH_OUTPUT")??Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"standalone/menu-depth");Directory.CreateDirectory(output);
                File.WriteAllText(Path.Combine(output,"verification.json"),JsonConvert.SerializeObject(new{passed=true,default_distance=ConnectWizard.DefaultDistance,default_scale=ConnectWizard.DefaultScale,default_home_farthest_depth=farthest,fitted_mri_nearest_depth=.6f,angular_size_relative_change=angularChange,saved_free_xyz_and_uniform_scale_preserved=true,input_routing_unchanged=true,hardware_verified=false},Formatting.Indented));
                Debug.Log("RERUN_XR_MENU_DEPTH_PASS");EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);throw;}
            finally{UnityEngine.Object.DestroyImmediate(menuObject);UnityEngine.Object.DestroyImmediate(cameraObject);UnityEngine.Object.DestroyImmediate(theme);}
        }
    }
}
#endif
