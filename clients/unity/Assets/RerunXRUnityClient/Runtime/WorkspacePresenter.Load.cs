using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.XR;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        readonly AdaptiveBudgetGovernor loadGovernor=new AdaptiveBudgetGovernor();
        readonly FrameTiming[] loadTimings=new FrameTiming[1];
        readonly List<XRDisplaySubsystem> loadDisplays=new List<XRDisplaySubsystem>();
        long loadSceneRevision=-1,loadEpoch;Task loadSendTask;double nextLoadPoll;ulong lastLoadFrame;string loadDiagnostic;
        public bool LoadReduced=>loadGovernor.Reduced;
        string loadTelemetryStatus="Waiting for measured frame timing";
        public string LoadTelemetryStatus{get=>UiLocalization.Text(loadTelemetryStatus);private set=>loadTelemetryStatus=value;}
        public string LoadStatusText=>UiLocalization.Text(loadDiagnostic??(loadGovernor.Pending?"Load: adjusting rates":loadGovernor.Reduced?"Load: rates reduced":points?.QualityReduced==true?"Load: rendering detail reduced":""));
        void ResetLoadGovernor(){loadEpoch++;loadGovernor.Reset();loadSceneRevision=-1;nextLoadPoll=0;lastLoadFrame=0;loadDiagnostic=null;LoadTelemetryStatus="Waiting for measured frame timing";}
        void SynchronizeLoadGovernor()
        {
            if(Session==null||loadSceneRevision==Session.SceneRevision)return;
            var active=new HashSet<string>();
            foreach(var entity in Session.Scene.Representations){
                string name=(string)entity.Parameters["rate_class"]??(entity.kind=="image"?"images":entity.kind=="mesh"||entity.kind=="grid_map"||entity.kind=="voxel_grid"?"meshes":entity.kind=="depth_panel"?"depth":entity.kind);
                if(entity.rate!=null&&entity.rate.source_hz>0&&!double.IsInfinity(entity.rate.source_hz)&&!double.IsNaN(entity.rate.source_hz))active.Add(name);
                if((double?)entity.Parameters["pose_delivery"]?["source_hz"]>0)active.Add("transforms");
            }
            loadGovernor.Acknowledge(Session.Scene.ClassRates,Session.Scene.MinimumRate,active);
            loadSceneRevision=Session.SceneRevision;
            if(!loadGovernor.Pending)loadDiagnostic=null;
        }
        void UpdateLoadGovernor()
        {
            if(Session?.IsLocal==true){LoadTelemetryStatus=points?.HasHeadsetTiming==true?"Measured headset rendering quality":"XR display timing unavailable";return;}
            SynchronizeLoadGovernor();
            if(!Ready||!fitted||Session==null||!motion.ContentReady||!motion.requested||motion.Visibility!=WorkspaceVisibility.Shown||motion.manipulating)return;
            if(Session.Timeline.Current.mode!="playing"&&Session.Timeline.Current.mode!="follow_live")return;
            // Desktop/Editor timings do not describe the headset's display budget.
            if(!XRSettings.isDeviceActive){LoadTelemetryStatus="XR display timing unavailable";return;}
            FrameTimingManager.CaptureFrameTimings();
            double now=Time.unscaledTimeAsDouble;if(now<nextLoadPoll)return;nextLoadPoll=now+.5;
            SubsystemManager.GetSubsystems(loadDisplays);float refresh=0;
            foreach(var display in loadDisplays)if(display.running&&display.TryGetDisplayRefreshRate(out refresh)&&refresh>0)break;
            if(refresh<=0||!float.IsFinite(refresh)){LoadTelemetryStatus="Display refresh timing unavailable";return;}
            if(FrameTimingManager.GetLatestTimings(1,loadTimings)==0){ObserveLoad(now,0,0,1000.0/refresh);return;}
            var frame=loadTimings[0];
            if(frame.frameStartTimestamp!=0&&lastLoadFrame==frame.frameStartTimestamp){LoadTelemetryStatus="Waiting for a fresh GPU timing sample";return;}lastLoadFrame=frame.frameStartTimestamp;
            // Present waits represent display pacing, not application CPU work.
            double cpu=Math.Max(frame.cpuMainThreadFrameTime-frame.cpuMainThreadPresentWaitTime,frame.cpuRenderThreadFrameTime);
            ObserveLoad(now,cpu,frame.gpuFrameTime,1000.0/refresh);
        }
        void ObserveLoad(double now,double cpu,double gpu,double budget)
        {
            SynchronizeLoadGovernor();
            if(loadSendTask!=null&&!loadSendTask.IsCompleted){LoadTelemetryStatus="Waiting for load request transport";return;}
            var decision=loadGovernor.Observe(now,cpu,gpu,budget);
            LoadTelemetryStatus=loadGovernor.HasValidTelemetry?"Measured CPU/GPU work against display refresh":"CPU/GPU work timing unavailable";
            if(decision!=null){loadDiagnostic=null;loadSendTask=SendLoadBudget(decision);}
        }
        async Task SendLoadBudget(LoadBudgetDecision decision)
        {
            var session=Session;if(session==null||lifetime==null)return;var cancellation=lifetime.Token;var epoch=loadEpoch;
            try{await session.SetClassRatesAsync(decision.Rates,cancellation);}
            catch(OperationCanceledException){}
            catch(Exception error){if(Session==session&&loadEpoch==epoch&&!cancellation.IsCancellationRequested){loadGovernor.Reject(Time.unscaledTimeAsDouble);loadDiagnostic="Load adjustment failed";Status=error.Message;}}
        }
        void LoadRequestRejected(string code)
        {
            if(!loadGovernor.Pending)return;
            if(code=="request_failed"||code=="application_memory_limit"){loadGovernor.Reject(Time.unscaledTimeAsDouble);loadDiagnostic="Load adjustment rejected";}
        }
        void SetDesiredLoadRate(string name,int value){RememberRecoveryIntent("class_rate","",null,new JObject{["name"]=name,["hz"]=value});SynchronizeLoadGovernor();loadGovernor.SetDesired(name,value);loadDiagnostic=null;}
#if UNITY_EDITOR
        public void VerifyLoadSample(double now,double cpu,double gpu,double budget)=>ObserveLoad(now,cpu,gpu,budget);
        public void VerifyDesiredLoadRate(string name,int value)=>SetDesiredLoadRate(name,value);
#endif
    }
}
