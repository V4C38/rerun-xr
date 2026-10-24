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
    /// <summary>Production aim geometry, panel movement/persistence and UI capture isolation.</summary>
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
                anchor.UpdateGrab(new Ray(aimRay.origin+Vector3.right*.18f+Vector3.up*.12f,aimRay.direction));
                driver.EvaluateAt(3.1);
                Need(Vector3.Distance(before,panel.transform.position)>.1f,"production grab failed to move the actual panel transform");
                anchor.EndGrab();
                Need(anchor.ArcOffset.sqrMagnitude>.01f,"title grab failed to displace the panel");
                Need(preferences.TryPanelOffset("panel-grab-regression","table:source",out var saved)&&Math.Abs(saved.X-anchor.ArcOffset.x)<1e-6f&&Math.Abs(saved.Y-anchor.ArcOffset.y)<1e-6f,"released panel position was not persisted");
                anchor.SetArcOffset(Vector2.zero);anchor.ReloadSavedOffset();
                Need(Vector2.Distance(anchor.ArcOffset,new Vector2(saved.X,saved.Y))<1e-6f,"panel position did not restore");
                // An open source-selection modal blocks background workspace movement.
                var captured=typeof(WorkspaceManipulator).GetProperty("Captured",BindingFlags.Instance|BindingFlags.NonPublic)!;
                var wizardObject=new GameObject("Panel grab modal regression");wizardObject.transform.SetParent(workspace.transform,false);
                var wizard=wizardObject.AddComponent<ConnectWizard>();
                var wizardProperty=typeof(WorkspacePresenter).GetProperty("ConnectionWizard")!;
                wizardProperty.GetSetMethod(true)!.Invoke(presenter,new object[]{wizard});
                Need((bool)captured.GetValue(manipulator)!,"source-selection modal did not block background grabbing");
                wizardObject.SetActive(false);
                Need(!(bool)captured.GetValue(manipulator)!,"closed source-selection modal kept workspace blocked");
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
                anchor.SendMessage("OnEnable",SendMessageOptions.RequireReceiver);
                foreach(int source in new[]{4,1})
                {
                    anchor.SetArcOffset(Vector2.zero);driver.EvaluateAt(3.2+source*.1);
                    var start=panel.transform.position;var target=panel.transform.TransformPoint(title.GrabRect.center);
                    var ray=new Ray(origin,(target-origin).normalized);
                    pointer.SubmitRay(ray,false,source);pointer.SubmitRay(ray,true,source);
                    Need(pointer.PanelDragActive&&pointer.LastTargetKind==22&&anchor.Grabbed,"pointer title press failed to capture panel drag");
                    Need((bool)captured.GetValue(manipulator)!,"pointer title drag allowed simultaneous workspace grab");
                    var moved=new Ray(ray.origin+Vector3.right*.14f+Vector3.up*.08f,ray.direction);
                    pointer.SubmitRay(moved,true,source);driver.EvaluateAt(4+source*.1);
                    Need(Vector3.Distance(start,panel.transform.position)>.08f,"held pointer ray did not move actual panel transform");
                    pointer.SubmitRay(moved,false,source);
                    Need(!pointer.PanelDragActive&&!anchor.Grabbed,"pointer release kept its panel drag captured");
                    Need(preferences.TryPanelOffset("panel-grab-regression","table:source",out var pointerSaved)&&Vector2.Distance(anchor.ArcOffset,new Vector2(pointerSaved.X,pointerSaved.Y))<1e-6f,"pointer release failed to persist panel position");
                }
                anchor.SendMessage("OnDisable",SendMessageOptions.RequireReceiver);
                // Build the actual replay controls: their scaled canvas uses the
                // parent timeline driver, not the data-panel driver arrangement.
                presenter.theme=theme;presenter.motion=motion;presenter.view=camera;
                typeof(WorkspacePresenter).GetMethod("BuildPanel",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(presenter,null);
                var replay=presenter.Timeline;
                var replayAnchor=replay.GetComponent<PanelGrabAnchor>();
                Need(replayAnchor!=null,"production timeline has no independent grab anchor");
                replayAnchor.SendMessage("OnEnable",SendMessageOptions.RequireReceiver);
                var replayDriver=replay.transform.parent.GetComponent<MotionSystem>();
                Need(!replayDriver.requested&&!replay.Rendering&&!presenter.WorkspacePanels.gameObject.activeSelf,"startup exposes replay controls or empty browser beside source chooser");
                replayDriver.requested=true;replay.GetComponent<Canvas>().enabled=true;replayDriver.enabled=false;replayDriver.SetReducedMotion(true);replayDriver.ContentReady=true;
                var mapBounds=new Bounds(new Vector3(0,1.3f,1.4f),new Vector3(1,.6f,.8f));
                var placement=(Vector3)typeof(WorkspacePresenter).GetMethod("TimelineTarget",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,new object[]{mapBounds,new Vector3(0,1.65f,0),theme.timelineBelowBase})!;
                var setSlot=typeof(PanelGrabAnchor).GetMethod("SetSlot",BindingFlags.Instance|BindingFlags.NonPublic)!;
                var wideBounds=new Bounds(mapBounds.center,new Vector3(2,.6f,.2f));
                var widePlacement=(Vector3)typeof(WorkspacePresenter).GetMethod("TimelineTarget",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,new object[]{wideBounds,new Vector3(0,1.65f,0),theme.timelineBelowBase})!;
                Need(widePlacement.z<wideBounds.center.z-1.2f,"timeline target overlaps a wide shallow map base disk");
                Need(placement.z<mapBounds.min.z-.1f&&placement.y<=mapBounds.min.y-.15f,"timeline target is not in front of and below the map");
                var replayRotation=Quaternion.LookRotation(placement-camera.transform.position,Vector3.up);
                setSlot.Invoke(replayAnchor,new object[]{placement,replayRotation});for(int i=1;i<=60;i++)replayDriver.EvaluateAt(10+i*.05);
                var replayChrome=replay.GetComponent<RerunPanelChrome>();
                var replayPoint=replay.transform.TransformPoint(replayChrome.GrabRect.center);
                var replayRay=new Ray(camera.transform.position,(replayPoint-camera.transform.position).normalized);
                Need(replayAnchor.TitleHit(replayRay,out _),"actual timeline header is not grabbable");
                var replayStart=replay.transform.position;
                pointer.SubmitRay(replayRay,false,4);pointer.SubmitRay(replayRay,true,4);
                Need(pointer.PanelDragActive&&replayAnchor.Grabbed,"timeline pointer header press did not begin independent drag");
                var replayMoved=new Ray(replayRay.origin+Vector3.right*.16f,replayRay.direction);
                pointer.SubmitRay(replayMoved,true,4);replayDriver.EvaluateAt(14);
                Need(Vector3.Distance(replayStart,replay.transform.position)>.1f,"timeline drag did not move its scaled canvas");
                pointer.SubmitRay(replayMoved,false,4);
                var replayOffset=replayAnchor.ArcOffset;
                setSlot.Invoke(replayAnchor,new object[]{placement,replayRotation});replayDriver.EvaluateAt(14.1);
                Need(Vector3.Distance(replayStart,replay.transform.position)>.1f,"layout refresh reset timeline user displacement");
                replayAnchor.SetArcOffset(Vector2.zero);replayAnchor.ReloadSavedOffset();
                Need(Vector2.Distance(replayAnchor.ArcOffset,replayOffset)<1e-6f,"timeline released position was not restored");
                Need(motion.transform.position==Vector3.zero,"independent timeline drag moved the map");
                typeof(WorkspacePresenter).GetProperty("Ready")!.GetSetMethod(true)!.Invoke(presenter,new object[]{true});
                typeof(WorkspacePresenter).GetProperty("Manipulator")!.GetSetMethod(true)!.Invoke(presenter,new object[]{manipulator});
                // No recorded entity-browser layout is loaded in this fixture.
                presenter.WorkspacePanels.Release();presenter.WorkspacePanels.gameObject.SetActive(false);
                var mapGrabBounds=new Bounds(new Vector3(1,1,1.3f),Vector3.one*.4f);
                manipulator.SetGrabBounds(mapGrabBounds);manipulator.SetScaleLimits(.1f,4);
                var mapRay=new Ray(mapGrabBounds.center-Vector3.forward,Vector3.forward);
                foreach(int source in new[]{4,1})
                {
                    var mapStart=motion.targetPosition;
                    pointer.SubmitRay(mapRay,false,source);pointer.SubmitRay(mapRay,true,source);
                    Need(manipulator.PointerWorkspaceCaptured&&pointer.LastTargetKind==23,"map press did not capture production pointer workspace drag: source="+source+" kind="+pointer.LastTargetKind+" captured="+captured.GetValue(manipulator)+" ready="+presenter.Ready+" content="+motion.ContentReady+" requested="+motion.requested+" rayhit="+manipulator.WorkspaceRaycast(mapRay,out _));
                    pointer.SubmitRay(mapRay,false,source);
                    Need(!manipulator.PointerWorkspaceCaptured&&motion.targetPosition==mapStart,"map click moved workspace or retained capture");
                    pointer.SubmitRay(mapRay,true,source);
                    var mapMoved=new Ray(mapRay.origin+Vector3.right*.18f,mapRay.direction);
                    pointer.SubmitRay(mapMoved,true,source);motion.EvaluateAt(20+source);
                    Need(Vector3.Distance(mapStart,motion.targetPosition)>.1f&&Vector3.Distance(mapStart,motion.transform.position)>.1f,"map pointer drag did not move actual workspace");
                    float capturedScale=motion.targetScale;
                    manipulator.ScalePointerWorkspace(.1f);Need(motion.targetScale>capturedScale,"captured workspace drag failed to scale");
                    var rebased=motion.targetPosition;
                    pointer.SubmitRay(mapMoved,true,source);
                    Need(Vector3.Distance(rebased,motion.targetPosition)<1e-5f,"same-ray drag jumped after captured scaling");
                    pointer.SubmitRay(mapMoved,false,source);
                    Need(!manipulator.PointerWorkspaceCaptured&&!motion.manipulating,"map drag release retained manipulation");
                }
                float oldScale=motion.targetScale;var oldPosition=motion.targetPosition;
                Need(manipulator.WorkspaceRaycast(mapRay,out var pivotDistance),"map scaling ray missed test bounds");
                var pivot=mapRay.GetPoint(pivotDistance);
                Need(manipulator.ScaleWorkspaceAtRay(mapRay,.2f)&&motion.targetScale>oldScale,"map pointer scale failed to change workspace scale");
                var expected=pivot+(oldPosition-pivot)*(motion.targetScale/oldScale);
                Need(Vector3.Distance(expected,motion.targetPosition)<1e-5f,"workspace scale failed to preserve hovered pivot");
                table.Pointer(bodyRay,true,true);
                Need(!manipulator.BeginPointerWorkspaceGrab(mapRay,4)&&!manipulator.ScaleWorkspaceAtRay(mapRay,.2f),"captured table allowed background map manipulation");table.Release();
                File.WriteAllText(Path.Combine(output,"verification.json"),JsonConvert.SerializeObject(new{passed=true,map_pointer_drag_sources=new[]{4,1},map_click_preserves_position=true,map_captured_scale_rebases_without_jump=true,map_scale_preserves_pivot=true,map_capture_isolation=true,startup_replay_controls_hidden=true,startup_empty_browser_hidden=true,timeline_front_below_map=true,timeline_pointer_drag_moves_scaled_canvas=true,timeline_refresh_preserves_displacement=true,timeline_release_restores=true,production_aim_geometry=true,grip_pose_fallback=true,title_grab_moves_panel=true,hidden_title_remains_grabbable=true,release_persists_position=true,restored_position=true,table_capture_blocks_workspace=true,modal_blocks_background_grab=true,pointer_title_drag_sources=new[]{4,1},physical_input_verified=false,hardware_verified=false},Formatting.Indented));
                Debug.Log("RERUN_XR_PANEL_GRAB_PASS aim_title_move_persist_capture");
            }
            catch(Exception error)
            {
                File.WriteAllText(Path.Combine(output,"verification.json"),JsonConvert.SerializeObject(new{passed=false,error=error.ToString(),hardware_verified=false},Formatting.Indented));
                throw;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(panel);UnityEngine.Object.DestroyImmediate(workspace);UnityEngine.Object.DestroyImmediate(cameraObject);UnityEngine.Object.DestroyImmediate(tracking);UnityEngine.Object.DestroyImmediate(theme);
            }
        }
    }
}
