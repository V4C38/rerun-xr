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
using InteractionMode = RerunXR.Presentation.InteractionMode;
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
        static void VerifyPointerOwnership(TimelinePointerInput pointer, ConnectWizard wizard)
        {
            const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
            var flatRay=new Ray(Vector3.zero,Vector3.forward);
            var pitched=TimelinePointerInput.PitchHandRay(flatRay,Vector3.right);
            Need(Mathf.Abs(Vector3.Angle(flatRay.direction,pitched.direction)-35)<.001f&&pitched.direction.y<0,
                "flat palm ray was not pitched down 35 degrees");
            void Admit()
            {
                Canvas.ForceUpdateCanvases();
                foreach(var guard in wizard.GetComponentsInChildren<ButtonActivationGuard>(true))
                {
                    typeof(ButtonActivationGuard).GetMethod("LateUpdate",flags).Invoke(guard,null);
                    typeof(ButtonActivationGuard).GetField("appeared",flags).SetValue(guard,Time.realtimeSinceStartupAsDouble-1);
                }
            }
            Ray Control(string name)
            {
                Need(wizard.TryControlRect(name,out var rect),"missing ownership control "+name);
                return At(wizard.transform,rect.center);
            }
            TimelinePointerInput.SimulatedPointer Controller(Ray ray,bool held=false) =>
                new TimelinePointerInput.SimulatedPointer {Tracked=true,Controller=true,Held=held,Ray=ray,Position=ray.origin};
            double raySampleTime=0;
            void Frame(TimelinePointerInput.SimulatedPointer left,TimelinePointerInput.SimulatedPointer right,Ray eye)
            {
                pointer.SimulatePointerFrame(left,right,true,eye,raySampleTime+=.15);
                var eyeCursor=pointer.transform.Find("Eye hover cursor");
                Need(eyeCursor==null||!eyeCursor.gameObject.activeSelf,"Eye hover semantics showed a visual cursor");
            }

            try
            {
                InteractionModeSettings.Mode=InteractionMode.Both;
                wizard.ShowSettings();
                Admit();
                var eye=Control("resource-cache");
                var left=Controller(Control("interaction-mode"));
                var right=Controller(Control("background"));
                var leftTarget=left;
                left.Ray=At(wizard.transform,new Vector2(0,140));left.Position=left.Ray.origin;
                Frame(left,right,eye);
                var earlyLaser=pointer.transform.Find("Left interaction laser")?.GetComponent<LineRenderer>();
                Need(earlyLaser==null||!earlyLaser.enabled,"laser appearance did not start contracted");
                System.Threading.Thread.Sleep(270);Frame(left,right,eye);
                void CheckLaser(string name, TimelinePointerInput.SimulatedPointer sample, float offset)
                {
                    var line=pointer.transform.Find(name)?.GetComponent<LineRenderer>();
                    Need(line!=null&&line.enabled,name+" was not visible over a panel");
                    var hit=pointer.NearestUiDistance(sample.Ray);
                    var start=sample.Ray.GetPoint(offset);
                    Need(Vector3.Distance(line.GetPosition(0),start)<.0001f,
                        name+" did not begin in front of the input source");
                    Need(Vector3.Distance(line.GetPosition(1),sample.Ray.GetPoint(hit))<.0001f,
                        name+" did not end at the actual hover target");
                    Need(Mathf.Abs(line.sharedMaterial.color.a-.35f)<.001f,name+" did not retain 35% opacity");
                    Need(line.sharedMaterial.renderQueue>4000,name+" did not render above overlay UI");
                    Need(line.widthCurve.Evaluate(0)<.01f && line.widthCurve.Evaluate(.2f)>.9f &&
                        line.widthMultiplier>=.004f,name+" did not taper from a visible start");
                }
                CheckLaser("Left interaction laser",left,TimelinePointerInput.ControllerLaserStartOffset);
                CheckLaser("Right interaction laser",right,TimelinePointerInput.ControllerLaserStartOffset);
                var hand=left;hand.Controller=false;hand.Ray=new Ray(left.Ray.origin-left.Ray.direction*.2f,left.Ray.direction);hand.Position=hand.Ray.origin;hand.HasTip=true;hand.Tip=hand.Ray.GetPoint(.1f);
                // Compensate the simulated raw aim, then verify the production 35-degree pitch.
                var handAim=hand.Ray;hand.Ray=new Ray(handAim.origin,TimelinePointerInput.PitchHandRay(handAim,Vector3.left).direction);
                var handHead=pointer.presenter.view.transform;
                var handForward=Quaternion.Euler(0,handHead.eulerAngles.y,0)*Vector3.forward;
                hand.Position=handHead.position+handForward*.10f-Vector3.up*.65f;
                Frame(hand,right,eye);
                Need(!pointer.transform.Find("Left interaction laser").GetComponent<LineRenderer>().enabled,
                    "resting lap hand retained its laser while its ray crossed UI");
                hand.Position=handHead.position+handForward*.35f-Vector3.up*.30f;
                Frame(hand,right,eye);System.Threading.Thread.Sleep(150);Frame(hand,right,eye);
                var pitchedHand=hand;pitchedHand.Ray=handAim;
                CheckLaser("Left interaction laser",pitchedHand,.10f);
                hand.Tip=handAim.GetPoint(.30f);
                Frame(hand,right,eye);
                CheckLaser("Left interaction laser",pitchedHand,.10f);
                var nearDistance=pointer.NearestUiDistance(handAim);
                hand.Ray=new Ray(handAim.GetPoint(nearDistance-.07f),hand.Ray.direction);
                hand.Tip=hand.Ray.GetPoint(.10f); // Wrist stays deliberately extended while aiming at a nearer target.
                Frame(hand,right,eye);
                var nearLine=pointer.transform.Find("Left interaction laser").GetComponent<LineRenderer>();
                var nearCursor=pointer.transform.Find("Left interaction cursor");
                Need(nearLine.enabled&&nearCursor.gameObject.activeSelf&&Vector3.Distance(nearLine.GetPosition(0),nearLine.GetPosition(1))>.011f,
                    "near-target change snapped the visual tip to the direct hit");
                Need(Vector3.Distance(nearCursor.position,nearLine.GetPosition(1))<.00001f,
                    "visible tip detached from the rendered beam endpoint");
                Frame(left,right,eye);
                left.Held=true;Frame(left,right,eye);
                CheckLaser("Left interaction laser",left,TimelinePointerInput.ControllerLaserStartOffset);
                Need(wizard.Page=="settings","empty source panel fell through to the eye-hovered button");
                left.Held=false;Frame(left,right,eye);
                left=leftTarget;
                Admit();Frame(left,right,eye);
                var theme=(RerunTheme)typeof(ConnectWizard).GetField("theme",flags).GetValue(wizard);
                foreach(var name in new[]{"resource-cache","interaction-mode","background"})
                {
                    var surface=wizard.ContentFrame.Find(name)?.GetComponent<Graphic>();
                    var expected=name=="resource-cache"?ControlHover.Blend(theme.title,theme.hover,.5f):theme.hover;
                    Need(surface!=null&&surface.color==expected,
                        "simultaneous eye and hand/controller hover has wrong strength for "+name);
                }
                left.Held=true;Frame(left,right,eye);
                Need(wizard.Page=="settings"&&InteractionModeSettings.Mode==InteractionMode.HandControllerOnly,"same-source controller click did not cycle interaction mode");
                Admit();
                right.Held=true;Frame(left,right,eye);
                Need(wizard.Page=="settings"&&InteractionModeSettings.Mode==InteractionMode.HandControllerOnly,"competing held controller activated during another capture");
                left.Held=false;Frame(left,right,eye);
                Frame(left,right,eye);
                Need(wizard.Page=="settings"&&InteractionModeSettings.Mode==InteractionMode.HandControllerOnly,"competing controller activated after owner release without its own release");
                right.Held=false;Frame(left,right,eye);
                InteractionModeSettings.Mode=InteractionMode.Both;
                Admit();Frame(left,right,eye);
                right.Ray=Control("interaction-mode");right.Position=right.Ray.origin;
                right.Held=true;Frame(left,right,eye);
                Need(InteractionModeSettings.Mode==InteractionMode.HandControllerOnly&&wizard.Page=="settings",
                    "fresh competing-controller press failed after release");
                Admit();Frame(left,right,eye);
                Need(wizard.Page=="settings"&&InteractionModeSettings.Mode==InteractionMode.HandControllerOnly,
                    "a held press activated another control after changing modes");
                right.Held=false;Frame(left,right,eye);

                InteractionModeSettings.Mode=InteractionMode.Both;
                wizard.ShowSettings();
                Admit();
                eye=Control("resource-cache");
                left=Controller(new Ray(Vector3.zero,Vector3.up));
                right=Controller(new Ray(Vector3.zero,Vector3.up));
                Frame(left,right,eye);
                left.Held=true;Frame(left,right,eye);
                Need(wizard.Page=="resource-cache","eye fallback did not activate when the pressing source missed");
                Need(pointer.EyeGestureActive,"eye fallback did not retain its capture provenance");
                foreach(var name in new[]{"Left interaction laser","Right interaction laser"}) {
                    var suppressed=pointer.transform.Find(name)?.GetComponent<LineRenderer>();
                    Need(suppressed==null||!suppressed.enabled,"active eye capture retained a hand laser");
                }
                left.Held=false;Frame(left,right,eye);

                wizard.ShowSettings();
                Admit();
                Need(wizard.TryControlRect("resource-cache",out var cache),"poke target missing");
                var contact=wizard.transform.TransformPoint(cache.center);
                var normal=wizard.transform.forward;
                var far=new Vector3(5,5,5);
                var first=new TimelinePointerInput.SimulatedPointer {
                    Tracked=true,HasTip=true,Tip=contact-normal*.04f,Position=contact-normal*.04f,
                    Ray=new Ray(far,Vector3.up)
                };
                var second=first;second.Tip=far;second.Position=far;
                Frame(first,second,eye);
                first.Tip=contact-normal*.001f;first.Position=first.Tip;
                Frame(first,second,eye);
                Need(wizard.Page=="resource-cache","first hand poke did not activate its target");
                Need((int)typeof(TimelinePointerInput).GetField("pointerOwner",flags).GetValue(pointer)==0,
                    "first hand did not retain direct poke ownership");
                second.Tip=contact-normal*.001f;second.Position=second.Tip;
                Frame(first,second,eye);
                Need((int)typeof(TimelinePointerInput).GetField("pointerOwner",flags).GetValue(pointer)==0,
                    "second hand stole a direct poke capture");
                first.Tip=contact-normal*.04f;first.Position=first.Tip;
                Frame(first,second,eye);
                Frame(first,second,eye);
                Need(wizard.Page=="resource-cache","second hand activated a poke while held against the surface");

                pointer.EndSimulatedPointerFrames();
                wizard.ShowSettings();
                Admit();
                Need(wizard.TryControlRect("interaction-mode",out var leftPokeTarget),"left dual-near target missing");
                Need(wizard.TryControlRect("resource-cache",out var rightTarget),"right dual-near target missing");
                var leftPoint=wizard.transform.TransformPoint(leftPokeTarget.center);
                var rightPoint=wizard.transform.TransformPoint(rightTarget.center);
                first.Tip=leftPoint-normal*.04f;first.Position=first.Tip;
                second.Tip=rightPoint-normal*.04f;second.Position=second.Tip;
                Frame(first,second,Control("background"));
                second.Tip=rightPoint-normal*.001f;second.Position=second.Tip;
                Frame(first,second,Control("background"));
                Need(wizard.Page=="resource-cache",
                    "right fingertip crossing was missed while both hands approached the panel");
                Need((int)typeof(TimelinePointerInput).GetField("pointerOwner",flags).GetValue(pointer)==1,
                    "right hand did not own the first crossing while the left hand hovered");
            }
            finally { pointer.EndSimulatedPointerFrames(); }
        }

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
            var originalHeadRotation=camera.transform.rotation;
            camera.transform.rotation=Quaternion.Euler(28,42,65);anchor.ResetFacing();Settle();
            Need(Vector3.Dot(anchor.transform.up,Vector3.up)>.99999f,"head roll tilted the UI surface");
            var fields=BindingFlags.Instance|BindingFlags.NonPublic;
            var freeField=typeof(PanelGrabAnchor).GetField("free",fields);var heldField=typeof(PanelGrabAnchor).GetField("heldRotation",fields);
            var originalFree=freeField.GetValue(anchor);var originalHeld=heldField.GetValue(anchor);
            try{freeField.SetValue(anchor,true);heldField.SetValue(anchor,Quaternion.Euler(25,47,55));anchor.ResetFacing();Settle();Need(Vector3.Dot(anchor.transform.up,Vector3.up)>.99999f,"restored free panel kept a sideways button baseline");}
            finally{freeField.SetValue(anchor,originalFree);heldField.SetValue(anchor,originalHeld);camera.transform.rotation=originalHeadRotation;}
            workspace.transform.position=Vector3.zero;camera.transform.position=new Vector3(0,1.65f,0);anchor.ReloadSavedOffset();anchor.ResetFacing();Tick();
        }

        static void VerifyRoutedSourceClicks(WorkspacePresenter presenter,ReplayWorkspacePanels browser,PanelWindowController window,RerunTheme theme)
        {
            const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
            var previous=presenter.WorkspacePanels;var previousNavigation=presenter.NavigationMenu;var previousMode=InteractionModeSettings.Mode;
            var input=browser.gameObject.AddComponent<TimelinePointerInput>();input.enabled=false;input.presenter=presenter;
            var frame=browser.Chrome.transform;
            frame.position=presenter.view.transform.position+new Vector3(-.6f,-.1f,1.2f);
            frame.rotation=Quaternion.identity;frame.localScale=Vector3.one*.000625f;
            frame.GetComponent<Canvas>().enabled=true;frame.GetComponent<CanvasGroup>().alpha=1;
            typeof(PanelWindowController).GetField("standalone",flags).SetValue(browser.Chrome.GetComponent<PanelWindowController>(),true);
            Set(presenter,"WorkspacePanels",browser);
            var icons=(List<Image>)typeof(ReplayWorkspacePanels).GetField("visibilityIcons",flags).GetValue(browser);
            var fills=(List<RoundedPanelGraphic>)typeof(ReplayWorkspacePanels).GetField("rowFills",flags).GetValue(browser);
            var row=browser.SourceRowRect(0);var label=new Vector2(row.x+180,row.center.y);var icon=new Vector2(row.x+32,row.center.y);
            var wrist=presenter.view.transform.position+new Vector3(-.15f,-.3f,.35f);
            double sampledSeconds=0;
            Ray Aim(Vector2 point)=>new Ray(wrist,(frame.TransformPoint(point)-wrist).normalized);
            void Frame(Vector2 point,bool held,bool tracked=true)
            {
                var aim=Aim(point);
                // Production pitches in the palm frame. Invert that same local
                // rotation, including its right axis, for off-axis UI targets.
                var palm=Quaternion.LookRotation(aim.direction,Vector3.up)*Quaternion.AngleAxis(-TimelinePointerInput.HandLaserPitchDegrees,Vector3.right);
                var hand=new TimelinePointerInput.SimulatedPointer{Tracked=tracked,Held=held,Position=wrist,Right=palm*Vector3.right,
                    Ray=new Ray(aim.origin,palm*Vector3.forward)};
                sampledSeconds+=.15; // Isolate routing geometry from the separately tested temporal filter.
                input.SimulatePointerFrame(hand,default,true,Aim(browser.SourceRowRect(1).center),sampledSeconds);
            }
            void Admit()
            {
                Canvas.ForceUpdateCanvases();
                foreach(var guard in browser.GetComponentsInChildren<ButtonActivationGuard>(true))
                {
                    if(!Application.isPlaying)EditModeLifecycle.Invoke(guard,"OnEnable");
                    Invoke(guard,"LateUpdate");
                    typeof(ButtonActivationGuard).GetField("appeared",flags).SetValue(guard,Time.realtimeSinceStartupAsDouble-1);
                }
            }
            void Visible(bool visible,string message)
            {
                Need(browser.SourceVisible(1)==visible&&!browser.SourceVisible(2),message+" source membership");
                Need(window.SourceContentVisible==visible,message+" rendered table admission");
                Need(visible||!window.GetComponent<MotionSystem>().requested,message+" hidden table retained render request");
                Need(icons[0].sprite==theme.Icon(visible?PanelIcon.Visible:PanelIcon.Hidden),message+" rendered eye icon");
            }
            try
            {
                InteractionModeSettings.Mode=InteractionMode.Both;
                Frame(label,false);Admit();
                Need(input.LastSource==3&&input.LastTargetKind==3,"hand source did not route to the recorded-entity browser");
                Need(browser.RaycastDistance(input.LastRay,out var labelDistance)&&
                    browser.SourceRowRect(0).Contains((Vector2)frame.InverseTransformPoint(input.LastRay.GetPoint(labelDistance))),
                    "production palm ray did not intersect the expected source row before pinch");
                // Real routed hand frames include pinch jitter; eye hover stays on another row.
                foreach(float jitter in new[]{-25f,25f})
                {
                    Frame(label,true);Need(browser.Captured&&input.LastTargetKind==3&&!input.EyeGestureActive,"source row did not capture its hand pinch");
                    Frame(label+Vector2.up*jitter,true);Frame(label,false);
                    Visible(jitter>0,"label pinch with sub-drag jitter");
                }
                Frame(icon,true);Frame(icon,false);Visible(false,"eye-icon pinch");
                Frame(icon,true);Frame(icon,false);Visible(true,"eye-icon restore");
                // Introduce the real wrist navigation surface across an existing
                // source capture. The original owner must receive its release.
                var navigation=browser.gameObject.AddComponent<AppNavigationPanel>();
                navigation.Initialize(theme,presenter.view,()=>false,()=>{throw new InvalidOperationException("Captured source pinch activated wrist navigation");});
                Set(presenter,"NavigationMenu",navigation);
                Frame(label,true);
                var surface=typeof(AppNavigationPanel).GetField("left",flags).GetValue(navigation);
                var surfaceFlags=flags|BindingFlags.Public;var surfaceType=surface.GetType();
                surfaceType.GetField("Visible",surfaceFlags).SetValue(surface,true);
                var navigationRoot=(Transform)surfaceType.GetField("Root",surfaceFlags).GetValue(surface);
                navigationRoot.position=Aim(label).GetPoint(.3f);navigationRoot.rotation=Quaternion.identity;
                var reveal=(PanelReveal)surfaceType.GetField("Reveal",surfaceFlags).GetValue(surface);
                reveal.SetVisible(true);reveal.Apply(90,1);navigationRoot.localScale=Vector3.one*(.024f/90);
                // Reveal is top anchored; place it after applying its geometry.
                navigationRoot.position=Aim(label).GetPoint(.3f);
                Need(navigation.RaycastDistance(Aim(label),out _),"navigation-overlap fixture missed its real surface");
                Frame(label,true);Frame(label,false);
                Need(!browser.Captured,"overlapping navigation swallowed the source release");Visible(false,"source release through navigation overlap");
                Set(presenter,"NavigationMenu",previousNavigation);UnityEngine.Object.DestroyImmediate(navigation);
                Frame(icon,true);Frame(icon,false);Visible(true,"restore after navigation overlap");
                foreach(float drag in new[]{-80f,80f})
                {
                    Frame(label,true);Frame(label+Vector2.up*drag,true);Frame(label,false);
                    Visible(true,"deliberate scroll at list boundary must cancel click");
                }
                ButtonActivationGuard.Rearm(fills[0]);
                var rowGuard=fills[0].GetComponent<ButtonActivationGuard>();
                Need(!rowGuard.Admitted,"rearmed row was already admitted");
                Need(ButtonActivationGuard.Blocks(Aim(label),input.NearestUiDistance(Aim(label))),"unadmitted row did not block its actual hand ray");
                Frame(label,true);Need(input.WaitingForInputRelease&&!browser.Captured,"early row pinch bypassed admission or captured");Frame(label,false);
                Visible(true,"newly visible row rejects early press");Admit();
                Frame(label,true);Frame(label,false);Visible(false,"fresh press after admission");
                Frame(label,true);Frame(label,true,false);Frame(label,false);Visible(false,"tracking loss cancels pending toggle");
                Frame(label,true);Frame(label,false);Visible(true,"fresh pinch after tracking recovery");
                Debug.Log("RERUN_XR_ROUTED_SOURCE_CLICK_PASS hand label and eye icon, +/- pinch jitter, bounded scroll, admission, tracking cancellation, actual table and icon visibility");
            }
            finally
            {
                input.EndSimulatedPointerFrames();UnityEngine.Object.DestroyImmediate(input);
                Set(presenter,"WorkspacePanels",previous);Set(presenter,"NavigationMenu",previousNavigation);InteractionModeSettings.Mode=previousMode;
            }
        }
        static void VerifySourceVisibility(WorkspacePresenter presenter,MotionSystem workspace,TablePanelRenderer table,PanelWindowController window,RerunTheme theme)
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
            VerifyRoutedSourceClicks(presenter,browser,window,theme);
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
                var chromeFlags=BindingFlags.Instance|BindingFlags.NonPublic;
                var dragGraphic=(Graphic)typeof(PanelWindowController).GetField("drag",chromeFlags).GetValue(window);
                var leftGraphic=(Graphic)typeof(PanelWindowController).GetField("left",chromeFlags).GetValue(window);
                var chromePointers=new[]{
                    new ControlHover.Pointer(At(table.transform,window.MoveRect.center),false,float.PositiveInfinity),
                    new ControlHover.Pointer(At(table.transform,window.LeftResizeRect.center),false,float.PositiveInfinity)
                };
                PanelWindowController.UpdateHover(chromePointers);
                Need(dragGraphic.color==theme.hover&&leftGraphic.color==theme.hover,
                    "different pointers did not simultaneously highlight the move and resize handles");
                PanelWindowController.UpdateHover(new[]{
                    new ControlHover.Pointer(At(table.transform,window.MoveRect.center),false,float.PositiveInfinity,.5f),
                    new ControlHover.Pointer(At(table.transform,window.LeftResizeRect.center),false,float.PositiveInfinity,1)
                });
                Need(dragGraphic.color==ControlHover.Blend(theme.textSubdued,theme.hover,.5f)&&leftGraphic.color==theme.hover,
                    "eye chrome hover was not half strength beside a full hand hover");
                PanelWindowController.UpdateHover(new[]{
                    new ControlHover.Pointer(At(table.transform,window.MoveRect.center),false,float.PositiveInfinity,.5f),
                    new ControlHover.Pointer(At(table.transform,window.MoveRect.center),false,float.PositiveInfinity,1)
                });
                Need(dragGraphic.color==theme.hover,"same-target hand hover was weakened by eye hover");
                PanelWindowController.UpdateHover(At(table.transform,window.MoveRect.center),float.PositiveInfinity);
                Need(dragGraphic.color==theme.hover&&leftGraphic.color!=theme.hover,
                    "single-pointer chrome update retained a stale handle highlight");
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
                VerifyClosingReveal(window,driver);VerifySourceVisibility(presenter,workspace,table,window,theme);VerifySourceResetOwnership(window,driver);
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
                bool hadInteractionMode=PlayerPrefs.HasKey("rerunxr.interactionMode");
                int savedInteractionMode=PlayerPrefs.GetInt("rerunxr.interactionMode",0);
                try
                {
                    InteractionModeSettings.Mode=InteractionMode.Both;
                    foreach(var mode in new[]{InteractionMode.HandControllerOnly,InteractionMode.EyePinchOnly,InteractionMode.Both})
                    {
                        wizard.ShowSettings();
                        Need(wizard.TryControlRect("interaction-mode",out var selector),"interaction selector missing");
                        var selectorRay=At(wizard.transform,selector.center);
                        int navigationDepth=((System.Collections.ICollection)typeof(ConnectWizard).GetField("navigation",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(wizard)).Count;
                        Need(wizard.Pointer(selectorRay,true,true),"interaction cycle failed");
                        Need(wizard.Page=="settings"&&InteractionModeSettings.Mode==mode,"interaction button cycle order or persistence differs");
                        Need(((System.Collections.ICollection)typeof(ConnectWizard).GetField("navigation",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(wizard)).Count==navigationDepth,"interaction cycle changed navigation history");
                        foreach(var choice in new[]{InteractionMode.Both,InteractionMode.HandControllerOnly,InteractionMode.EyePinchOnly})Need(!wizard.TryControlRect("interaction-mode-"+(int)choice,out _),"interaction submenu remains");
                        wizard.Release();
                    }
                }
                finally
                {
                    InteractionModeSettings.Mode=Enum.IsDefined(typeof(InteractionMode),savedInteractionMode)
                        ?(InteractionMode)savedInteractionMode:InteractionMode.Both;
                    if(hadInteractionMode)PlayerPrefs.SetInt("rerunxr.interactionMode",savedInteractionMode);
                    else PlayerPrefs.DeleteKey("rerunxr.interactionMode");
                    PlayerPrefs.Save();
                }
                try { VerifyPointerOwnership(pointer,wizard); }
                finally
                {
                    InteractionModeSettings.Mode=Enum.IsDefined(typeof(InteractionMode),savedInteractionMode)
                        ?(InteractionMode)savedInteractionMode:InteractionMode.Both;
                    if(hadInteractionMode)PlayerPrefs.SetInt("rerunxr.interactionMode",savedInteractionMode);
                    else PlayerPrefs.DeleteKey("rerunxr.interactionMode");
                    PlayerPrefs.Save();
                    pointer.CancelCapturedInput();
                    pointer.SubmitRay(default,false);
                }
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
