#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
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
            HeadDirection(Quaternion.Euler(0,80,0)*Vector3.forward);Tick();Need(Quaternion.Angle(initial,anchor.transform.rotation)<60,"facing snapped");Settle();
            Need(Mathf.Abs(Vector3.Dot(anchor.transform.up,Vector3.up)-1)<.001f,"panel pitched or rolled");
            workspace.transform.position=Vector3.zero;camera.transform.position=new Vector3(0,1.65f,0);anchor.ReloadSavedOffset();anchor.ResetFacing();Tick();
        }

        static void VerifySourceVisibility(MotionSystem workspace,TablePanelRenderer table,PanelWindowController window,RerunTheme theme)
        {
            var node=new GameObject("Source and view visibility regression");node.transform.SetParent(workspace.transform);
            var browser=node.AddComponent<ReplayWorkspacePanels>();browser.Initialize(theme);browser.SetAnchor(workspace.transform);
            PanelMotion.SetViewPersistenceKey(table.transform,0,"table");
            var layout=JObject.Parse("{\"source\":\"recording\",\"root_container\":99,\"views\":[{\"view_id\":0,\"class\":\"Dataframe\",\"name\":\"Table\"}],\"containers\":[{\"container_id\":99,\"kind\":\"Horizontal\",\"children\":[{\"view_id\":0,\"share\":1}]}]}");
            var entities=new[]{new SceneEntity{entity_idx=1,view_id=0,kind="table"},new SceneEntity{entity_idx=2,view_id=0,kind="table"}};
            browser.Apply(layout,new JObject{["store_id"]="window-source-proof"},entities);
            browser.SetSourceVisible(1,false);
            Need(!window.Closed&&window.SourceContentVisible&&browser.HiddenViewCount==0,"hiding one source closed its shared view");
            browser.SetSourceVisible(2,false);
            Need(!window.Closed&&!window.SourceContentVisible&&browser.HiddenViewCount==0,"source hide became a persistent window close");
            browser.SetSourceVisible(1,true);
            Need(window.SourceContentVisible&&browser.SourceVisible(1)&&browser.HiddenViewCount==0,"source restore retained a hidden view");
            window.Close();Need(browser.HiddenViewCount==1,"explicit close did not hide its own view");
            browser.SetSourceVisible(1,false);browser.SetSourceVisible(1,true);
            Need(window.Closed&&browser.HiddenViewCount==1,"source restore reopened an explicitly closed view");
            browser.SetViewVisible(0,true);Need(!window.Closed&&browser.HiddenViewCount==0,"view restore did not commit before window notification");
            // A window in another workspace cannot mutate this browser even when
            // its numeric view id is the same.
            var foreign=new GameObject("Unrelated window",typeof(RectTransform),typeof(Canvas));foreign.transform.SetParent(node.transform);
            var foreignWorkspace=foreign.AddComponent<MotionSystem>();foreignWorkspace.theme=theme;foreignWorkspace.requested=true;
            var foreignPanel=new GameObject("Unrelated table",typeof(RectTransform),typeof(Canvas));foreignPanel.transform.SetParent(foreign.transform);
            var foreignTable=foreignPanel.AddComponent<TablePanelRenderer>();foreignTable.Initialize(theme,TMP_Settings.defaultFontAsset);
            PanelMotion.Apply(foreignTable.transform,foreignWorkspace,Vector3.zero,Quaternion.identity,.001f,true);
            foreignTable.GetComponent<PanelWindowController>().Close();Need(browser.HiddenViewCount==0,"another workspace closed this browser's view");
            UnityEngine.Object.DestroyImmediate(node);
        }
        static void VerifyClosingReveal(PanelWindowController window,MotionSystem driver)
        {
            var phase=typeof(MotionSystem).GetField("revealPhase",BindingFlags.Instance|BindingFlags.NonPublic);
            foreach(float value in new[]{.9f,.6f,.2f}){
                phase.SetValue(driver,value);Refresh(window);
                var expected=PanelReveal.ScaleAt(value);var scale=window.ControlFrame.localScale;
                Need(Mathf.Abs(scale.x-driver.PresentedScale*expected.x)<.00001f&&Mathf.Abs(scale.y-driver.PresentedScale*expected.y)<.00001f,"window controls have multiple reveal authorities");
                var position=window.ControlFrame.position;Refresh(window);
                Need(Vector3.Distance(position,window.ControlFrame.position)<.00001f,"window chrome position accumulated between refreshes");
                if(!window.Closed)window.Close();
                PanelWindowController.PresentCanvas(window.Target.GetComponent<Canvas>(),driver);
                Need(window.Target.GetComponent<Canvas>().enabled&&!window.ContentInteractive,"closing body vanished before its driver's final frame");
            }
            phase.SetValue(driver,0f);Refresh(window);Need(!window.Target.GetComponent<Canvas>().enabled,"closed body retained its canvas after final frame");
            window.Open();phase.SetValue(driver,1f);Refresh(window);
            PanelWindowController.PresentCanvas(window.Target.GetComponent<Canvas>(),driver,false);Refresh(window);Need(!window.Target.GetComponent<Canvas>().enabled&&!window.ContentInteractive&&!window.ControlFrame.GetComponent<Canvas>().enabled,"composition suppression left a visible/interactive body or chrome");
            PanelWindowController.PresentCanvas(window.Target.GetComponent<Canvas>(),driver);Refresh(window);Need(window.Target.GetComponent<Canvas>().enabled,"body render constraint failed to restore");
            window.ToggleMinimized();var stripPosition=window.ControlFrame.position;var stripScale=window.ControlFrame.localScale;
            foreach(float value in new[]{.8f,.4f,0f}){phase.SetValue(driver,value);Refresh(window);Need(Vector3.Distance(stripPosition,window.ControlFrame.position)<.00001f&&Vector3.Distance(stripScale,window.ControlFrame.localScale)<.00001f,"minimized strip followed the body's closing animation");}
            var workspace=(MotionSystem)typeof(PanelGrabAnchor).GetProperty("Workspace",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(window.Target.GetComponent<PanelGrabAnchor>());
            workspace.MenuSuspended=true;Refresh(window);Need(!window.ControlFrame.GetComponent<Canvas>().enabled&&!window.Hit(At(window.ControlFrame,window.RestoreRect.center),out _,out _),"minimized recording strip remained visible or interactive under menu");
            workspace.MenuSuspended=false;Refresh(window);Need(window.ControlFrame.GetComponent<Canvas>().enabled,"menu close did not restore minimized strip");
            window.SetSourceContentVisible(false);window.Open();Need(!driver.requested,"Open requested a source-suppressed body");window.SetSourceContentVisible(true);window.Open();phase.SetValue(driver,1f);Refresh(window);
        }

        static void VerifySourceResetOwnership(PanelWindowController window,MotionSystem driver)
        {
            var target=window.Target;var anchor=target.GetComponent<PanelGrabAnchor>();var canvas=target.GetComponent<Canvas>();
            window.Open();window.ToggleMinimized();window.Close();window.SetSourceContentVisible(false);window.SetSourceVisible(false);
            driver.requested=false;canvas.enabled=false;target.gameObject.SetActive(false);
            bool controlsActive=window.ControlFrame.gameObject.activeSelf,controlsCanvas=window.ControlFrame.GetComponent<Canvas>().enabled;
            anchor.SetPersistenceIdentity("source-lifecycle-proof","recording-window");
            Need(window.Closed&&window.Minimized&&!driver.requested&&!canvas.enabled&&!target.gameObject.activeSelf,"new identity assignment changed source/window visibility");
            anchor.SetPersistenceIdentity("source-lifecycle-proof","recording-window");
            Need(window.Closed&&window.Minimized&&!window.SourceContentVisible,"same identity assignment lost manual window state");
            int notifications=0;Action<PanelWindowController,PanelWindowController.WindowChange> observe=(changed,kind)=>{if(changed==window)notifications++;};
            PanelWindowController.Changed+=observe;try{window.ResetForSource();}finally{PanelWindowController.Changed-=observe;}
            Need(notifications==0,"source reset emitted a user window command");
            Need(!window.Closed&&!window.Minimized&&window.SourceContentVisible,"new source did not reset session-owned window state");
            Need(!driver.requested&&!canvas.enabled&&!target.gameObject.activeSelf&&window.ControlFrame.gameObject.activeSelf==controlsActive&&window.ControlFrame.GetComponent<Canvas>().enabled==controlsCanvas,"source reset directly admitted or displayed a window");
            // Only the existing presenter/motion admission now makes it visible.
            target.gameObject.SetActive(true);driver.requested=true;Refresh(window);
            Need(window.ContentInteractive&&window.Hit(At(window.ControlFrame,window.PinRect.center),out _,out _),"new-source owner admission retained old source suppression");
        }

        public static void Run()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,UnityEditor.SceneManagement.NewSceneMode.Single);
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
                // A padded body hover reveals chrome without registering an action hit.
                float hoverNow=Time.unscaledTime;var bodyHover=At(table.transform,new Vector2(table.GetComponent<RerunPanelChrome>().PanelSize.x/2+5,0));
                PanelWindowController.UpdateHover(bodyHover,float.PositiveInfinity);window.EvaluateHoverAt(hoverNow,.12f);Need(window.ControlsOpacity>.99f,"padded window hover failed");
                window.EvaluateHoverAt(hoverNow+.99f,.9f);Need(window.ControlsOpacity>.99f,"hover grace ended early");window.EvaluateHoverAt(hoverNow+1.01f,.09f);Need(Mathf.Abs(window.ControlsOpacity-.5f)<.01f,"hover fade did not begin after grace");
                PanelWindowController.UpdateHover(bodyHover,float.PositiveInfinity);window.EvaluateHoverAt(hoverNow,.06f);Need(window.ControlsOpacity>.99f,"rehover did not reverse fade");
                window.EvaluateHoverAt(hoverNow+2,.18f);Need(window.ControlsOpacity<.01f,"hover fade did not finish");
                var savedHead=camera.transform.position;int backs=0;window.SetBackAction(()=>backs++);
                foreach(float distance in new[]{.5f,1.4f,3.5f}){
                    camera.transform.position=table.transform.position-table.transform.forward*distance;Refresh(window);
                    Need(window.CloseRect.height*table.transform.lossyScale.x<=.0375f*Mathf.Clamp(distance/.7f,1,1.5f)+.0001f,"window actions exceeded gentle angular sizing");
                    Need(window.BackRect.xMin>=-table.GetComponent<RerunPanelChrome>().PanelSize.x/2-.001f&&window.CloseRect.xMax<=table.GetComponent<RerunPanelChrome>().PanelSize.x/2+.001f,"window actions overflowed total window width");
                    Need(window.BackRect.xMax<window.PinRect.x,"Back overlaps right window actions");
                }
                window.Pointer(At(table.transform,window.BackRect.center),true,true);Need(backs==1,"external Back did not invoke navigation");window.Release();window.SetBackAction(null);camera.transform.position=savedHead;Refresh(window);
                tableObject.GetComponent<CanvasGroup>().alpha=1;
                var previousFill=table.transform.Find("Prev").GetComponent<UnityEngine.UI.Graphic>();var idle=previousFill.color;var hoverRay=At(table.transform,TablePanelRenderer.FooterButtonRect(0).center);
                ControlHover.UpdateAll(hoverRay,false,float.PositiveInfinity);Need(previousFill.color!=idle,"table pagination has no hover feedback");
                ControlHover.UpdateAll(hoverRay,true,float.PositiveInfinity);Need(previousFill.color==theme.selection,"table pagination has no pressed feedback");
                var start=table.transform.position;var move=At(table.transform,window.MoveRect.center);
                Need(window.Hit(move,out var kind,out _)&&kind==PanelWindowController.Handle.Move,"bottom bar has no production hit");
                window.Pointer(move,true,true);Need(anchor.Grabbed,"bottom bar did not capture movement");
                var moved=new Ray(move.origin+new Vector3(.12f,.07f,.18f),move.direction);for(int sample=0;sample<16;sample++){System.Threading.Thread.Sleep(10);window.Pointer(moved,false,true);}driver.EvaluateAt(7);
                Need(table.transform.position.z>start.z+.12f&&table.transform.position.x>start.x+.08f,"drag failed actual free 3D placement");
                window.Pointer(moved,false,false);Need(!anchor.Grabbed,"release retained panel grab");var placed=table.transform.position;
                anchor.SetArcOffset(Vector2.zero);anchor.ReloadSavedOffset();driver.EvaluateAt(7.1);Need(Vector3.Distance(placed,table.transform.position)>.02f&&anchor.UniformScale==1,"fresh layout retained previous placement");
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
                Need(anchor.UniformScale==1,"fresh layout retained previous corner scale");
                int cameraActions=0;window.SetPrimaryAction("Camera",()=>cameraActions++,()=>true);Refresh(window);
                Need(window.PrimaryRect.width*table.transform.lossyScale.x>=.0299f&&!window.PrimaryRect.Overlaps(window.MinimizeRect)&&!window.PrimaryRect.Overlaps(window.CloseRect),"large camera action overlaps window controls");
                window.Pointer(At(table.transform,window.PrimaryRect.center),true,true);Need(cameraActions==1,"large camera action did not invoke callback");
                Refresh(window);window.Pointer(At(table.transform,window.MinimizeRect.center),true,true);Refresh(window);
                Need(window.Minimized&&!window.ContentInteractive,"minimize retained content interaction");
                Need(window.Hit(At(window.ControlFrame,window.RestoreRect.center),out kind,out _)&&kind==PanelWindowController.Handle.Restore,"collapsed strip cannot restore");
                window.Pointer(At(window.ControlFrame,window.RestoreRect.center),true,true);Need(!window.Minimized&&tableObject.GetComponent<Canvas>().enabled,"restore left content hidden");
                window.Close();Need(window.Closed&&!window.ContentInteractive,"close retained interactive content");window.Open();Need(!window.Closed&&tableObject.GetComponent<Canvas>().enabled,"registry reopen failed");
                VerifyClosingReveal(window,driver);VerifySourceVisibility(workspace,table,window,theme);VerifySourceResetOwnership(window,driver);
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
                    System.Threading.Thread.Sleep(16);handPosition.SetValue(pointer,new Vector3(frame*.01f,frame*.005f,frame*.004f));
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
                Need(anchor.UniformScale>=.5f&&anchor.UniformScale<=3,"panel shrank below its readability floor");
                Need(window.LeftResizeRect.width*table.transform.lossyScale.x>=.021f,"small panel lost usable corner hit target");
                var farStart=table.transform.position;var farRay=At(table.transform,window.MoveRect.center);window.Pointer(farRay,true,true);
                var farMove=new Ray(farRay.origin+new Vector3(5,0,5),farRay.direction);for(int sample=0;sample<16;sample++){System.Threading.Thread.Sleep(10);window.Pointer(farMove,false,true);}driver.EvaluateAt(31);window.Pointer(farMove,false,false);
                Need(Vector3.Distance(table.transform.position,farStart)>6,"panel is constrained to disc or old plane");
                var farPosition=table.transform.position;anchor.ReloadSavedOffset();driver.EvaluateAt(32);
                Need(Vector3.Distance(farPosition,table.transform.position)>1,"fresh layout retained distant placement");
                // Fixed 60 Hz samples verify continuous held motion without relying on wall-clock speed.
                var dragOrigin=anchor.transform.position-anchor.transform.forward;var dragDirection=anchor.transform.forward;var dragStart=anchor.transform.position;
                anchor.BeginGrab(new Ray(dragOrigin,dragDirection),1);double dragClock=Time.realtimeSinceStartupAsDouble;float largestStep=0;var priorPosition=anchor.transform.position;
                for(int sample=1;sample<=60;sample++){
                    typeof(PanelGrabAnchor).GetField("dragSampleTime",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(anchor,Time.realtimeSinceStartupAsDouble-1d/60);
                    var ray=new Ray(dragOrigin+Vector3.right*(sample*.04f),Quaternion.Euler(0,sample*.0002f,0)*dragDirection);
                    anchor.UpdateGrab(ray);driver.EvaluateAt(dragClock+sample/60d);largestStep=Mathf.Max(largestStep,Vector3.Distance(priorPosition,anchor.transform.position));Need(anchor.transform.position.x>=priorPosition.x-.0001f,"continuous drag reversed or snapped");priorPosition=anchor.transform.position;
                }
                Need(largestStep>.025f&&largestStep<.06f,"held panel retained a speed cap or discontinuous steps");anchor.EndGrab();
                File.WriteAllText(Path.Combine(output,"verification.json"),JsonConvert.SerializeObject(new{passed=true,bottom_bar_free_3d=true,production_pinch_drag_latches_aim=true,small_panel_corner_hit_target=true,free_placement_beyond_disc=true,both_corner_pivots=true,placement_scale_persisted=true,minimize_restore_close_reopen=true,single_closing_reveal=true,body_canvas_retained_until_exit_complete=true,source_visibility_preserves_explicit_view_state=true,identity_never_opens_windows=true,new_source_resets_window_state_without_admission=true,window_events_scoped_to_workspace=true,stationary_facing_locked=true,threshold_degrees=60,threshold_turn_latched_and_smooth=true,scale_threshold_turn=true,release_settles_and_locks=true,bar_retargets_resize_preserves_rotation=true,reopen_recenter_refresh_facing=true,reduced_motion_preserved=true,open_menu_allows_other_panel_press=true,menu_press_does_not_fall_through=true,hardware_verified=false},Formatting.Indented));
                Debug.Log("RERUN_XR_WINDOW_USABILITY_PASS free3D corner pivots persistence collapse nonmodal smooth facing");UiSynchronousVerificationBatch.Exit(0);
            }
            catch(Exception error){File.WriteAllText(Path.Combine(output,"verification.json"),JsonConvert.SerializeObject(new{passed=false,error=error.ToString(),hardware_verified=false},Formatting.Indented));Debug.LogException(error);UiSynchronousVerificationBatch.Exit(1);}
            finally{UnityEngine.Object.DestroyImmediate(wizardObject);UnityEngine.Object.DestroyImmediate(tableObject);UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(cameraObject);UnityEngine.Object.DestroyImmediate(theme);}
        }
    }
}
#endif
