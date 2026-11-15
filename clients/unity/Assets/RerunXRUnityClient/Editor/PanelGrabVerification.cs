#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Newtonsoft.Json;
using RerunXR.Client;
using RerunXR.Presentation;
using RerunXR.Presentation.Connectivity;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.XR;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Production aim geometry, session panel placement and UI capture isolation.</summary>
    public static class PanelGrabVerification
    {
        sealed class MemoryStore : IWorkspacePreferenceStore
        {
            readonly Dictionary<string,string> values=new Dictionary<string,string>();
            public string? Read(string key)=>values.TryGetValue(key,out var value)?value:null;
            public void Write(string key,string value)=>values[key]=value;
            public void Flush(){}
        }
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException("Panel grab: "+message);}
        static void InvokeAnchor(PanelGrabAnchor anchor,string method)=>typeof(PanelGrabAnchor).GetMethod(method,BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(anchor,null);
        // Panel drag filtering consumes realtime samples, independently of the
        // motion driver's presentation clock. Exercise a held gesture rather
        // than judging its first sub-millisecond sample as a completed drag.
        static void HoldDrag(Action sample,MotionSystem driver,double presentationTime)
        {
            for(int i=0;i<20;i++){System.Threading.Thread.Sleep(10);sample();driver.EvaluateAt(presentationTime+i*.01);}
        }
        public static void Run()
        {
            string output=Environment.GetEnvironmentVariable("RERUN_XR_PANEL_GRAB_OUTPUT")??Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")??throw new InvalidOperationException("External builds required"),"standalone/panel-grab-fix-v1");
            Directory.CreateDirectory(output);
            var preferences=new WorkspacePreferences(new MemoryStore());
            using var isolated=UnityWorkspacePreferences.OverrideForVerification(preferences);
            var theme=ScriptableObject.CreateInstance<RerunTheme>();
            var workspace=new GameObject("Panel grab regression workspace");
            var tracking=new GameObject("Panel grab regression tracking origin");
            var cameraObject=new GameObject("Panel grab regression camera");
            var panel=new GameObject("Panel grab regression table",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));
            GameObject spatialBase=null;
            try
            {
                var motion=workspace.AddComponent<MotionSystem>();motion.enabled=false;motion.theme=theme;motion.SetReducedMotion(true);motion.requested=true;motion.ContentReady=true;motion.Place(Vector3.zero,0);
                var presenter=workspace.AddComponent<WorkspacePresenter>();presenter.enabled=false;
                var manipulator=workspace.AddComponent<WorkspaceManipulator>();manipulator.enabled=false;manipulator.presenter=presenter;manipulator.motion=motion;
                tracking.transform.SetPositionAndRotation(new Vector3(.1f,.2f,-.1f),Quaternion.Euler(0,17,0));
                var camera=cameraObject.AddComponent<Camera>();camera.enabled=false;cameraObject.transform.SetParent(tracking.transform,false);manipulator.view=camera;
                var table=panel.AddComponent<TablePanelRenderer>();table.Initialize(theme,TMP_Settings.defaultFontAsset);
                var driver=PanelMotion.Apply(panel.transform,motion,new Vector3(0,1.65f,1.2f),Quaternion.identity,.001f,true);
                driver.enabled=false;driver.SetReducedMotion(true);driver.EvaluateAt(0);for(int i=1;i<=60;i++)driver.EvaluateAt(i*.05);
                var anchor=panel.GetComponent<PanelGrabAnchor>();Need(anchor!=null&&anchor.Interactive,"data panel has no interactive grab anchor");
                anchor.SetPersistenceIdentity("panel-grab-regression","table:source");
                var title=panel.GetComponent<RerunPanelChrome>();var titlePoint=panel.transform.TransformPoint(title.TitleRect.center);
                var origin=tracking.transform.TransformPoint(Vector3.zero);
                var gripRotation=Quaternion.Inverse(tracking.transform.rotation)*Quaternion.LookRotation(panel.transform.position-origin);
                var aimRotation=Quaternion.Inverse(tracking.transform.rotation)*Quaternion.LookRotation(titlePoint-origin);
                var controllerRay=typeof(WorkspaceManipulator).GetMethod("ControllerRay",BindingFlags.Instance|BindingFlags.NonPublic)??throw new InvalidOperationException("Production controller ray missing");
                // Invalid XR devices exercise the documented grip-pose fallback; captured
                // OpenXR aim poses then use the very same world-ray construction.
                var gripRay=(Ray)controllerRay.Invoke(manipulator,new object[]{default(InputDevice),Vector3.zero,gripRotation})!;
                var aimRay=(Ray)controllerRay.Invoke(manipulator,new object[]{default(InputDevice),Vector3.zero,aimRotation})!;
                Need(Vector3.Distance(gripRay.origin,origin)<1e-6f,"tracking origin was applied incorrectly");
                Need(!anchor.TitleHit(gripRay,out _),"regression grip ray unexpectedly hits title");
                Need(anchor.TitleHit(aimRay,out var distance),"visible aim ray failed the production title hit");
                title.SetTitleVisible(false);
                Need(!title.TitleVisible&&title.TitleRect==Rect.zero&&title.GrabRect.height>0,"hidden title changed its visual contract or lost its grip region");
                Need(anchor.TitleHit(aimRay,out distance),"recorded hidden title made its data panel ungrabbable");
                var before=panel.transform.position;
                anchor.BeginGrab(aimRay.GetPoint(distance));
                var directMoved=new Ray(aimRay.origin+Vector3.right*.18f+Vector3.up*.12f,aimRay.direction);
                HoldDrag(()=>anchor.UpdateGrab(directMoved),driver,3.1);
                Need(Vector3.Distance(before,panel.transform.position)>.1f,"production grab failed to move the actual panel transform");
                anchor.EndGrab();
                Need(anchor.ArcOffset.sqrMagnitude>.01f,"title grab failed to displace the panel");
                var releasedPosition=panel.transform.position;
                InvokeAnchor(anchor,"BeforeRender");driver.EvaluateAt(3.4);
                Need(!anchor.Grabbed&&Vector3.Distance(releasedPosition,panel.transform.position)<1e-5f,"release or layout refresh changed session panel placement");
                anchor.ReloadSavedOffset();driver.EvaluateAt(3.5);
                Need(anchor.ArcOffset==Vector2.zero&&Vector3.Distance(releasedPosition,panel.transform.position)>.1f,"recording reload failed to restore default docking");
                // Visibility alone is not pointer capture. Menu presentation
                // suspension is qualified separately by the window checks.
                var captured=typeof(WorkspaceManipulator).GetProperty("Captured",BindingFlags.Instance|BindingFlags.NonPublic)!;
                var wizardObject=new GameObject("Panel grab modal regression");wizardObject.transform.SetParent(workspace.transform,false);
                var wizard=wizardObject.AddComponent<ConnectWizard>();
                var wizardProperty=typeof(WorkspacePresenter).GetProperty("ConnectionWizard")!;
                wizardProperty.GetSetMethod(true)!.Invoke(presenter,new object[]{wizard});
                Need(!(bool)captured.GetValue(manipulator)!,"uncaptured source menu claimed background input capture");
                wizardObject.SetActive(false);
                Need(!(bool)captured.GetValue(manipulator)!,"closed source menu kept workspace input captured");
                wizardProperty.GetSetMethod(true)!.Invoke(presenter,new object?[]{null});
                UnityEngine.Object.DestroyImmediate(wizardObject);
                // A real body press must capture the table rather than moving the workspace.
                var tablePanels=(Dictionary<uint,TablePanelRenderer>)typeof(WorkspacePresenter).GetField("tablePanels",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(presenter)!;tablePanels.Add(0,table);
                var bodyRay=new Ray(panel.transform.position-panel.transform.forward,panel.transform.forward);table.Pointer(bodyRay,true,true);
                Need(table.Captured,"production table body did not capture its press");
                Need((bool)captured.GetValue(manipulator)!,"table interaction did not block workspace grabbing");
                table.Release();Need(!(bool)captured.GetValue(manipulator)!,"released table kept workspace grab blocked");
                // Exercise the real desktop/controller pointer-title route, including
                // hidden authored title bars and release persistence.
                presenter.points=workspace.AddComponent<PointRenderer>();presenter.points.enabled=false;
                var timelineObject=new GameObject("Panel grab routing timeline",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));timelineObject.transform.SetParent(workspace.transform,false);
                var timeline=timelineObject.AddComponent<TimelinePanel>();timeline.enabled=false;
                typeof(WorkspacePresenter).GetProperty("Timeline")!.GetSetMethod(true)!.Invoke(presenter,new object[]{timeline});
                var pointer=workspace.AddComponent<TimelinePointerInput>();pointer.enabled=false;pointer.presenter=presenter;
                InvokeAnchor(anchor,"OnEnable");
                foreach(int source in new[]{4,1})
                {
                    anchor.SetArcOffset(Vector2.zero);driver.EvaluateAt(3.2+source*.1);
                    var start=panel.transform.position;var target=panel.transform.TransformPoint(title.GrabRect.center);
                    var ray=new Ray(origin,(target-origin).normalized);
                    pointer.SubmitRay(ray,false,source);pointer.SubmitRay(ray,true,source);
                    Need(pointer.PanelDragActive&&pointer.LastTargetKind==22&&anchor.Grabbed,"pointer title press failed to capture panel drag");
                    Need((bool)captured.GetValue(manipulator)!,"pointer title drag allowed simultaneous workspace grab");
                    var moved=new Ray(ray.origin+Vector3.right*.14f+Vector3.up*.08f,ray.direction);
                    HoldDrag(()=>pointer.SubmitRay(moved,true,source),driver,4+source*.1);
                    Need(Vector3.Distance(start,panel.transform.position)>.08f,"held pointer ray did not move actual panel transform");
                    pointer.SubmitRay(moved,false,source);
                    Need(!pointer.PanelDragActive&&!anchor.Grabbed,"pointer release kept its panel drag captured");
                    var pointerPosition=panel.transform.position;
                    InvokeAnchor(anchor,"BeforeRender");driver.EvaluateAt(4.3+source*.1);
                    Need(Vector3.Distance(pointerPosition,panel.transform.position)<1e-5f,"pointer release or layout refresh lost session placement");
                }
                InvokeAnchor(anchor,"OnDisable");
                // Build the actual replay controls: their scaled canvas uses the
                // parent timeline driver, not the data-panel driver arrangement.
                presenter.theme=theme;presenter.motion=motion;presenter.view=camera;
                typeof(WorkspacePresenter).GetMethod("BuildPanel",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(presenter,null);
                var replay=presenter.Timeline;
                var replayAnchor=replay.GetComponent<PanelGrabAnchor>();
                Need(replayAnchor!=null,"production timeline has no independent grab anchor");
                InvokeAnchor(replayAnchor,"OnEnable");
                var replayDriver=replay.transform.parent.GetComponent<MotionSystem>();
                Need(!replayDriver.requested&&!replay.Rendering&&!presenter.WorkspacePanels.gameObject.activeSelf,"startup exposes replay controls or empty browser beside source chooser");
                replayDriver.requested=true;replay.GetComponent<Canvas>().enabled=true;replayDriver.enabled=false;replayDriver.SetReducedMotion(true);replayDriver.ContentReady=true;
                spatialBase=new GameObject("Actual circle interaction oracle");var map=spatialBase.AddComponent<MapBaseRenderer>();map.Configure(motion,theme);
                var baseCenter=new Vector3(0,1,1.4f);spatialBase.transform.position=baseCenter;map.SetPresentation(baseCenter,.3f,false,null);
                typeof(WorkspacePresenter).GetProperty("MapBase")!.GetSetMethod(true)!.Invoke(presenter,new object[]{map});
                typeof(WorkspacePresenter).GetProperty("Ready")!.GetSetMethod(true)!.Invoke(presenter,new object[]{true});
                typeof(WorkspacePresenter).GetField("fitted",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(presenter,true);
                var setTimeline=typeof(WorkspacePresenter).GetMethod("SetTimelineTarget",BindingFlags.Instance|BindingFlags.NonPublic)!;
                setTimeline.Invoke(presenter,new object[]{baseCenter});var smallPlacement=replayDriver.targetPosition;
                map.SetPresentation(baseCenter,.8f,false,null);setTimeline.Invoke(presenter,new object[]{baseCenter});
                var placement=replayDriver.targetPosition;var replayRotation=replayDriver.targetRotation;
                Need(placement.z<smallPlacement.z-.49f,"timeline target did not follow actual independent circle radius");
                for(int i=1;i<=60;i++){setTimeline.Invoke(presenter,new object[]{baseCenter});replayDriver.EvaluateAt(10+i*.05);}
                var topEdge=replay.transform.TransformPoint(new Vector3(0,TimelinePanel.PanelRect.yMax,0));
                Need(topEdge.z<baseCenter.z-map.WorldRadius&&topEdge.y<baseCenter.y-.03f,"timeline top edge is not ahead of and below the actual circle");
                var replayChrome=replay.GetComponent<RerunPanelChrome>();
                var replayPoint=replay.transform.TransformPoint(replayChrome.GrabRect.center);
                var replayRay=new Ray(camera.transform.position,(replayPoint-camera.transform.position).normalized);
                Need(replayAnchor.TitleHit(replayRay,out _),"actual timeline header is not grabbable");
                var replayStart=replay.transform.position;
                pointer.SubmitRay(replayRay,false,4);pointer.SubmitRay(replayRay,true,4);
                Need(pointer.PanelDragActive&&replayAnchor.Grabbed,"timeline pointer header press did not begin independent drag");
                var replayMoved=new Ray(replayRay.origin+Vector3.right*.16f,replayRay.direction);
                HoldDrag(()=>pointer.SubmitRay(replayMoved,true,4),replayDriver,14);
                Need(Vector3.Distance(replayStart,replay.transform.position)>.1f,"timeline drag did not move its scaled canvas");
                pointer.SubmitRay(replayMoved,false,4);
                setTimeline.Invoke(presenter,new object[]{baseCenter});replayDriver.EvaluateAt(14.1);
                Need(Vector3.Distance(replayStart,replay.transform.position)>.1f,"layout refresh reset timeline user displacement");
                replayAnchor.ReloadSavedOffset();replayDriver.EvaluateAt(14.2);
                Need(replayAnchor.ArcOffset==Vector2.zero&&Vector3.Distance(replayStart,replay.transform.position)<1e-5f,"timeline reload failed to restore default docking");
                Need(motion.transform.position==Vector3.zero,"independent timeline drag moved the map");
                typeof(WorkspacePresenter).GetProperty("Ready")!.GetSetMethod(true)!.Invoke(presenter,new object[]{true});
                typeof(WorkspacePresenter).GetProperty("Manipulator")!.GetSetMethod(true)!.Invoke(presenter,new object[]{manipulator});
                // No recorded entity-browser layout is loaded in this fixture.
                presenter.WorkspacePanels.Release();presenter.WorkspacePanels.gameObject.SetActive(false);
                var mapGrabBounds=new Bounds(new Vector3(1,1,1.3f),Vector3.one*.4f);
                manipulator.SetScaleLimits(.1f,4);
                map.SetPresentation(mapGrabBounds.center,.3f,false,null);spatialBase.transform.position=mapGrabBounds.center;map.GetComponent<MeshRenderer>().enabled=true;
                manipulator.mapBase=map;typeof(WorkspacePresenter).GetProperty("MapBase")!.GetSetMethod(true)!.Invoke(presenter,new object[]{map});
                var spatial=motion.EnsureSpatialPresentation();spatial.Initialize(mapGrabBounds.center,0,.3f,Vector3.zero,motion.targetScale);spatial.ApplyRequested(motion);motion.EvaluateAt(20);
                var mapRay=new Ray(mapGrabBounds.center+Vector3.up,Vector3.down);
                foreach(int source in new[]{4,1})
                {
                    var mapStart=spatial.PlatformCenter;var dataStart=spatial.ContentOffset;var worldStart=motion.transform.position;
                    pointer.SubmitRay(mapRay,false,source);pointer.SubmitRay(mapRay,true,source);
                    Need(manipulator.PointerWorkspaceCaptured&&pointer.LastTargetKind==23,"map press did not capture production pointer workspace drag: source="+source+" kind="+pointer.LastTargetKind+" captured="+captured.GetValue(manipulator)+" ready="+presenter.Ready+" content="+motion.ContentReady+" requested="+motion.requested+" rayhit="+manipulator.WorkspaceRaycast(mapRay,out _));
                    pointer.SubmitRay(mapRay,false,source);
                    Need(!manipulator.PointerWorkspaceCaptured&&spatial.PlatformCenter==mapStart&&spatial.ContentOffset==dataStart,"map click moved workspace or retained capture");
                    pointer.SubmitRay(mapRay,true,source);
                    var mapMoved=new Ray(mapRay.origin+Vector3.right*.18f,mapRay.direction);
                    pointer.SubmitRay(mapMoved,true,source);motion.EvaluateAt(20+source);
                    Need(spatial.PlatformCenter==mapStart&&Vector3.Distance(dataStart,spatial.ContentOffset)>.1f&&Vector3.Distance(worldStart,motion.transform.position)>.1f,"map pointer drag did not move actual workspace");
                    float capturedScale=motion.targetScale;
                    manipulator.ScalePointerWorkspace(.1f);Need(motion.targetScale>capturedScale,"captured workspace drag failed to scale");
                    var rebased=spatial.ContentOffset;
                    pointer.SubmitRay(mapMoved,true,source);
                    Need(Vector3.Distance(rebased,spatial.ContentOffset)<1e-5f,"same-ray drag jumped after captured scaling");
                    pointer.SubmitRay(mapMoved,false,source);
                    Need(!manipulator.PointerWorkspaceCaptured&&!motion.manipulating,"map drag release retained manipulation");
                }
                float oldScale=motion.targetScale;var oldPosition=spatial.PlatformCenter;var oldOffset=spatial.ContentOffset;
                Need(manipulator.WorkspaceRaycast(mapRay,out var pivotDistance),"map scaling ray missed test bounds");
                var pivot=mapRay.GetPoint(pivotDistance);
                Need(manipulator.ScaleWorkspaceAtRay(mapRay,.2f)&&motion.targetScale>oldScale,"map pointer scale failed to change workspace scale");
                Need(spatial.PlatformCenter==oldPosition,"content scaling changed circle placement");
                var requestField=typeof(WorkspacePresenter).GetField("sourcePresentationRequest",BindingFlags.Instance|BindingFlags.NonPublic)!;
                long priorRequest=(long)requestField.GetValue(presenter)!;
                manipulator.ApplyTrackedHands(map.Center,true,Vector3.zero,false);
                Need(manipulator.Grabbed,"source-fence fixture did not acquire a tracked grab");
                // Capture legitimately rebases from the currently presented size/point.
                // The source fence must preserve that admitted state, not an earlier target.
                var sourceOffset=spatial.ContentOffset;var sourceScale=spatial.ContentScale;var sourceYaw=spatial.ContentYaw;var sourcePinned=spatial.SubjectPinned;
                requestField.SetValue(presenter,priorRequest+1);
                manipulator.ApplyTrackedHands(map.Center+Vector3.right*.1f,true,Vector3.zero,false);
                manipulator.ApplyTrackedHands(map.Center+Vector3.right*.2f,true,Vector3.zero,false);
                Need(!manipulator.Grabbed&&spatial.ContentOffset==sourceOffset&&spatial.ContentScale==sourceScale&&spatial.ContentYaw==sourceYaw&&spatial.SubjectPinned==sourcePinned,"held tracked grip crossed source identity fence");
                manipulator.ApplyTrackedHands(map.Center,false,Vector3.zero,false);manipulator.ApplyTrackedHands(map.Center,true,Vector3.zero,false);
                Need(manipulator.Grabbed,"fresh tracked grip could not acquire replacement source");manipulator.Release();
                Need(manipulator.BeginPointerWorkspaceGrab(mapRay,4),"source-fence pointer fixture did not capture");
                requestField.SetValue(presenter,priorRequest+2);manipulator.UpdatePointerWorkspaceGrab(mapRay);
                Need(!manipulator.PointerWorkspaceCaptured&&pointer.WaitingForInputRelease,"source invalidation did not gate held pointer input");
                pointer.SubmitRay(mapRay,true,4);Need(!manipulator.PointerWorkspaceCaptured,"held pointer reacquired replacement source");pointer.SubmitRay(mapRay,false,4);
                requestField.SetValue(presenter,priorRequest);
                table.Pointer(bodyRay,true,true);
                Need(!manipulator.BeginPointerWorkspaceGrab(mapRay,4)&&!manipulator.ScaleWorkspaceAtRay(mapRay,.2f),"captured table allowed background map manipulation");table.Release();
                File.WriteAllText(Path.Combine(output,"verification.json"),JsonConvert.SerializeObject(new{passed=true,map_pointer_drag_sources=new[]{4,1},map_click_preserves_position=true,map_captured_scale_rebases_without_jump=true,map_scale_preserves_pivot=true,map_capture_isolation=true,startup_replay_controls_hidden=true,startup_empty_browser_hidden=true,timeline_front_below_map=true,timeline_pointer_drag_moves_scaled_canvas=true,timeline_refresh_preserves_displacement=true,timeline_reload_restores_dock=true,production_aim_geometry=true,grip_pose_fallback=true,title_grab_moves_panel=true,hidden_title_remains_grabbable=true,release_preserves_session_position=true,recording_reload_restores_dock=true,table_capture_blocks_workspace=true,uncaptured_menu_does_not_claim_input=true,pointer_title_drag_sources=new[]{4,1},physical_input_verified=false,hardware_verified=false},Formatting.Indented));
                Debug.Log("RERUN_XR_PANEL_GRAB_PASS aim_title_move_session_placement_capture");
            }
            catch(Exception error)
            {
                File.WriteAllText(Path.Combine(output,"verification.json"),JsonConvert.SerializeObject(new{passed=false,error=error.ToString(),hardware_verified=false},Formatting.Indented));
                throw;
            }
            finally
            {
                if(spatialBase!=null)UnityEngine.Object.DestroyImmediate(spatialBase);
                UnityEngine.Object.DestroyImmediate(panel);UnityEngine.Object.DestroyImmediate(workspace);UnityEngine.Object.DestroyImmediate(cameraObject);UnityEngine.Object.DestroyImmediate(tracking);UnityEngine.Object.DestroyImmediate(theme);
            }
        }
    }
}
