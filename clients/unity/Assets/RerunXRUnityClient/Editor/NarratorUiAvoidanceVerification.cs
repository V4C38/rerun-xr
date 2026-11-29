#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using RerunXR.Presentation.Connectivity;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;

namespace RerunXR.Spikes.Editor
{
    public static class NarratorUiAvoidanceVerification
    {
        static void Need(bool value,string text){if(!value)throw new InvalidOperationException("Narrator UI clearance: "+text);}
        public static void Run(){try{Verify();EditorApplication.Exit(0);}catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}}
        static JObject VerifyReservedRoute(Camera camera){
            var savedPosition=camera.transform.position;var savedRotation=camera.transform.rotation;var owner=new GameObject("Reserved route geometry fixture");var panel=new GameObject("Future pixel panel");panel.transform.SetParent(owner.transform,false);
            try{
                var start=new Vector3(0,1.5f,1.15f);camera.transform.SetPositionAndRotation(start-new Vector3(-.42f,-.13f,1.25f),Quaternion.identity);
                var motion=new NarratorPlacement();var current=motion.Resolve(camera,null,0);Need(Vector3.Distance(current,start)<.00001f,"route fixture spawn mismatch");
                var solver=new NarratorUiAvoidance();solver.SetGroup(new Vector2(.36f,.10746f),true);solver.Reserve(panel.transform,new Rect(-.35f,-.25f,.7f,.5f),Matrix4x4.TRS(new Vector3(0,1.3f,2),Quaternion.identity,Vector3.one),true);solver.Refresh(owner.transform,null,null);
                var goal=new Vector3(.12f,.85f,1);float radius=NarratorOrbPresenter.ReservedClearanceRadius;Need(!solver.RevealReady(panel.transform,current,current,radius),"a nearer group admitted paint over a future UI panel at another depth");bool revealed=false;float revealAt=-1;var velocity=motion.TravelVelocity;
                for(int frame=0;frame<1800;frame++){
                    solver.Refresh(owner.transform,null,null);var safe=solver.Resolve(goal,radius);var route=solver.Route(current,safe,radius);bool ready=solver.RevealReady(panel.transform,current,route,radius);
                    if(ready&&!revealed){revealed=true;revealAt=frame/60f;}
                    var previous=current;current=motion.Resolve(camera,goal,1f/60,true,1,route);
                    Need(Vector3.Distance(current,previous)<=NarratorPlacement.CalmMaximumSpeed/60+.00001f,"reserved UI route snapped");Need((motion.TravelVelocity-velocity).magnitude*60<=NarratorPlacement.CalmMaximumAcceleration+.001f,"reserved UI route exceeded acceleration bound");velocity=motion.TravelVelocity;
                    if(revealed)Need(solver.IsClear(current,radius),"a visible UI panel was crossed during bounded route travel");
                    camera.transform.SetPositionAndRotation(savedPosition+Vector3.right*Mathf.Sin(frame*.03f),Quaternion.Euler(frame%30,frame%80,0));
                }
                Need(revealed&&Vector3.Distance(current,goal)<.003f,"reserved UI did not finish: revealed="+revealed+", revealAt="+revealAt+", current="+current+", goal="+goal+", distance="+Vector3.Distance(current,goal));
                return new JObject{["result"]="passed",["initial_normal_separation_m"]=.85f,["nearer_group_rejected_ui_paint"]=true,["revealed_after_seconds"]=revealAt,["bounded_world_route"]=true,["no_visible_surface_crossing"]=true,["eventual_destination_reached"]=true};
            }finally{UnityEngine.Object.DestroyImmediate(owner);camera.transform.SetPositionAndRotation(savedPosition,savedRotation);}
        }
        static JObject VerifyRecordingColumn(Camera camera){
            var root=new GameObject("Reserved recording column fixture");var theme=ScriptableObject.CreateInstance<RerunTheme>();var workspace=root.AddComponent<MotionSystem>();workspace.theme=theme;
            var solver=new NarratorUiAvoidance();solver.SetGroup(new Vector2(.36f,.12f),true);
            const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
            var panels=new List<PanelGrabAnchor>();var frames=new List<RectTransform>();
            try{
                for(int i=0;i<2;i++){
                    var node=new GameObject("Presented right column "+i,typeof(RectTransform),typeof(Canvas),typeof(Image));node.transform.SetParent(root.transform,false);var rect=node.GetComponent<RectTransform>();rect.sizeDelta=new Vector2(400,300);rect.localScale=Vector3.one*.001f;rect.position=new Vector3(.6f,1+i*.45f,1.2f);node.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;
                    var driver=node.AddComponent<MotionSystem>();driver.theme=theme;driver.ConfigureChoreography(MotionRole.Panel);driver.SetFullPose(rect.position,rect.rotation,.001f);
                    var panel=node.AddComponent<PanelGrabAnchor>();typeof(PanelGrabAnchor).GetField("workspace",flags).SetValue(panel,workspace);typeof(PanelGrabAnchor).GetField("motion",flags).SetValue(panel,driver);typeof(PanelGrabAnchor).GetField("TargetVisible",flags).SetValue(panel,true);typeof(PanelGrabAnchor).GetProperty("Seat").SetValue(panel,PanelSeat.Auxiliary);
                    panels.Add(panel);frames.Add(rect);solver.Reserve(rect,new Rect(-220,-200,440,400),rect.localToWorldMatrix,true);
                    // Actual presented chrome extends beyond the body.
                    var chrome=new GameObject("Actual window chrome extent",typeof(RectTransform),typeof(Image)).GetComponent<RectTransform>();chrome.SetParent(rect,false);chrome.sizeDelta=new Vector2(440,400);
                }
                Check("presented-column",false);
                foreach(var frame in frames){frame.position+=new Vector3(.2f,.1f,0);frame.localScale*=1.3f;solver.Reserve(frame,new Rect(-220,-200,440,400),frame.localToWorldMatrix,true);}Check("moved-resized-column",false);
                foreach(var frame in frames)frame.GetComponent<Canvas>().enabled=false;Check("loading-column",true);
                foreach(var frame in frames){frame.gameObject.SetActive(false);solver.Reserve(frame,new Rect(-220,-200,440,400),frame.localToWorldMatrix,false);}Check("temporarily-hidden-column",true);
                return new JObject{["result"]="passed",["presented_and_reserved_chrome_included"]=true,["column_mid_height"]=true,["movement_resize_loading_hiding"]=true,["head_pose_independent"]=true,["gap_mm"]=25};
                void Check(string label,bool reserved){
                    solver.Refresh(root.transform,null,null);Need(solver.TryRecordingAnchor(workspace,out _,out var anchor,out var right,out _),label+" lost recording slot");
                    float edge=float.NegativeInfinity,bottom=float.PositiveInfinity,top=float.NegativeInfinity;
                    foreach(var frame in frames)for(int corner=0;corner<4;corner++){var point=frame.TransformPoint(new Vector3((corner&1)==0?-220:220,(corner&2)==0?-200:200,0));edge=Mathf.Max(edge,Vector3.Dot(point,right));bottom=Mathf.Min(bottom,point.y);top=Mathf.Max(top,point.y);}
                    Need(Mathf.Abs(anchor.y-(bottom+top)*.5f)<.00001f,label+" sphere not vertically centered on column");Need(Mathf.Abs(Vector3.Dot(anchor,right)-edge-.18f-NarratorUiAvoidance.Gap)<.00001f,label+" wrong full-group right clearance");
                    var savedPosition=camera.transform.position;var savedRotation=camera.transform.rotation;camera.transform.SetPositionAndRotation(savedPosition+Vector3.left*.3f,Quaternion.Euler(35,70,20));solver.Refresh(root.transform,null,null);Need(solver.TryRecordingAnchor(workspace,out _,out var moved,out _,out _)&&Vector3.Distance(moved,anchor)<.00001f,label+" target followed head");camera.transform.SetPositionAndRotation(savedPosition,savedRotation);
                }
            }finally{UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(theme);}
        }
        static void Verify()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            string output=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"narrator-ui-clearance");Directory.CreateDirectory(output);
            var cameraNode=new GameObject("UI clearance camera",typeof(Camera));cameraNode.tag="MainCamera";var camera=cameraNode.GetComponent<Camera>();camera.enabled=false;camera.fieldOfView=60;camera.aspect=1.6f;camera.nearClipPlane=.01f;camera.farClipPlane=10;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.04f,.05f,.065f);
            var root=new GameObject("Actual narrator and menu surfaces");var theme=ScriptableObject.CreateInstance<RerunTheme>();var owner=root.AddComponent<WorkspacePresenter>();owner.enabled=false;owner.theme=theme;owner.view=camera;
            var narrator=root.AddComponent<NarratorCoordinator>();typeof(WorkspacePresenter).GetProperty("AssistantNarrator").SetValue(owner,narrator);narrator.Initialize(owner);
            var menuNode=new GameObject("Actual application menu",typeof(RectTransform));menuNode.transform.SetParent(root.transform,false);var menu=menuNode.AddComponent<ConnectWizard>();menu.Initialize(theme,(_,__)=>Task.CompletedTask);menu.ConfigureSettings(()=>false,_=>{},()=>true,_=>{},()=>{},()=>{},()=>"UI clearance regression");typeof(WorkspacePresenter).GetProperty("ConnectionWizard").SetValue(owner,menu);
            var browserNode=new GameObject("Actual recorded entities");browserNode.transform.SetParent(root.transform,false);var browser=browserNode.AddComponent<ReplayWorkspacePanels>();browser.enabled=false;browser.Initialize(theme);
            browser.Apply(new JObject{["views"]=new JArray()},new JObject{["store_id"]="ui-clearance",["entities"]=new JArray(new JObject{["entity_idx"]=7,["path"]="/world/prior_map"},new JObject{["entity_idx"]=9,["path"]="/world/robot"})},new[]{new SceneEntity{entity_idx=7,view_id=0,kind="points"},new SceneEntity{entity_idx=9,view_id=0,kind="points"}});
            var target=new RenderTexture(1440,900,24);target.Create();camera.targetTexture=target;var pixels=new Texture2D(1440,900,TextureFormat.RGB24,false);var results=new JArray();
            try{
                var columnReport=VerifyRecordingColumn(camera);File.WriteAllText(Path.Combine(output,"recording-column.json"),columnReport.ToString());
                var reservedRoute=VerifyReservedRoute(camera);File.WriteAllText(Path.Combine(output,"reserved-route.json"),reservedRoute.ToString());
                var motionReport=NarratorMotionVerification.Verify(camera);File.WriteAllText(Path.Combine(output,"world-motion.json"),motionReport.ToString());
                // Spawn is a one-time initialization, not an integrated movement
                // from the uninitialized renderer's parent origin. Establish and
                // verify that world anchor before any manual or avoidance sample.
                camera.transform.SetPositionAndRotation(new Vector3(.08f,1.3f,-2),Quaternion.Euler(12,18,4));
                narrator.AdvanceVisuals(0,0);var spawn=narrator.SpherePosition;
                Need(Vector3.Distance(spawn,camera.transform.TransformPoint(new Vector3(-.42f,-.13f,NarratorPlacement.ProjectionDepth)))<.00001f,"initial world spawn was not seeded once from the head");
                typeof(NarratorCoordinator).GetMethod("BeforeRender",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(narrator,null);Need(narrator.SpherePosition==spawn,"BeforeRender changed the initialized spawn");
                narrator.Coordinator.BeginListening();narrator.ShowStatus("Listening…");narrator.ShowTranscript("What am I seeing here?");
                foreach(string page in new[]{"home","settings","entities"})foreach(float depth in new[]{.75f,1.5f}){
                    camera.transform.SetPositionAndRotation(new Vector3(.08f,1.3f,-2),Quaternion.Euler(12,18,4));
                    menuNode.SetActive(page!="entities");browserNode.SetActive(page=="entities");
                    Transform frame;
                    if(page=="entities"){browser.ResizeBrowser(depth<1?new Vector2(1000,1440):new Vector2(1600,2400));frame=browser.Chrome.transform;frame.localScale=Vector3.one*.00035f;frame.GetComponent<CanvasGroup>().alpha=1;frame.GetComponent<Canvas>().enabled=true;}
                    else{if(page=="settings")menu.ShowSettings();else menu.ShowNormalHome();frame=menu.transform;frame.localScale=Vector3.one*.00054f;}
                    frame.SetPositionAndRotation(camera.transform.TransformPoint(.02f,.02f,depth),camera.transform.rotation*Quaternion.Euler(0,depth<1?-20:25,0));
                    RefreshWindows();narrator.BeginSpherePlacement();narrator.MoveSpherePlacement(frame.position);narrator.EndSpherePlacement();
                    Settle();
                    Check(page+"-"+depth,frame);
                    // Rendering may update an avoidance destination, never teleport
                    // the sphere. The bounded integrator then escapes the new obstacle.
                    frame.position=narrator.SpherePosition;frame.localScale*=1.2f;camera.transform.position+=new Vector3(.08f,.03f,0);
                    RefreshWindows();var beforeRender=narrator.SpherePosition;typeof(NarratorCoordinator).GetMethod("BeforeRender",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(narrator,null);Need(narrator.SpherePosition==beforeRender,"menu resize moved sphere during BeforeRender");Settle();Check(page+"-"+depth+"-moved-resized-before-render",frame);
                    if(page!="entities"){menu.CloseMenu();narrator.AdvanceVisuals(1f/90,0);Need(narrator.SphereRenderingReady,"closing menu hid the persistent sphere");}
                }
                File.WriteAllText(Path.Combine(output,"verification.json"),new JObject{["result"]="passed",["scope"]="Actual production menu/settings/entity browser, smooth world-space avoidance, settled geometry clearance, head invariance and no BeforeRender jumps",["checks"]=results,["hardware_verified"]=false}.ToString());Debug.Log("RERUN_XR_NARRATOR_UI_CLEARANCE_PASS");
            }finally{camera.targetTexture=null;target.Release();UnityEngine.Object.DestroyImmediate(pixels);UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(cameraNode);UnityEngine.Object.DestroyImmediate(theme);}
            void Settle(){var previous=narrator.SpherePosition;var body=(NarratorOrbPresenter)typeof(NarratorCoordinator).GetField("orb",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(narrator);var placement=(NarratorPlacement)typeof(NarratorOrbPresenter).GetField("placement",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(body);int stable=0;for(int i=0;i<2700;i++){narrator.AdvanceVisuals(1f/90,1);Need(Vector3.Distance(previous,narrator.SpherePosition)<=NarratorPlacement.CalmMaximumSpeed/90+.00002f,"avoidance snapped after initialization: frame="+i+", delta="+Vector3.Distance(previous,narrator.SpherePosition)+", before="+previous+", after="+narrator.SpherePosition);previous=narrator.SpherePosition;var goal=(Vector3)typeof(NarratorOrbPresenter).GetField("safeTarget",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(body);stable=Vector3.Distance(goal,previous)<.0001f&&placement.TravelVelocity.magnitude<.0001f?stable+1:0;if(stable>=12)return;}Need(false,"bounded world route failed to settle within30 seconds");}
            void RefreshWindows(){foreach(var window in new List<PanelWindowController>(PanelWindowController.Windows))if(window!=null)typeof(PanelWindowController).GetMethod("BeforeRender",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(window,null);}
            void Check(string name,Transform frame){
                Canvas.ForceUpdateCanvases();camera.Render();var active=RenderTexture.active;RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,target.width,target.height),0,0);pixels.Apply();RenderTexture.active=active;File.WriteAllBytes(Path.Combine(output,name+".png"),pixels.EncodeToPNG());
                Need(narrator.PlacementClear,"no legal settled world placement: "+name);float radius=narrator.SphereVisualRadius+NarratorOrbPresenter.DecorativeMotionRadius*narrator.SphereScale;
                var sphere=ProjectSphere(narrator.SpherePosition,radius);var caption=narrator.CaptionFrame;Rect? captionBounds=caption!=null?ProjectFrame(caption):null;int tested=0;
                var actualGraphics=new List<Graphic>(frame.GetComponentsInChildren<Graphic>());
                foreach(var window in PanelWindowController.Windows)if(window!=null&&window.Target!=null&&(window.Target==frame||window.Target.IsChildOf(frame))&&window.ControlFrame!=null)actualGraphics.AddRange(window.ControlFrame.GetComponentsInChildren<Graphic>());
                foreach(var graphic in actualGraphics){
                    if(!graphic.isActiveAndEnabled||graphic.canvas==null||!graphic.canvas.isActiveAndEnabled||graphic.color.a*graphic.canvasRenderer.GetInheritedAlpha()<=.01f)continue;
                    var bounds=ProjectFrame(graphic.rectTransform);if(bounds.width<=.00001f||bounds.height<=.00001f)continue;tested++;
                    var local=graphic.transform.InverseTransformPoint(narrator.SpherePosition);var area=graphic.rectTransform.rect;var closest=graphic.transform.TransformPoint(new Vector3(Mathf.Clamp(local.x,area.xMin,area.xMax),Mathf.Clamp(local.y,area.yMin,area.yMax),0));Need(Vector3.Distance(closest,narrator.SpherePosition)>radius,"sphere intersects actual UI plane in "+name);
                }
                Need(tested>5,"test did not exercise rendered production controls in "+name);var settled=narrator.SpherePosition;var savedPosition=camera.transform.position;var savedRotation=camera.transform.rotation;
                for(int head=0;head<60;head++){camera.transform.SetPositionAndRotation(savedPosition+new Vector3(.25f*Mathf.Sin(head*.1f),.12f,0),savedRotation*Quaternion.Euler(head*.5f,head*1.1f,head*.2f));narrator.AdvanceVisuals(1f/90,0);typeof(NarratorCoordinator).GetMethod("BeforeRender",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(narrator,null);Need(Vector3.Distance(settled,narrator.SpherePosition)<.0001f,"head-only translation/yaw/pitch moved settled sphere in "+name);}camera.transform.SetPositionAndRotation(savedPosition,savedRotation);
                results.Add(new JObject{["case"]=name,["visible_graphics_checked"]=tested,["world_geometry_clear"]=true,["head_translation_yaw_pitch_did_not_move_sphere"]=true,["avoidance_travel_bounded"]=true});
            }
            Rect ProjectFrame(RectTransform frame){var corners=new Vector3[4];frame.GetWorldCorners(corners);var min=Vector2.one*float.PositiveInfinity;var max=Vector2.one*float.NegativeInfinity;foreach(var point in corners){var q=(Vector2)camera.WorldToViewportPoint(point);min=Vector2.Min(min,q);max=Vector2.Max(max,q);}return Rect.MinMaxRect(min.x,min.y,max.x,max.y);}
            Rect ProjectSphere(Vector3 centre,float radius){var min=Vector2.one*float.PositiveInfinity;var max=Vector2.one*float.NegativeInfinity;for(int i=0;i<8;i++){var q=(Vector2)camera.WorldToViewportPoint(centre+new Vector3((i&1)==0?-radius:radius,(i&2)==0?-radius:radius,(i&4)==0?-radius:radius));min=Vector2.Min(min,q);max=Vector2.Max(max,q);}return Rect.MinMaxRect(min.x,min.y,max.x,max.y);}
        }
    }
}
#endif
