#if UNITY_EDITOR
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Deterministic production picker, stationary contour, confirmation and wrist controls. No device claims.</summary>
    public static class Go2DemoVerification
    {
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException("Go2 demo: "+message);}
        public static JObject ReadyState()=>new JObject{["type"]="go2_state",["source_generation"]=1UL,["ready"]=true,["reason"]="Ready",["costmap_path"]="/world/global_costmap",["offer_id"]=7UL,["offer_sample_time"]=123L,["outline_eligible"]=true,["motion_phase"]="stationary",["detector_status"]=new JObject{["available"]=true}};
        public static Matrix4x4 NativeRoomFromBase(Vector3 unityPosition){var value=Matrix4x4.zero;value.SetColumn(0,new Vector4(0,0,-1,0));value.SetColumn(1,new Vector4(-1,0,0,0));value.SetColumn(2,new Vector4(0,1,0,0));value.SetColumn(3,new Vector4(unityPosition.x,unityPosition.y,-unityPosition.z,1));return value;}
        public static Go2DemoSession CreateControls(List<JObject> sent=null){var controls=new Go2DemoSession((value,_)=>{sent?.Add(JObject.FromObject(value));return Task.CompletedTask;});controls.Negotiate(JObject.Parse("{extensions:['go2_demo']}"));controls.ReceiveState(ReadyState());controls.SetLocalTrackingValidAsync(true,CancellationToken.None).GetAwaiter().GetResult();return controls;}
        public static void Run()
        {
            var output=Environment.GetEnvironmentVariable("RERUN_XR_GO2_OUTPUT")??Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")??throw new InvalidOperationException("External builds required"),"go2-demo-unity");Directory.CreateDirectory(output);
            GameObject root=null,cameraRoot=null;RerunTheme theme=null;RenderTexture target=null;Go2DemoSession controls=null;
            try
            {
                VerifyInitialFrontPresentation();
                var corners=new[]{new Vector3(0,0,0),new Vector3(1,0,0),new Vector3(1,1,0),new Vector3(0,1,0)};var tile=new MeshTile(MeshFrame(corners));
                var entity=new SceneEntity{view_id=0,entity_idx=1,kind="mesh",Parameters=new JObject{["entity_path"]="/world/global_costmap",["view_origin"]="/offset",["view_coordinates"]="RDF",["view_from_root"]=new JArray(1,0,0,0,1,0,0,0,1,-5,0,0)}};
                var scene=Matrix4x4.TRS(new Vector3(.4f,1,2),Quaternion.Euler(45,32,9),Vector3.one*.24f);var rootFromGeometry=Matrix4x4.Translate(new Vector3(5,0,0));var expected=new Vector3(.25f,.4f,0);var world=scene.MultiplyPoint3x4(rootFromGeometry.MultiplyPoint3x4(expected));var normal=scene.MultiplyVector(Vector3.forward).normalized;var ray=new Ray(world+normal,-normal);
                var draw=new PickDraw{Entity=entity,Kind=PickPrimitiveKind.Mesh,Mesh=tile,Texture=Texture2D.whiteTexture,Scene=scene,RootFromGeometry=rootFromGeometry};
                var lidar=new PickDraw{Entity=new SceneEntity{Parameters=new JObject{["entity_path"]="/world/lidar"}},Kind=PickPrimitiveKind.Point};
                Need(Go2CostmapPicker.TryPickDraws(new[]{lidar,draw},"/world/global_costmap",ray,out var hit),"costmap missed behind visible LiDAR");Need(Vector3.Distance(new Vector3((float)hit.Position[0],(float)hit.Position[1],(float)hit.Position[2]),expected)<.0001f,"map placement/scale/view-origin was not removed exactly once");
                Need(!Go2CostmapPicker.TryPickDraws(new[]{draw},"/other",ray,out _),"wrong source accepted");draw.Texture=null;Need(!Go2CostmapPicker.TryPickDraws(new[]{draw},"/world/global_costmap",ray,out _),"unresident texture admitted");Need(!Go2CostmapPicker.TryQuad(new Ray(Vector3.up,Vector3.right),corners,out _,out _),"parallel ray admitted");Need(!Go2CostmapPicker.TryQuad(new Ray(new Vector3(2,2,1),Vector3.back),corners,out _,out _),"outside quad admitted");
                root=new GameObject("Go2 production software fixture");cameraRoot=new GameObject("Go2 software head");var camera=cameraRoot.AddComponent<Camera>();camera.enabled=false;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.025f,.04f,.06f);camera.transform.position=new Vector3(0,1.5f,0);camera.transform.LookAt(new Vector3(0,1.1f,1));camera.fieldOfView=65;camera.nearClipPlane=.02f;target=new RenderTexture(1280,720,24);target.Create();camera.targetTexture=target;
                theme=ScriptableObject.CreateInstance<RerunTheme>();var sent=new List<JObject>();controls=CreateControls(sent);
                var outline=root.AddComponent<Go2RobotOutlinePresenter>();outline.Initialize(null,controls);outline.SetTrackingGeneration(1);outline.SetMotionBlocked(false);var robot=NativeRoomFromBase(new Vector3(0,1.1f,1.1f));
                Need(outline.ApplyObservation(robot,Time.realtimeSinceStartupAsDouble,1,1)&&outline.Eligible,"fresh stationary sighting rejected");Go2OutlineShaderVerification.Prepare(outline);Need(outline.ApplyObservation(robot,Time.realtimeSinceStartupAsDouble,1,1),"fresh sighting after shader preparation failed");var stable=outline.WorldFromBase;Need(Vector3.Distance(stable.MultiplyPoint3x4(Vector3.zero),new Vector3(0,1.1f,1.1f))<1e-6,"FLU/OpenXR/Unity base origin differs");
                var map=root.transform;map.localScale=Vector3.one*.01f;map.position=new Vector3(5,0,0);Need(outline.WorldFromBase==stable,"movable map altered physical outline");outline.SendMessage("LateUpdate");Capture(camera,target,Path.Combine(output,"stationary-outline.png"));var contourPixels=Go2OutlineShaderVerification.VerifyProductionCapture(Path.Combine(output,"stationary-outline.png"));
                var stereoProof=Go2OutlineShaderVerification.VerifyStereo(outline,camera,output);File.WriteAllText(Path.Combine(output,"stereo-verification.json"),stereoProof.ToString());
                Need(outline.ApplyObservation(robot,Time.realtimeSinceStartupAsDouble,1,1),"fresh sighting after stereo render failed");camera.transform.position+=Vector3.right*.2f;camera.transform.LookAt(new Vector3(0,1.1f,1.1f));Need(outline.WorldFromBase==stable,"head movement changed robot room pose");outline.SendMessage("LateUpdate");Capture(camera,target,Path.Combine(output,"stationary-outline-head-moved.png"));
                outline.SetMotionBlocked(true);Need(!outline.Eligible,"submission did not suppress outline");outline.SetMotionBlocked(false);Need(!outline.Eligible,"old observation returned after stopping");Need(!outline.ApplyObservation(robot,Time.realtimeSinceStartupAsDouble-1,1,1),"delayed camera result accepted");Need(!outline.ApplyObservation(robot,Time.realtimeSinceStartupAsDouble,2,1),"source mismatch accepted");Need(outline.ApplyObservation(robot,Time.realtimeSinceStartupAsDouble,1,1),"fresh reacquisition failed");
                root.transform.SetPositionAndRotation(Vector3.zero,Quaternion.identity);root.transform.localScale=Vector3.one;
                var nav=root.AddComponent<Go2NavigationPresentation>();nav.Initialize(theme,camera,controls);controls.CandidateAsync(7,0,"/world/global_costmap","/offset",123,new[]{0d,0d,0d},CancellationToken.None).GetAwaiter().GetResult();controls.ReceiveResult(new JObject{["request_id"]=sent.Last()["request_id"],["ok"]=true,["candidate_id"]="software-candidate",["expires_in_ms"]=10000});
                nav.PresentMarker(new Vector3(0,.85f,1.0f),Vector3.up,.4f,true);nav.SendMessage("LateUpdate");outline.SendMessage("LateUpdate");Capture(camera,target,Path.Combine(output,"destination-confirm-cancel.png"));var confirmProof=VerifyControls(nav,camera,Path.Combine(output,"destination-confirm-cancel.png"),true);
                int confirmed=0;nav.ConfirmRequested+=()=>confirmed++;var rect=root.GetComponentsInChildren<RectTransform>().First(t=>t.name=="Go2 navigation confirmation");var confirmPoint=rect.TransformPoint(new Vector3(-120,-35,0));var confirmRay=new Ray(confirmPoint-rect.forward*.3f,rect.forward);Need(nav.RaycastDistance(confirmRay,out _),"Confirm production ray missed");nav.Pointer(confirmRay,true,true);nav.Pointer(confirmRay,false,true);Need(confirmed==1,"held Confirm repeated activation");nav.Pointer(confirmRay,false,false);
                var foreign=ReadyState();foreign["motion_phase"]="reacquiring";foreign["backend"]=new JObject{["nav"]=new JObject{["state"]="following_path"},["interaction"]=new JObject{["active_goal"]=new JObject{["pose"]=new JArray(1,2,0,0)}}};controls.ReceiveState(foreign);outline.SetMotionBlocked(true);Need(!outline.Eligible,"foreign motion did not suppress the isolated outline presenter");nav.SendMessage("LateUpdate");
                Need(controls.Phase==Go2CandidatePhase.Frozen&&!controls.CanPlan&&nav.GetComponentsInChildren<Text>(true).First(t=>t.name=="Go2 navigation status").text==Go2DemoStatusCopy.Message("Robot moving"),"foreign motion retained a misleading confirmation status");
                CaptureUiOnly(nav,camera,target,Path.Combine(output,"navigation-foreign-motion.png"));var foreignProof=VerifyControls(nav,camera,Path.Combine(output,"navigation-foreign-motion.png"),true,false);
                controls.CancelAsync(CancellationToken.None).GetAwaiter().GetResult();nav.ClearMarker();outline.SetMotionBlocked(true);Need(!outline.Eligible,"moving Stop-control capture retained an eligible outline");nav.SendMessage("LateUpdate");CaptureUiOnly(nav,camera,target,Path.Combine(output,"navigation-stop.png"));var stopProof=VerifyControls(nav,camera,Path.Combine(output,"navigation-stop.png"),false);File.WriteAllText(Path.Combine(output,"control-visibility.json"),new JObject{["confirm_cancel"]=confirmProof,["foreign_motion"]=foreignProof,["stop"]=stopProof}.ToString());
                controls.ReceiveState(ReadyState());outline.SetMotionBlocked(false);Need(!outline.Eligible,"clearing motion suppression revived a pre-motion observation");Need(outline.ApplyObservation(robot,Time.realtimeSinceStartupAsDouble,1,1)&&outline.Eligible,"restored stationary fixture requires a fresh qualified observation");
                VerifyOverlayPriority(nav,controls,sent);
                var resumeProof=VerifyResume(nav,outline,controls,sent,camera,target,output,robot);
                var menu=root.AddComponent<AppNavigationPanel>();menu.Initialize(theme,camera,()=>false,()=>{},null,()=>true);int toggled=0;menu.ConfigureWorkspaceToggle(()=>true,()=>false,()=>toggled++);var hudReveal=menu.transform.Find("Screen menu").GetComponent<PanelReveal>();hudReveal.SetVisible(true);hudReveal.Apply(60,1);menu.SendMessage("LateUpdate");// Find HUD by production name below.
                var hud=root.GetComponentsInChildren<RectTransform>().First(t=>t.name=="Screen menu");var togglePoint=hud.TransformPoint(new Vector3(110,0,0));var toggleRay=new Ray(togglePoint-hud.forward*.2f,hud.forward);Need(menu.RaycastDistance(toggleRay,out _),"adjacent workspace toggle has no hit");menu.Pointer(toggleRay,true,true);menu.Pointer(toggleRay,false,false);Need(toggled==1,"workspace wrist toggle routed to gear");
                Capture(camera,target,Path.Combine(output,"wrist-workspace-toggle.png"));
                File.WriteAllText(Path.Combine(output,"verification.json"),JsonConvert.SerializeObject(new{result="passed",actual_dimOS_mesh3d_quad=true,lidar_cannot_intercept=true,source_and_residency_gates=true,workspace_transform_removed_once=true,room_outline_independent=true,fresh_reacquisition=true,production_outline_pixels=contourPixels,instanced_stereo_layers=2,production_confirmation_pointer=true,adjacent_toggle=true,
                    caption_pixels_verified=true,caption_bounds_within_controls=true,visible_controls_nonoverlapping=true,inactive_control_graphics_hidden=true,
                    confirm_caption_pixels=(int)confirmProof["Confirm"]["caption_pixels"],cancel_caption_pixels=(int)confirmProof["Cancel"]["caption_pixels"],stop_caption_pixels=(int)stopProof["Stop"]["caption_pixels"],
                    stop_control_visible_while_robot_moving=true,foreign_motion_uses_authoritative_status=true,foreign_confirm_disabled=true,foreign_cancel_visible=true,foreign_motion_outline_suppressed=true,fresh_observation_required_after_motion=true,
                    initial_complete_live_front_admitted=true,latest_scene_acknowledgement_separate=true,late_geometry_fit_preserves_hidden=true,costmap_overlay_priority_verified=true,clear_costmap_ray_plans_once=true,
                    foreign_motion_capture="navigation-foreign-motion.png",moving_control_captures_ui_only=true,explicit_resume_hidden_accessible=true,resume_stop_distinct_nonoverlapping=true,resume_single_use=true,latched_outline_requires_fresh_observation=true,resume_visibility=resumeProof,control_visibility=new JObject{["confirm_cancel"]=confirmProof,["foreign_motion"]=foreignProof,["stop"]=stopProof},hardware_verified=false},Formatting.Indented));
                Debug.Log("RERUN_XR_GO2_DEMO_PASS");EditorApplication.Exit(0);
            }
            catch(Exception error){File.WriteAllText(Path.Combine(output,"verification.json"),JsonConvert.SerializeObject(new{result="failed",error=error.ToString(),hardware_verified=false},Formatting.Indented));Debug.LogException(error);EditorApplication.Exit(1);}
            finally{controls?.Dispose();if(root!=null)UnityEngine.Object.DestroyImmediate(root);if(cameraRoot!=null)UnityEngine.Object.DestroyImmediate(cameraRoot);if(target!=null){target.Release();UnityEngine.Object.DestroyImmediate(target);}if(theme!=null)UnityEngine.Object.DestroyImmediate(theme);}
        }
        static JObject ResumeState(ulong sequence,bool canResume=true,string stopId="ui-stop")
        {
            var state=ReadyState();state["backend"]=new JObject{["connected"]=true,["generation"]=1UL,["safety_sequence"]=sequence,["safety"]=new JObject{["stopped"]=true,["can_resume"]=canResume,["stop_id"]=stopId},["interaction"]=new JObject{["epoch"]="ui-epoch",["authority"]=null}};return state;
        }
        static JObject VerifyResume(Go2NavigationPresentation nav,Go2RobotOutlinePresenter outline,Go2DemoSession controls,List<JObject> sent,Camera camera,RenderTexture target,string output,Matrix4x4 robot)
        {
            controls.ReceiveState(ResumeState(1));outline.Invalidate();Need(!outline.Eligible,"new Stop reused a pre-Stop sighting");
            outline.SetMotionBlocked(false);Need(controls.OutlineEligible&&outline.ApplyObservation(robot,Time.realtimeSinceStartupAsDouble,1,1)&&outline.Eligible,"fresh stationary latched robot cannot reveal workspace");
            controls.SyncWorkspaceAsync(false,CancellationToken.None).GetAwaiter().GetResult();nav.ClearMarker();nav.SendMessage("LateUpdate");
            var panel=nav.GetComponentsInChildren<RectTransform>(true).First(t=>t.name=="Go2 navigation confirmation");Need(panel.GetComponent<Canvas>().enabled,"hidden workspace removed Resume/Stop service controls");
            CaptureUiOnly(nav,camera,target,Path.Combine(output,"navigation-resume-stop.png"));var proof=VerifyControls(nav,camera,Path.Combine(output,"navigation-resume-stop.png"),false,true,true);
            nav.ServiceStatus=Go2CameraStatusCopy.Message("Stationary Go2 found");nav.SendMessage("LateUpdate");
            CaptureUiOnly(nav,camera,target,Path.Combine(output,"navigation-resume-found.png"));
            var statusText=nav.GetComponentsInChildren<Text>(true).First(t=>t.name=="Go2 navigation status");
            Need(statusText.cachedTextGenerator.characterCountVisible>=statusText.text.Length,"Combined Stop/Resume/camera status was clipped");
            Need(statusText.cachedTextGenerator.fontSizeUsedForBestFit>=18,"Combined status shrank below its readable size bound");
            proof["combined_status_visible_characters"]=statusText.cachedTextGenerator.characterCountVisible;proof["combined_status_characters"]=statusText.text.Length;
            nav.ServiceStatus=null;nav.SendMessage("LateUpdate");
            var resumeRoot=nav.GetComponentsInChildren<RectTransform>(true).First(t=>t.name=="Go2 Resume control");var point=resumeRoot.TransformPoint(Vector3.zero);var ray=new Ray(point-panel.forward*.3f,panel.forward);int resumes=0,stops=0;
            Action resume=()=>{resumes++;controls.ResumeAsync(CancellationToken.None).GetAwaiter().GetResult();};Action stop=()=>stops++;nav.ResumeRequested+=resume;nav.StopRequested+=stop;
            try
            {
                Need(nav.RaycastDistance(ray,out _),"hidden Resume production ray missed");nav.Pointer(ray,true,true);nav.Pointer(ray,true,true);nav.Pointer(ray,false,true);nav.Pointer(ray,false,false);
                Need(resumes==1&&stops==0&&controls.ResumePending&&sent.Count(v=>(string)v["action"]=="resume")==1,"one held Resume gesture repeated or became Stop");
                nav.SendMessage("LateUpdate");Need(resumeRoot.gameObject.activeInHierarchy&&resumeRoot.GetComponent<CanvasGroup>().alpha<1,"pending Resume lacked visible disabled state");
                CaptureUiOnly(nav,camera,target,Path.Combine(output,"navigation-resuming-stop.png"));proof["pending"]=VerifyControls(nav,camera,Path.Combine(output,"navigation-resuming-stop.png"),false,true,true);
                controls.ReceiveState(ResumeState(2,false,"ui-new-stop"));nav.SendMessage("LateUpdate");nav.Pointer(ray,true,true);nav.Pointer(ray,false,false);Need(resumes==1&&!controls.CanResume&&!controls.CanPlan,"unsafe recovery Resume surface accepted a click");
                var stopRoot=nav.GetComponentsInChildren<RectTransform>(true).First(t=>t.name=="Go2 Stop control");point=stopRoot.TransformPoint(Vector3.zero);ray=new Ray(point-panel.forward*.3f,panel.forward);nav.Pointer(ray,true,true);nav.Pointer(ray,false,false);Need(stops==1,"STOP unavailable during latched recovery");
                controls.ReceiveState(ResumeState(3));nav.SendMessage("LateUpdate");Need(controls.CanResume&&!controls.CanPlan&&sent.Count(v=>(string)v["action"]=="resume")==1,"recovery/reveal automatically resumed or planned");
                return proof;
            }
            finally{nav.ResumeRequested-=resume;nav.StopRequested-=stop;}
        }
        static void VerifyOverlayPriority(Go2NavigationPresentation navigation,Go2DemoSession controls,List<JObject> sent)
        {
            var root=new GameObject("Inactive production overlay-priority fixture");root.SetActive(false);
            using(var session=new RerunXRSession())try
            {
                var presenter=root.AddComponent<WorkspacePresenter>();var state=ReadyState();state["store_id"]="overlay-fixture";session.Go2Demo.Negotiate(JObject.Parse("{extensions:['go2_demo']}"));session.Go2Demo.ReceiveState(state);
                typeof(RerunXRSession).GetProperty("Recording").SetValue(session,new JObject{["store_id"]="overlay-fixture"});typeof(WorkspacePresenter).GetProperty("Session").SetValue(presenter,session);typeof(WorkspacePresenter).GetProperty("Go2Navigation").SetValue(presenter,navigation);
                var panel=navigation.GetComponentsInChildren<RectTransform>(true).First(t=>t.name=="Go2 navigation confirmation");var point=panel.TransformPoint(new Vector3(0,-35,0));var ray=new Ray(point-panel.forward*.3f,panel.forward);
                Need(navigation.RaycastDistance(ray,out var uiDepth)&&uiDepth>.1f,"overlay overlap fixture must place hypothetical map geometry before the control plane");
                Need(!Go2DemoReviewSequence.ClearCostmapOverlayRay(navigation,null,ray),"review costmap ray admitted a visually overlayed Stop surface behind the map");
                var candidates=sent.Count(v=>(string)v["action"]=="candidate");int stops=0;Action stopped=()=>stops++;navigation.StopRequested+=stopped;
                try{Need(presenter.TryGo2Pointer(ray,true,true,uiDepth)&&stops==1&&sent.Count(v=>(string)v["action"]=="candidate")==candidates,"production overlay priority leaked a Stop click into navigation");navigation.Release();}
                finally{navigation.StopRequested-=stopped;}
                var clear=new Ray(point+panel.right-panel.forward*.3f,panel.forward);Need(Go2DemoReviewSequence.ClearCostmapOverlayRay(navigation,null,clear),"clear costmap region remained blocked by unrelated overlay geometry");
                controls.CandidateAsync(7,0,"/world/global_costmap","/offset",123,new[]{0d,0d,0d},CancellationToken.None).GetAwaiter().GetResult();Need(controls.Phase==Go2CandidatePhase.Checking&&sent.Count(v=>(string)v["action"]=="candidate")==candidates+1&&!sent.Any(v=>(string)v["action"]=="confirm"),"clear destination did not create exactly one draft without execution");controls.CancelAsync(CancellationToken.None).GetAwaiter().GetResult();
            }
            finally{UnityEngine.Object.DestroyImmediate(root);}
        }
        static void VerifyInitialFrontPresentation()
        {
            var root=new GameObject("Inactive initial live-front admission fixture");root.SetActive(false);
            using(var session=new RerunXRSession())try
            {
                var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
                var presenter=root.AddComponent<WorkspacePresenter>();presenter.motion=root.AddComponent<MotionSystem>();presenter.points=root.AddComponent<PointRenderer>();presenter.view=root.AddComponent<Camera>();
                typeof(WorkspacePresenter).GetProperty("Session").SetValue(presenter,session);typeof(RerunXRSession).GetProperty("SceneRevision").SetValue(session,9L);
                var complete=typeof(WorkspacePresenter).GetMethod("CompletePresentation",flags);presenter.motion.ContentReady=false;
                complete.Invoke(presenter,new object[]{false,false});Need(!presenter.motion.ContentReady,"incomplete first live point frame admitted rendering");
                complete.Invoke(presenter,new object[]{false,true});Need(presenter.motion.ContentReady,"complete retained live point front did not admit initial rendering while its successor loaded");
                Need(session.PresentedRevision==0&&(long)typeof(WorkspacePresenter).GetField("appliedSceneRevision",flags).GetValue(presenter)==0&&session.SceneRevision==9,"live front visibility falsely acknowledged the latest scene");
                var fit=typeof(WorkspacePresenter).GetMethod("FitSourceGeometry",flags);var bounds=new Bounds(new Vector3(4,2,1),new Vector3(8,4,2));
                presenter.motion.requested=false;fit.Invoke(presenter,new object[]{bounds});
                Need(!presenter.motion.requested&&presenter.points.recordingCenter==bounds.center&&Mathf.Abs(presenter.motion.targetScale-.075f)<.00001f,"first resident geometry fit reopened a hidden workspace or lost physical bounds");
                bounds.Expand(16);fit.Invoke(presenter,new object[]{bounds});Need(!presenter.motion.requested,"later spatial expansion reopened an explicitly hidden workspace");
            }
            finally{UnityEngine.Object.DestroyImmediate(root);}
        }
        public static void Capture(Camera camera,RenderTexture target,string path){Canvas.ForceUpdateCanvases();camera.Render();var previous=RenderTexture.active;RenderTexture.active=target;var texture=new Texture2D(target.width,target.height,TextureFormat.RGB24,false);texture.ReadPixels(new Rect(0,0,target.width,target.height),0,0);texture.Apply();File.WriteAllBytes(path,texture.EncodeToPNG());UnityEngine.Object.DestroyImmediate(texture);RenderTexture.active=previous;}
        static void CaptureUiOnly(Go2NavigationPresentation owner,Camera camera,RenderTexture target,string path)
        {
            // This synchronous Editor fixture captures several states within one frame.
            // Exclude geometry submitted earlier in that frame; runtime journey captures advance real frames.
            var panel=owner.GetComponentsInChildren<RectTransform>(true).First(t=>t.name=="Go2 navigation confirmation");var nodes=panel.GetComponentsInChildren<Transform>(true);var layers=nodes.Select(t=>t.gameObject.layer).ToArray();var mask=camera.cullingMask;
            try{foreach(var node in nodes)node.gameObject.layer=29;camera.cullingMask=1<<29;Capture(camera,target,path);}
            finally{camera.cullingMask=mask;for(int i=0;i<nodes.Length;i++)nodes[i].gameObject.layer=layers[i];}
        }
        static JObject VerifyControls(Go2NavigationPresentation owner,Camera camera,string image,bool candidate,bool confirmEnabled=true,bool resumeVisible=false)
        {
            var texture=new Texture2D(2,2,TextureFormat.RGB24,false);var report=new JObject();var areas=new List<Rect>();
            try
            {
                Need(texture.LoadImage(File.ReadAllBytes(image)),"control capture could not be decoded");var pixels=texture.GetPixels32();
                foreach(var name in new[]{"Confirm","Cancel","Stop","Resume"})
                {
                    var root=owner.GetComponentsInChildren<RectTransform>(true).First(t=>t.name=="Go2 "+name+" control");bool expected=name=="Confirm"?candidate&&confirmEnabled:name=="Cancel"?candidate:name=="Resume"?resumeVisible:!candidate;Need(root.gameObject.activeInHierarchy==expected,name+" group visibility differs from navigation phase");
                    if(!expected){Need(root.GetComponentsInChildren<Graphic>(true).All(g=>!g.isActiveAndEnabled),name+" retained an orphan surface or caption");continue;}
                    var text=root.GetComponentInChildren<Text>();Need(text!=null&&text.isActiveAndEnabled&&text.alignment==TextAnchor.MiddleCenter,name+" caption is not visible and centered");
                    var control=new Rect((Vector2)root.anchoredPosition-root.sizeDelta/2,root.sizeDelta);Need(areas.All(r=>!r.Overlaps(control)),"visible navigation buttons overlap");areas.Add(control);
                    var corners=new Vector3[4];text.rectTransform.GetWorldCorners(corners);float x0=float.PositiveInfinity,y0=float.PositiveInfinity,x1=float.NegativeInfinity,y1=float.NegativeInfinity;
                    foreach(var corner in corners){var local=(Vector2)root.InverseTransformPoint(corner);Need(local.x>=root.rect.xMin-.01f&&local.x<=root.rect.xMax+.01f&&local.y>=root.rect.yMin-.01f&&local.y<=root.rect.yMax+.01f,name+" caption escapes its control bounds");var point=camera.WorldToScreenPoint(corner);x0=Mathf.Min(x0,point.x);x1=Mathf.Max(x1,point.x);y0=Mathf.Min(y0,point.y);y1=Mathf.Max(y1,point.y);}
                    int bright=0;for(int y=Mathf.Max(0,Mathf.FloorToInt(y0));y<Mathf.Min(texture.height,Mathf.CeilToInt(y1));y++)for(int x=Mathf.Max(0,Mathf.FloorToInt(x0));x<Mathf.Min(texture.width,Mathf.CeilToInt(x1));x++){var c=pixels[y*texture.width+x];if(c.r>110&&Mathf.Abs(c.r-c.g)<25&&Mathf.Abs(c.r-c.b)<25)bright++;}
                    Need(bright>=8,name+" caption produced no readable pixels in its actual rendered bounds");report[name]=new JObject{["caption_pixels"]=bright,["screen_width"]=x1-x0,["screen_height"]=y1-y0};
                }
                return report;
            }
            finally{UnityEngine.Object.DestroyImmediate(texture);}
        }
        static byte[] MeshFrame(Vector3[] vertices)
        {
            using(var payload=new MemoryStream()){using(var writer=new BinaryWriter(payload,System.Text.Encoding.UTF8,true)){writer.Write(4u);writer.Write(6u);foreach(var v in vertices){writer.Write(v.x);writer.Write(v.y);writer.Write(v.z);}for(int i=0;i<4;i++)writer.Write(0xffffffffu);foreach(var i in new uint[]{0,1,2,0,2,3})writer.Write(i);writer.Write(5u);writer.Write(2UL);writer.Write(0xffffffffu);writer.Write((byte)1);writer.Write(new byte[3]);foreach(var v in new[]{0f,1f,1f,1f,1f,0f,0f,0f})writer.Write(v);}using(var frame=new MemoryStream()){using(var writer=new BinaryWriter(frame,System.Text.Encoding.UTF8,true)){writer.Write(System.Text.Encoding.ASCII.GetBytes("MESH"));writer.Write((ushort)1);writer.Write((ushort)0);writer.Write(1UL);writer.Write(1u);writer.Write((uint)payload.Length);writer.Write(payload.ToArray());}return frame.ToArray();}}
        }
    }
}
#endif
