#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json;
using RerunXR.Client.Packages;
using RerunXR.Presentation;
using RerunXR.Presentation.Connectivity;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Production navigation geometry and input, using declared example-card UI fixtures.</summary>
    public static class NavigationUsabilityVerification
    {
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException("Navigation usability: "+message);}
        public static void Run()
        {
            string output=Environment.GetEnvironmentVariable("RERUN_XR_NAVIGATION_OUTPUT")??Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")??throw new InvalidOperationException("External build output required"),"navigation-usability");
            Directory.CreateDirectory(output);var root=new GameObject("Navigation usability fixture",typeof(RectTransform));var cameraObject=new GameObject("Navigation usability head");
            var theme=ScriptableObject.CreateInstance<RerunTheme>();int previousToggle=PlayerPrefs.GetInt("rerunxr.show-example-content",1);bool hadToggle=PlayerPrefs.HasKey("rerunxr.show-example-content");
            try
            {
                PlayerPrefs.DeleteKey("rerunxr.show-example-content");
                var camera=cameraObject.AddComponent<Camera>();camera.enabled=false;camera.transform.position=new Vector3(0,1.65f,0);cameraObject.tag="MainCamera";
                var wizard=root.AddComponent<ConnectWizard>();wizard.Initialize(theme,(_,__)=>Task.CompletedTask);wizard.Place(camera.transform);
                Need(Resources.Load<Texture2D>("RerunXR/Brand/AppIcon")!=null&&Resources.Load<Texture2D>("RerunXR/Brand/MenuHero")!=null,"official branding is missing");
                Need(wizard.Page=="home"&&!wizard.TryControlRect("back",out _),"home exposes a redundant back route");
                Need(root.GetComponentsInChildren<RawImage>().Any(image=>image.texture!=null),"home hero is missing");
                int checkedControls=0;
                void Audit()
                {
                    var values=(IEnumerable)typeof(ConnectWizard).GetField("controls",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(wizard);var rects=new List<(string name,Rect rect)>();
                    foreach(var value in values){var type=value.GetType();string name=(string)type.GetField("Name",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(value);var rect=(Rect)type.GetField("Rect",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(value);Need(rect.width>=60&&rect.height>=60,"small control "+wizard.Page+":"+name);rects.Add((name,rect));checkedControls++;}
                    for(int i=0;i<rects.Count;i++)for(int j=i+1;j<rects.Count;j++)Need(!rects[i].rect.Overlaps(rects[j].rect),"overlapping controls "+wizard.Page+":"+rects[i].name+" / "+rects[j].name);
                    Need(rects.Count(v=>v.name=="back")== (wizard.Page=="home"?0:1),"page lacks a single Back control");
                }
                void Click(string name)
                {
                    Need(wizard.TryControlRect(name,out var rect),"missing control "+name);var point=wizard.transform.TransformPoint(rect.center);var ray=new Ray(point-wizard.transform.forward*.4f,wizard.transform.forward);
                    Need(wizard.RaycastDistance(ray,out var distance)&&distance>0,"visible control has no ray hit");Need(wizard.Pointer(ray,true,true),"production control press missed");wizard.Pointer(ray,false,false);wizard.Release();
                }
                Audit();Click("connect-rerun");Audit();Click("manual");Audit();Click("key-1");Click("pin-field");Click("key-2");
                Click("back");Need(wizard.Page=="connect","Back skipped the connection page");Click("back");Need(wizard.Page=="home","Back did not return home");
                Click("preferences");Audit();Click("resource-cache");Audit();Click("back");Need(wizard.Page=="settings","resource cache Back lost its parent");Click("back");
                var examples=new List<BundledRecordingInfo>();
                foreach(var name in SixRecordingProof.Ids)
                {
                    var example=new BundledRecordingInfo();void Set(string property,object value)=>typeof(BundledRecordingInfo).GetProperty(property).SetValue(example,value);
                    Set("Id",name);Set("DisplayOrder",examples.Count);Set("Title",name);Set("Description","Declared navigation fixture");Set("ThumbnailResource","RerunXR/Brand/AppIcon");Set("DurationSeconds",30d);Set("Preview",true);examples.Add(example);
                }
                string opened=null;wizard.ConfigureLocalLibrary(()=>Array.Empty<InstalledRecording>(),(_,__)=>Task.CompletedTask,(_,__)=>Task.CompletedTask);
                wizard.ConfigureBundledExamples(()=>examples,(recording,_)=>{opened=recording.Id;wizard.CloseMenu();return Task.CompletedTask;});
                Click("local-library");Audit();Need(wizard.ShowExampleContent&&wizard.TryControlRect("example-open-go2-moving",out _),"default example content is not populated");
                Click("local-next");Audit();Need(wizard.TryControlRect("example-open-pandaset",out _),"example pagination lost the third entry");
                Click("show-examples");Need(!wizard.ShowExampleContent&&!wizard.TryControlRect("example-open-pandaset",out _),"toggle did not hide examples");
                Click("show-examples");Need(wizard.ShowExampleContent&&wizard.TryControlRect("example-open-go2-moving",out _),"toggle did not restore examples");
                var outside=new Ray(wizard.transform.TransformPoint(new Vector3(1000,0,-400)),wizard.transform.forward);Need(!wizard.RaycastDistance(outside,out _)&&!wizard.Pointer(outside,true,true)&&!wizard.Captured,"menu captured a ray outside its own surface");
                Click("example-open-go2-moving");Need(opened=="go2-moving"&&!wizard.Interactive,"example selection did not open/dismiss through callback");
                wizard.Reopen();Need(wizard.Page=="home"&&wizard.Interactive,"closed menu did not reopen at home");
                var menuRoot=new GameObject("Screen-edge menu fixture",typeof(RectTransform));var navigation=menuRoot.AddComponent<AppNavigationPanel>();int opens=0,closes=0;bool expanded=false;
                navigation.Initialize(theme,camera,()=>expanded,()=>{opens++;expanded=true;},()=>{closes++;expanded=false;});
                Need(navigation.ScreenHud&&navigation.Interactive,"Editor has no screen-edge menu fallback");var menuRay=new Ray(navigation.transform.position-navigation.transform.forward*.3f,navigation.transform.forward);
                camera.transform.position+=Vector3.right*.5f;camera.transform.rotation=Quaternion.Euler(0,25,0);navigation.SendMessage("PlaceHud");
                var viewport=camera.WorldToViewportPoint(navigation.transform.position);Need(Mathf.Abs(viewport.x-.28f)<.001f&&Mathf.Abs(viewport.y-.72f)<.001f,"menu failed to follow camera viewport");
                foreach(var graphic in menuRoot.GetComponentsInChildren<Graphic>().Where(g=>g.transform.IsChildOf(menuRoot.transform.GetChild(0))))Need(graphic.material.renderQueue==5000,"recovery button is occluded by scene queue");
                menuRay=new Ray(navigation.transform.position-navigation.transform.forward*.3f,navigation.transform.forward);
                Need(navigation.Pointer(menuRay,true,true)&&opens==1,"screen-edge menu did not open");navigation.Pointer(menuRay,false,false);Need(navigation.Pointer(menuRay,true,true)&&closes==1,"screen-edge menu did not dismiss");UnityEngine.Object.DestroyImmediate(menuRoot);
                File.WriteAllText(Path.Combine(output,"verification.json"),JsonConvert.SerializeObject(new{result="passed",checked_controls=checkedControls,single_back_stack=true,minimum_target=60,nonoverlap=true,official_branding=true,default_examples=true,example_card_ui_fixtures=6,examples_toggle=true,outside_menu_does_not_capture=true,screen_edge_open_close=true,actual_recording_content_verified=false,hardware_verified=false},Formatting.Indented));
                Debug.Log("RERUN_XR_NAVIGATION_USABILITY_PASS");EditorApplication.Exit(0);
            }
            catch(Exception error){File.WriteAllText(Path.Combine(output,"verification.json"),JsonConvert.SerializeObject(new{result="failed",error=error.ToString(),hardware_verified=false},Formatting.Indented));Debug.LogException(error);EditorApplication.Exit(1);}
            finally
            {
                if(hadToggle)PlayerPrefs.SetInt("rerunxr.show-example-content",previousToggle);else PlayerPrefs.DeleteKey("rerunxr.show-example-content");PlayerPrefs.Save();
                UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(cameraObject);UnityEngine.Object.DestroyImmediate(theme);
            }
        }
    }
}
#endif
