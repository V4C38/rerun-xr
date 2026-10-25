#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json;
using RerunXR.Client;
using RerunXR.Presentation;
using RerunXR.Presentation.Connectivity;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Spikes.Editor
{
    public static class PanelWindowVerification
    {
        sealed class MemoryStore:IWorkspacePreferenceStore
        {
            readonly Dictionary<string,string> values=new Dictionary<string,string>();
            public string Read(string key)=>values.TryGetValue(key,out var value)?value:null;
            public void Write(string key,string value)=>values[key]=value;
            public void Flush(){}
        }
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException("Panel windows: "+message);}
        static void Set(object owner,string name,object value)=>owner.GetType().GetProperty(name).GetSetMethod(true).Invoke(owner,new[]{value});
        static Ray At(Transform panel,Vector2 local)=>new Ray(panel.TransformPoint(new Vector3(local.x,local.y,-500)),panel.forward);
        static void Invoke(object owner,string method)=>owner.GetType().GetMethod(method,BindingFlags.Instance|BindingFlags.NonPublic).Invoke(owner,null);
        static void Refresh(PanelWindowController window)=>Invoke(window,"LateUpdate");
        static void VerifyFacing(PanelGrabAnchor anchor,MotionSystem driver,MotionSystem workspace,Camera camera,PanelWindowController window)
        {
            double now=Time.realtimeSinceStartupAsDouble;
            void Tick(){Invoke(anchor,"BeforeRender");driver.EvaluateAt(now+=.01);}
            void Settle(){for(int i=0;i<220;i++)Tick();}
            void HeadDirection(Vector3 direction){camera.transform.position=driver.targetPosition-direction.normalized*2;}
            driver.SetReducedMotion(true);anchor.ResetFacing();Tick();
            var initial=anchor.transform.rotation;
            var axis=Vector3.Cross(initial*Vector3.forward,Vector3.up).normalized;
            driver.SetReducedMotion(false);
            HeadDirection(Quaternion.AngleAxis(119.5f,axis)*(initial*Vector3.forward));Settle();
            Need(Quaternion.Angle(initial,anchor.transform.rotation)<.05f,"stationary panel followed head below 120 degrees");
            HeadDirection(Quaternion.AngleAxis(120.5f,axis)*(initial*Vector3.forward));Tick();
            var latched=driver.targetRotation;
            Need(Vector3.Angle(initial*Vector3.forward,latched*Vector3.forward)>120,"120-degree crossing did not latch a turn");
            Need(Quaternion.Angle(anchor.transform.rotation,latched)>1,"threshold turn snapped instead of smoothing");
            HeadDirection(Quaternion.AngleAxis(25,Vector3.up)*(latched*Vector3.forward));Tick();
            Need(Quaternion.Angle(driver.targetRotation,latched)<.05f,"latched turn chased the moving head");Settle();
            Need(Quaternion.Angle(anchor.transform.rotation,latched)<.1f,"latched turn failed to finish");
            var locked=anchor.transform.rotation;HeadDirection(Quaternion.AngleAxis(-35,Vector3.up)*(latched*Vector3.forward));Settle();
            Need(Quaternion.Angle(locked,anchor.transform.rotation)<.05f,"completed turn did not lock");
            workspace.manipulating=true;workspace.transform.position+=new Vector3(.25f,.1f,.2f);Tick();
            var dragFacing=driver.targetRotation;
            Need(Vector3.Distance(anchor.transform.position,driver.targetPosition)<.001f,"base drag position lagged behind direct manipulation");
            Need(Quaternion.Angle(locked,dragFacing)>1&&Quaternion.Angle(anchor.transform.rotation,dragFacing)>.1f,"base drag facing snapped or failed to retarget");
            camera.transform.position+=Vector3.right*.3f;Tick();
            Need(Quaternion.Angle(dragFacing,driver.targetRotation)>1,"base dragging failed to track a new head direction");
            workspace.manipulating=false;camera.transform.position+=Vector3.right*.1f;Tick();var released=driver.targetRotation;
            camera.transform.position+=Vector3.right*.1f;Settle();
            Need(Quaternion.Angle(driver.targetRotation,released)<.05f&&Quaternion.Angle(anchor.transform.rotation,released)<.1f,"release did not finish and lock its final turn");
            foreach(bool resize in new[]{false,true})
            {
                // Capture a panel while a facing turn still has angular velocity.
                HeadDirection(-anchor.transform.forward);Tick();
                var held=anchor.transform.rotation;var start=anchor.transform.position;var ray=new Ray(start-anchor.transform.forward,anchor.transform.forward);
                if(resize)anchor.BeginResize(ray,start-anchor.transform.right*.2f,start+anchor.transform.right*.2f);else anchor.BeginGrab(ray,1);
                HeadDirection(-(held*Vector3.forward));anchor.UpdateGrab(new Ray(ray.origin+anchor.transform.right*.03f,ray.direction));Tick();
                Need(Quaternion.Angle(anchor.transform.rotation,held)<.05f,"individual panel movement or resize changed facing");
                HeadDirection(held*Vector3.forward);anchor.EndGrab();Tick();
            }
            HeadDirection(Quaternion.AngleAxis(30,Vector3.up)*(anchor.transform.forward));window.Close();window.Open();Tick();
            var reopened=Quaternion.LookRotation(driver.targetPosition-camera.transform.position,Vector3.up);
            Need(Quaternion.Angle(driver.targetRotation,reopened)<.1f,"reopen retained the stale facing direction");Settle();
            HeadDirection(Quaternion.AngleAxis(-35,Vector3.up)*anchor.transform.forward);PanelMotion.ResetFacing(workspace);Tick();
            Need(Quaternion.Angle(driver.targetRotation,Quaternion.LookRotation(driver.targetPosition-camera.transform.position,Vector3.up))<.1f,"recenter did not establish fresh facing");Settle();
            driver.SetReducedMotion(true);HeadDirection(-anchor.transform.forward);Tick();
            Need(Quaternion.Angle(anchor.transform.rotation,driver.targetRotation)<.05f,"reduced motion animated the facing turn");
            Need(anchor.UniformScale>=.75f&&anchor.UniformScale<=3,"orientation changes corrupted saved scale");
            workspace.transform.position=Vector3.zero;camera.transform.position=new Vector3(0,1.65f,0);anchor.ReloadSavedOffset();anchor.ResetFacing();Tick();
        }
        public static void Run()
        {
            string output=Environment.GetEnvironmentVariable("RERUN_XR_WINDOW_OUTPUT")??Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"window-usability");Directory.CreateDirectory(output);
            using var isolated=UnityWorkspacePreferences.OverrideForVerification(new WorkspacePreferences(new MemoryStore()));
            var theme=ScriptableObject.CreateInstance<RerunTheme>();
            var root=new GameObject("Window proof workspace");var cameraObject=new GameObject("Window proof head");var tableObject=new GameObject("Window proof table",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));var wizardObject=new GameObject("Window proof menu",typeof(RectTransform));
            try
            {
                var camera=cameraObject.AddComponent<Camera>();cameraObject.tag="MainCamera";camera.enabled=false;camera.transform.position=new Vector3(0,1.65f,0);
                var workspace=root.AddComponent<MotionSystem>();workspace.enabled=false;workspace.theme=theme;workspace.requested=workspace.ContentReady=true;workspace.SetReducedMotion(true);workspace.Place(Vector3.zero,0);
                var presenter=root.AddComponent<WorkspacePresenter>();presenter.enabled=false;presenter.view=camera;presenter.theme=theme;presenter.motion=workspace;
                Set(presenter,"Ready",true);
                var table=tableObject.AddComponent<TablePanelRenderer>();table.Initialize(theme,TMP_Settings.defaultFontAsset);tableObject.GetComponent<CanvasGroup>().alpha=1;
                var driver=PanelMotion.Apply(table.transform,workspace,new Vector3(.45f,1.5f,1.1f),Quaternion.identity,.001f,true);driver.enabled=false;driver.SetReducedMotion(true);
                for(int i=0;i<100;i++)driver.EvaluateAt(i*.05);
                var anchor=table.GetComponent<PanelGrabAnchor>();Invoke(anchor,"OnEnable");typeof(PanelGrabAnchor).GetField("head",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(anchor,camera);anchor.SetPersistenceIdentity("window-proof","table");
                var window=table.GetComponent<PanelWindowController>();Invoke(window,"OnEnable");Refresh(window);
                var start=table.transform.position;var move=At(table.transform,window.MoveRect.center);
                Need(window.Hit(move,out var kind,out _)&&kind==PanelWindowController.Handle.Move,"bottom bar has no production hit");
                window.Pointer(move,true,true);Need(anchor.Grabbed,"bottom bar did not capture movement");
                var moved=new Ray(move.origin+new Vector3(.12f,.07f,.18f),move.direction);window.Pointer(moved,false,true);driver.EvaluateAt(7);
                Need(table.transform.position.z>start.z+.12f&&table.transform.position.x>start.x+.08f,"drag failed actual free 3D placement");
                window.Pointer(moved,false,false);Need(!anchor.Grabbed,"release retained panel grab");var placed=table.transform.position;
                anchor.SetArcOffset(Vector2.zero);anchor.ReloadSavedOffset();driver.EvaluateAt(7.1);Need(Vector3.Distance(placed,table.transform.position)<1e-4,"3D placement did not persist");
                foreach(bool left in new[]{false,true})
                {
                    Refresh(window);var chrome=table.GetComponent<RerunPanelChrome>();float sign=left?-1:1;
                    var pivot=table.transform.TransformPoint(new Vector3(-sign*chrome.PanelSize.x*.5f,chrome.PanelSize.y*.5f,0));
                    var corner=table.transform.TransformPoint(new Vector3(sign*chrome.PanelSize.x*.5f,-chrome.PanelSize.y*.5f,0));
                    var resize=At(table.transform,(left?window.LeftResizeRect:window.RightResizeRect).center);float scale=anchor.UniformScale;
                    window.Pointer(resize,true,true);var target=pivot+(corner-pivot)*1.2f;
                    var resizeMoved=new Ray(target-table.transform.forward*.5f,table.transform.forward);window.Pointer(resizeMoved,false,true);driver.EvaluateAt(left?9:8);
                    var fixedAfter=table.transform.TransformPoint(new Vector3(-sign*chrome.PanelSize.x*.5f,chrome.PanelSize.y*.5f,0));
                    Need(anchor.UniformScale>scale&&Vector3.Distance(pivot,fixedAfter)<.002f,"corner scaling lost opposite pivot");window.Pointer(resizeMoved,false,false);
                }
                float savedScale=anchor.UniformScale;var savedPosition=table.transform.position;
                anchor.SetArcOffset(Vector2.zero);anchor.ReloadSavedOffset();driver.EvaluateAt(9.1);
                Need(Mathf.Abs(savedScale-anchor.UniformScale)<1e-6f&&Vector3.Distance(savedPosition,table.transform.position)<.002f,"corner scale did not persist with 3D placement");
                int cameraActions=0;window.SetPrimaryAction("Camera",()=>cameraActions++,()=>true);Refresh(window);
                Need(window.PrimaryRect.width>=60&&!window.PrimaryRect.Overlaps(window.MinimizeRect)&&!window.PrimaryRect.Overlaps(window.CloseRect),"large camera action overlaps window controls");
                window.Pointer(At(table.transform,window.PrimaryRect.center),true,true);Need(cameraActions==1,"large camera action did not invoke callback");
                Refresh(window);window.Pointer(At(table.transform,window.MinimizeRect.center),true,true);Refresh(window);
                Need(window.Minimized&&!tableObject.GetComponent<Canvas>().enabled,"minimize did not hide content");
                Need(window.Hit(At(table.transform,window.RestoreRect.center),out kind,out _)&&kind==PanelWindowController.Handle.Restore,"collapsed strip cannot restore");
                window.Pointer(At(table.transform,window.RestoreRect.center),true,true);Need(!window.Minimized&&tableObject.GetComponent<Canvas>().enabled,"restore left content hidden");
                window.Close();Need(window.Closed&&!tableObject.GetComponent<Canvas>().enabled,"close retained visible content");window.Open();Need(!window.Closed&&tableObject.GetComponent<Canvas>().enabled,"registry reopen failed");
                VerifyFacing(anchor,driver,workspace,camera,window);
                driver.SetReducedMotion(true);camera.transform.position=new Vector3(0,1.65f,0);
                var tables=(Dictionary<uint,TablePanelRenderer>)typeof(WorkspacePresenter).GetField("tablePanels",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(presenter);tables.Add(0,table);
                var pointer=root.AddComponent<TimelinePointerInput>();pointer.enabled=false;pointer.presenter=presenter;
                var wizard=wizardObject.AddComponent<ConnectWizard>();wizard.Initialize(theme,(_,__)=>Task.CompletedTask);wizard.Place(camera.transform);wizard.transform.position=new Vector3(-.65f,1.6f,.9f);Set(presenter,"ConnectionWizard",wizard);
                var body=new Ray(table.transform.position-table.transform.forward*.4f,table.transform.forward);
                pointer.SubmitRay(body,false);pointer.SubmitRay(body,true);Need(wizard.Interactive&&table.Captured&&pointer.LastTargetKind==14,"open menu globally blocked another panel press");pointer.SubmitRay(body,false);
                Need(wizard.TryControlRect("local-library",out var library),"source branch missing");var menuRay=At(wizard.transform,library.center);
                pointer.SubmitRay(menuRay,true);Need(wizard.Page=="local-library"&&!table.Captured,"menu press leaked to data panel");pointer.SubmitRay(menuRay,false);
                File.WriteAllText(Path.Combine(output,"verification.json"),JsonConvert.SerializeObject(new{passed=true,bottom_bar_free_3d=true,both_corner_pivots=true,placement_scale_persisted=true,minimize_restore_close_reopen=true,stationary_facing_locked=true,threshold_degrees=120,threshold_turn_latched_and_smooth=true,base_drag_direct_position_smooth_rotation=true,release_settles_and_locks=true,individual_drag_resize_preserve_rotation=true,reopen_recenter_refresh_facing=true,reduced_motion_preserved=true,open_menu_allows_other_panel_press=true,menu_press_does_not_fall_through=true,hardware_verified=false},Formatting.Indented));
                Debug.Log("RERUN_XR_WINDOW_USABILITY_PASS free3D corner pivots persistence collapse nonmodal smooth facing");EditorApplication.Exit(0);
            }
            catch(Exception error){File.WriteAllText(Path.Combine(output,"verification.json"),JsonConvert.SerializeObject(new{passed=false,error=error.ToString(),hardware_verified=false},Formatting.Indented));Debug.LogException(error);EditorApplication.Exit(1);}
            finally{UnityEngine.Object.DestroyImmediate(wizardObject);UnityEngine.Object.DestroyImmediate(tableObject);UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(cameraObject);UnityEngine.Object.DestroyImmediate(theme);}
        }
    }
}
#endif
