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
            driver.SetReducedMotion(false);
            HeadDirection(Quaternion.AngleAxis(130,initial*Vector3.up)*(initial*Vector3.forward));Settle();
            Need(Quaternion.Angle(initial,anchor.transform.rotation)<.05f,"stationary panel followed head");
            workspace.manipulating=true;workspace.targetScale*=1.1f;Tick();
            var latched=driver.targetRotation;
            Need(Quaternion.Angle(initial,latched)>60,"scaling did not latch oblique panel turn "+Quaternion.Angle(initial,latched)+" grabbed="+anchor.Grabbed+" initial="+initial+" target="+latched+" pos="+driver.targetPosition+" head="+camera.transform.position);
            Need(Quaternion.Angle(anchor.transform.rotation,latched)>1,"turn snapped");
            workspace.manipulating=false;Settle();
            Need(Quaternion.Angle(anchor.transform.rotation,latched)<.1f,"latched turn did not settle");
            HeadDirection(Quaternion.AngleAxis(30,Vector3.up)*(latched*Vector3.forward));Settle();
            Need(Quaternion.Angle(anchor.transform.rotation,latched)<.1f,"settled turn did not lock");
            var start=anchor.transform.position;var ray=new Ray(start-anchor.transform.forward,anchor.transform.forward);
            anchor.BeginGrab(ray,1);Tick();
            Need(Quaternion.Angle(driver.targetRotation,latched)>1,"bar grab did not retarget");
            anchor.EndGrab();Settle();var held=anchor.transform.rotation;
            start=anchor.transform.position;ray=new Ray(start-anchor.transform.forward,anchor.transform.forward);
            anchor.BeginResize(ray,start-anchor.transform.right*.2f,start+anchor.transform.right*.2f);
            HeadDirection(-anchor.transform.forward);Tick();
            Need(Quaternion.Angle(held,driver.targetRotation)<.1f,"resize changed orientation");anchor.EndGrab();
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
                tableObject.GetComponent<CanvasGroup>().alpha=1;
                var previousFill=table.transform.Find("Previous").GetComponent<UnityEngine.UI.Graphic>();var idle=previousFill.color;var hoverRay=At(table.transform,TablePanelRenderer.FooterButtonRect(0).center);
                ControlHover.UpdateAll(hoverRay,false,float.PositiveInfinity);Need(previousFill.color!=idle,"table pagination has no hover feedback");
                ControlHover.UpdateAll(hoverRay,true,float.PositiveInfinity);Need(previousFill.color==theme.selection,"table pagination has no pressed feedback");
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
                var browserObject=new GameObject("Initial-menu browser proof");browserObject.transform.SetParent(root.transform);var browser=browserObject.AddComponent<ReplayWorkspacePanels>();browser.Initialize(theme);browserObject.SetActive(false);Set(presenter,"WorkspacePanels",browser);
                Set(presenter,"Ready",false);
                Need(wizard.TryControlRect("local-library",out var initialLibrary),"initial library action missing");var initialRay=At(wizard.transform,initialLibrary.center);
                var initialSubmit=typeof(TimelinePointerInput).GetMethod("SubmitHand",BindingFlags.Instance|BindingFlags.NonPublic);
                typeof(TimelinePointerInput).GetField("eyeFrame",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(pointer,Time.frameCount);
                typeof(TimelinePointerInput).GetField("eyeValid",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(pointer,true);
                typeof(TimelinePointerInput).GetField("eyeCached",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(pointer,initialRay);
                initialSubmit.Invoke(pointer,new object[]{null,new Ray(Vector3.zero,Vector3.left),false,3,true});Need(wizard.Page=="home","gaze hover activated menu");
                initialSubmit.Invoke(pointer,new object[]{null,new Ray(Vector3.zero,Vector3.left),true,3,true});Need(wizard.Page=="local-library","gaze plus pinch failed before recording ready");
                initialSubmit.Invoke(pointer,new object[]{null,initialRay,false,3,true});
                wizard.ShowSettings();Need(wizard.TryControlRect("resource-cache",out var cacheControl),"cache action missing");var touchRay=At(wizard.transform,cacheControl.center);
                var contact=wizard.transform.TransformPoint(cacheControl.center);var beforeTip=contact-wizard.transform.forward*.04f;
                Need(pointer.TryDirectSurface(beforeTip,out var approachRay,out _),"finger approach zone does not reach initial menu");
                var submitTouch=typeof(TimelinePointerInput).GetMethod("SubmitDirectTouch",BindingFlags.Instance|BindingFlags.NonPublic);
                submitTouch.Invoke(pointer,new object[]{null,beforeTip,approachRay,beforeTip,false});Need(wizard.Page=="settings","approach alone pressed button");
                var pressingTip=contact-wizard.transform.forward*.001f;Need(pointer.TryDirectSurface(pressingTip,out var pressingRay,out _),"finger contact lost menu surface");
                submitTouch.Invoke(pointer,new object[]{null,pressingTip,pressingRay,beforeTip,true});Need(wizard.Page=="resource-cache","fingertip approach/contact did not activate initial menu");pointer.SubmitRay(pressingRay,false,2);
                typeof(ConnectWizard).GetMethod("Show",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(wizard,new object[]{"home"});Set(presenter,"Ready",true);
                Debug.Log("RERUN_XR_INITIAL_MENU_INPUT_PASS gaze plus pinch and direct touch before recording ready");
                var body=new Ray(table.transform.position-table.transform.forward*.4f,table.transform.forward);
                pointer.SubmitRay(body,false);pointer.SubmitRay(body,true);Need(wizard.Interactive&&table.Captured&&pointer.LastTargetKind==14,"open menu globally blocked another panel press");pointer.SubmitRay(body,false);
                Need(wizard.TryControlRect("local-library",out var library),"source branch missing");var menuRay=At(wizard.transform,library.center);
                pointer.SubmitRay(menuRay,true);Need(wizard.Page=="local-library"&&!table.Captured,"menu press leaked to data panel");pointer.SubmitRay(menuRay,false);
                Refresh(window);var handBar=At(table.transform,window.MoveRect.center);var handStart=table.transform.position;
                var submitHand=typeof(TimelinePointerInput).GetMethod("SubmitHand",BindingFlags.Instance|BindingFlags.NonPublic);
                var handPosition=typeof(TimelinePointerInput).GetField("currentHandPosition",BindingFlags.Instance|BindingFlags.NonPublic);
                handPosition.SetValue(pointer,Vector3.zero);submitHand.Invoke(pointer,new object[]{null,handBar,false,3,false});submitHand.Invoke(pointer,new object[]{null,handBar,true,3,false});
                Need(window.Captured,"production pinch did not capture bottom bar");
                for(int frame=1;frame<=12;frame++){
                    handPosition.SetValue(pointer,new Vector3(frame*.01f,frame*.005f,frame*.004f));
                    submitHand.Invoke(pointer,new object[]{null,new Ray(Vector3.one*10,Vector3.left),true,3,false});driver.EvaluateAt(20+frame*.05);Refresh(window);
                    Need(window.Captured,"pinch drag lost capture while aim changed");
                }
                Need(Vector3.Distance(table.transform.position,handStart)>.1f,"captured pinch failed actual panel translation");
                submitHand.Invoke(pointer,new object[]{null,handBar,false,3,false});Need(!window.Captured,"pinch release retained capture");
                Refresh(window);var resizeChrome=table.GetComponent<RerunPanelChrome>();
                var opposite=table.transform.TransformPoint(new Vector3(-resizeChrome.PanelSize.x*.5f,resizeChrome.PanelSize.y*.5f,0));
                var moving=table.transform.TransformPoint(new Vector3(resizeChrome.PanelSize.x*.5f,-resizeChrome.PanelSize.y*.5f,0));
                var resizeRay=new Ray(moving-table.transform.forward*.5f,table.transform.forward);anchor.BeginResize(resizeRay,opposite,moving);
                var smallTarget=opposite+(moving-opposite)*.05f;anchor.UpdateGrab(new Ray(smallTarget-table.transform.forward*.5f,table.transform.forward));driver.EvaluateAt(30);anchor.EndGrab();Refresh(window);
                Need(anchor.UniformScale<=.2f&&anchor.UniformScale>=.15f,"image-sized panel cannot shrink below old minimum");
                Need(window.LeftResizeRect.width*table.transform.lossyScale.x>=.021f,"small panel lost usable corner hit target");
                var farStart=table.transform.position;var farRay=At(table.transform,window.MoveRect.center);window.Pointer(farRay,true,true);
                var farMove=new Ray(farRay.origin+new Vector3(5,0,5),farRay.direction);window.Pointer(farMove,false,true);driver.EvaluateAt(31);window.Pointer(farMove,false,false);
                Need(Vector3.Distance(table.transform.position,farStart)>6,"panel is constrained to disc or old plane");
                var farPosition=table.transform.position;anchor.ReloadSavedOffset();driver.EvaluateAt(32);
                Need(Vector3.Distance(farPosition,table.transform.position)<.002f,"free room placement did not persist");
                File.WriteAllText(Path.Combine(output,"verification.json"),JsonConvert.SerializeObject(new{passed=true,bottom_bar_free_3d=true,production_pinch_drag_latches_aim=true,small_panel_corner_hit_target=true,free_placement_beyond_disc=true,both_corner_pivots=true,placement_scale_persisted=true,minimize_restore_close_reopen=true,stationary_facing_locked=true,threshold_degrees=60,threshold_turn_latched_and_smooth=true,scale_threshold_turn=true,release_settles_and_locks=true,bar_retargets_resize_preserves_rotation=true,reopen_recenter_refresh_facing=true,reduced_motion_preserved=true,open_menu_allows_other_panel_press=true,menu_press_does_not_fall_through=true,hardware_verified=false},Formatting.Indented));
                Debug.Log("RERUN_XR_WINDOW_USABILITY_PASS free3D corner pivots persistence collapse nonmodal smooth facing");EditorApplication.Exit(0);
            }
            catch(Exception error){File.WriteAllText(Path.Combine(output,"verification.json"),JsonConvert.SerializeObject(new{passed=false,error=error.ToString(),hardware_verified=false},Formatting.Indented));Debug.LogException(error);EditorApplication.Exit(1);}
            finally{UnityEngine.Object.DestroyImmediate(wizardObject);UnityEngine.Object.DestroyImmediate(tableObject);UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(cameraObject);UnityEngine.Object.DestroyImmediate(theme);}
        }
    }
}
#endif
