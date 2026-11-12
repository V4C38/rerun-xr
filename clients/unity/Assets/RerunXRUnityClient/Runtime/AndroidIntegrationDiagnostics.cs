using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.XR;

namespace RerunXR.Presentation
{
    /// <summary>Opt-in development-player observations; never injects controls or opens a listener.</summary>
    public sealed class AndroidIntegrationDiagnostics : MonoBehaviour
    {
#if UNITY_ANDROID && DEVELOPMENT_BUILD
        WorkspacePresenter presenter;
        float next;
        readonly List<double> frameIntervals=new List<double>(256);
        int frameIntervalDrops;
        string path;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Initialize()
        {
            using var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity=player.GetStatic<AndroidJavaObject>("currentActivity");
            using var intent=activity.Call<AndroidJavaObject>("getIntent");
            if(!intent.Call<bool>("getBooleanExtra","rerun_xr_diagnostics",false))return;
            var owner=FindFirstObjectByType<WorkspacePresenter>();
            if(owner!=null)owner.gameObject.AddComponent<AndroidIntegrationDiagnostics>();
        }
        void Start()
        {
            ReplayTrace.Enable(true);
            presenter=GetComponent<WorkspacePresenter>();
            path=Path.Combine(Application.persistentDataPath,"integration-state.json");
        }
        public static void ExportTrace(string name)
        {
            var events=new JArray();foreach(var item in ReplayTrace.Snapshot())events.Add(new JObject{["seq"]=item.Sequence,["ticks"]=item.Ticks,["stage"]=item.Stage.ToString(),["source"]=item.Source,["query"]=item.Query,["request"]=item.Request,["cursor"]=item.Cursor.ToString(),["resource"]=item.Resource.ToString(),["value"]=item.Value});
            var trace=new JObject{["version"]=1,["frequency"]=ReplayTrace.Frequency,["dropped"]=ReplayTrace.Dropped,["frame"]=Time.frameCount,["events"]=events};
            File.WriteAllText(Path.Combine(Application.persistentDataPath,name+".json"),trace.ToString(Newtonsoft.Json.Formatting.None));
        }
        static JArray Vector(Vector3 value)=>new JArray(value.x,value.y,value.z);
        static JArray Rotation(Quaternion value)=>new JArray(value.x,value.y,value.z,value.w);
        static JObject Device(XRNode node)
        {
            var device=InputDevices.GetDeviceAtXRNode(node);
            device.TryGetFeatureValue(CommonUsages.isTracked,out var tracked);
            device.TryGetFeatureValue(CommonUsages.devicePosition,out var position);
            device.TryGetFeatureValue(CommonUsages.deviceRotation,out var rotation);
            device.TryGetFeatureValue(CommonUsages.triggerButton,out var button);
            device.TryGetFeatureValue(CommonUsages.trigger,out var trigger);
            var aimPositionValid=device.TryGetFeatureValue(new InputFeatureUsage<Vector3>("PointerPosition"),out var aimPosition);
            var aimRotationValid=device.TryGetFeatureValue(new InputFeatureUsage<Quaternion>("PointerRotation"),out var aimRotation);
            var features=new List<InputFeatureUsage>();device.TryGetFeatureUsages(features);
            return new JObject{["valid"]=device.isValid,["name"]=device.name??"",["characteristics"]=device.characteristics.ToString(),["tracked"]=tracked,["position"]=Vector(position),["rotation"]=Rotation(rotation),["aim_position_valid"]=aimPositionValid,["aim_rotation_valid"]=aimRotationValid,["aim_position"]=Vector(aimPosition),["aim_rotation"]=Rotation(aimRotation),["trigger_button"]=button,["trigger"]=trigger,["features"]=new JArray(features.Select(value=>value.name))};
        }
        static JArray Failure(Exception error)
        {
            var chain=new JArray();
            for(var depth=0;error!=null&&depth<6;depth++,error=error.InnerException)
            {
                var stack=error.StackTrace??"";
                chain.Add(new JObject{["type"]=error.GetType().FullName,["hresult"]=error.HResult,["stack"]=stack.Substring(0,Math.Min(stack.Length,8192))});
            }
            return chain;
        }
        void LateUpdate()
        {
            ReplayTrace.Record(ReplayStage.FrameSubmitted,presenter?.Session?.SourceGeneration??0,presenter?.Session?.QueryGeneration??0,cursor:presenter?.TimelinePresentedCursor??0,value:Time.frameCount);
            if(frameIntervals.Count<256)frameIntervals.Add(Time.unscaledDeltaTime*1000.0);else frameIntervalDrops++;
            if(Time.realtimeSinceStartup<next||presenter==null)return;next=Time.realtimeSinceStartup+1;
            try
            {
                var pointer=GetComponent<TimelinePointerInput>();
                var session=presenter.Session;
                var report=new JObject{["version"]=1,["passthrough"]=GetComponent<WorkspacePassthrough>()?.State,["frame"]=Time.frameCount,["realtime"]=Time.realtimeSinceStartup,["focused"]=Application.isFocused,["ready"]=presenter.Ready,["loading"]=presenter.Loading,["presentation_error"]=!string.IsNullOrEmpty(presenter.PresentationError),["wizard_page"]=presenter.ConnectionWizard?.Page,["connection_failure"]=Failure(presenter.ConnectionWizard?.LastFailure),["scene_revision"]=session?.SceneRevision??0,["entities"]=session?.Scene.Entities.Count??0,["cursor"]=session?.Timeline.Current.t.ToString(),["mode"]=session?.Timeline.Current.mode,["images_completed"]=presenter.images?.CompletedUploadCount??0,["image_staging_bytes"]=presenter.images?.StagingBytes??0,["right"]=Device(XRNode.RightHand),["left"]=Device(XRNode.LeftHand),["head"]=Device(XRNode.Head),["camera_position"]=Vector(presenter.view.transform.position),["camera_rotation"]=Rotation(presenter.view.transform.rotation),["screen"]=new JArray(Screen.width,Screen.height)};
                if(pointer!=null)
                {
                    var ray=pointer.LastRay;
                    report["pointer"]=new JObject{["gaze_available"]=pointer.GazeAvailable,["tracking_status"]=pointer.InputStatus,["source"]=pointer.LastSource,["held"]=pointer.LastHeld,["target_kind"]=pointer.LastTargetKind,["origin"]=Vector(ray.origin),["direction"]=Vector(ray.direction)};
                    var wizard=presenter.ConnectionWizard;
                    if(wizard!=null)
                    {
                        var plane=new Plane(wizard.transform.forward,wizard.transform.position);
                        if(plane.Raycast(ray,out var distance))report["wizard_ray_local"]=Vector(wizard.transform.InverseTransformPoint(ray.GetPoint(distance)));
                        var controls=new JObject();
                        foreach(var name in new[]{"return-recording","local-library","development-recording","local-open-0","preferences","manual","scan","paste","host","pin","host-field","pin-field","pair","paste-field","clear","erase","connect","back","cancel","retry"})
                            if(wizard.TryControlRect(name,out var rect))controls[name]=Vector(presenter.view.WorldToScreenPoint(wizard.transform.TransformPoint(rect.center)));
                        report["wizard_controls"]=controls;
                    }
                }
                var timelinePanel=presenter.Timeline;
                if(timelinePanel!=null&&pointer!=null){var plane=new Plane(timelinePanel.transform.forward,timelinePanel.transform.position);if(plane.Raycast(pointer.LastRay,out var hit))report["timeline_ray_local"]=Vector(timelinePanel.transform.InverseTransformPoint(pointer.LastRay.GetPoint(hit)));}
                report["volume_draw_commands"]=AdaptiveVolumeFeature.Drawn;report["volume_active_renderers"]=VolumeRenderer.Active.Count;
                report["volume_resolution_scale"]=presenter.volumes?.ResolutionScale;report["volume_steps"]=presenter.volumes?.MaximumSteps;report["gpu_seconds"]=presenter.volumes?.LastGpuSeconds;report["gpu_budget_seconds"]=presenter.volumes?.GpuBudgetSeconds;
                report["image_waiting_decodes"]=presenter.images?.WaitingDecodes??0;report["image_apply_ms"]=presenter.images?.LastApplyMilliseconds??0;
                report["render_resolution_scale"]=presenter.points?.RenderResolutionScale;
                report["eye_texture_scale"]=XRSettings.eyeTextureResolutionScale;
                report["workspace_visible"]=presenter.motion?.Visibility==WorkspaceVisibility.Shown;
                report["timeline_time_type"]=session?.ActiveTimeline?.time_type;
                report["playback_speed"]=session?.Timeline.Current.speed;
                report["point_budget"]=presenter.points?.maxVisiblePoints;
                report["point_target_pixels"]=presenter.points?.targetPixelsPerPoint;
                report["frame_interval_ms"]=Time.unscaledDeltaTime*1000;
                report["frame_intervals_ms"]=new JArray(frameIntervals);frameIntervals.Clear();
                report["frame_interval_drops"]=frameIntervalDrops;
                report["cpu_work_ms"]=presenter.points?.CpuWorkMilliseconds;
                report["gpu_work_ms"]=presenter.points?.GpuWorkMilliseconds;
                report["display_refresh_hz"]=presenter.points?.DisplayRefreshHz;
                report["gpu_timing_available"]=presenter.points!=null&&presenter.points.GpuWorkMilliseconds>0;
                report["timing_available"]=presenter.points?.HasHeadsetTiming;
                report["source_identity"]=(string)session?.Recording?["store_id"];
                report["performance_probe"]=GetComponent<AndroidPerformanceProbe>()?.Phase;
                report["reduced_motion"]=presenter.ReducedMotion;
                report["local_replay"]=session?.IsLocal==true?session.LocalReplayDiagnostics:null;
                report["requested_cursor"]=presenter.RequestedCursor?.ToString();report["presented_cursor"]=presenter.TimelinePresentedCursor?.ToString();
                report["trace_dropped"]=ReplayTrace.Dropped;
                // One bounded latest-state file, read through adb shell in development APKs.
                File.WriteAllText(path,report.ToString(Newtonsoft.Json.Formatting.None));
            }
            catch(Exception error){Debug.LogWarning("RERUN_XR_DIAGNOSTICS "+error.GetType().Name);enabled=false;}
        }
#endif
    }
}
