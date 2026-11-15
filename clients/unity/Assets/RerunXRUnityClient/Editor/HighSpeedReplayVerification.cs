#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    [InitializeOnLoad] public static class HighSpeedReplayVerification
    {
        const string Active="rerunxr.highspeed.active",Deadline="rerunxr.highspeed.deadline";
        static readonly double[] rates={3,5,10};static readonly JArray results=new JArray();
        static readonly List<double> lags=new List<double>();
        static double nextObservation;static readonly JArray observations=new JArray();
        static Task work;static int stage,index,commits;static double nextDiagnostic;static long phaseCursor,lastRevision;static double started,lastCommit,maximumStall;
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"high-speed-replay");
        const string RunOwner="rerunxr.highspeed.process_owner";
        static string ProcessOwner=>System.Diagnostics.Process.GetCurrentProcess().Id.ToString();
        static HighSpeedReplayVerification(){if(SessionState.GetString(RunOwner,"")!=ProcessOwner)SessionState.SetBool(Active,false);EditorApplication.update+=Update;}
        public static void Run(){SessionState.SetBool(Active,false);SessionState.SetString(RunOwner,ProcessOwner);Directory.CreateDirectory(Output);Environment.SetEnvironmentVariable("RERUN_XR_VERIFY_ONBOARDING","1");Environment.SetEnvironmentVariable("RERUN_XR_TOKEN",null);Environment.SetEnvironmentVariable("RERUN_XR_CONNECT_CODE",null);EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();p.token="";p.endpoint="ws://127.0.0.1:1/ws";VerificationRenderPump.Install(p);SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(5).Ticks.ToString());EditorApplication.isPlaying=true;}
        static JObject State(WorkspacePresenter p)=>new JObject{["utc_ticks"]=DateTime.UtcNow.Ticks.ToString(),["deadline_ticks"]=SessionState.GetString(Deadline,"0"),["run_owner"]=SessionState.GetString(RunOwner,""),["process_owner"]=ProcessOwner,["stage"]=stage,["work_status"]=work?.Status.ToString(),["source"]=p?.ActiveExampleId,["ready"]=p?.Ready,["loading"]=p?.Loading,["content_ready"]=p?.motion?.ContentReady,["opening_complete"]=p?.OpeningComplete,["menu_open"]=p?.ConnectionWizard?.PresentationOpen,["tutorial_running"]=p?.Onboarding?.Running,["tutorial_closing"]=p?.Onboarding?.Closing,["tutorial_step"]=p?.Onboarding?.Step.ToString(),["clock"]=p?.Session?.Timeline.Current.t.ToString(),["scene_cursor"]=p?.Session?.Scene.Cursor?.ToString(),["local_presentation_covers_cursor"]=p?.Session?.LocalPresentationCoversCursor,["local"]=p?.Session?.LocalReplayDiagnostics,["trace_enabled"]=RerunXR.Client.ReplayTrace.Enabled,["trace_events"]=RerunXR.Client.ReplayTrace.Snapshot().Length};
        static void Need(bool value,string reason){if(!value)throw new InvalidOperationException("High speed replay: "+reason);}
        static async Task Begin(WorkspacePresenter p){p.CancelOpeningAutoplay();p.DiscardMenuPlaybackResume();await p.Session.SetPlayingAsync(false,CancellationToken.None);await p.Session.SeekAsync(p.Session.ActiveTimeline.name,p.Session.ActiveTimeline.Bounds.Start,CancellationToken.None,false);}
        static async Task Play(WorkspacePresenter p){await p.Session.SetSpeedAsync(rates[index],CancellationToken.None);await p.Session.SetPlayingAsync(true,CancellationToken.None);}
        static void Update(){if(SessionState.GetString(RunOwner,"")!=ProcessOwner||!SessionState.GetBool(Active,false)||!EditorApplication.isPlaying)return;try{
            var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();
            if(EditorApplication.timeSinceStartup>=nextDiagnostic){nextDiagnostic=EditorApplication.timeSinceStartup+1;File.WriteAllText(Path.Combine(Output,"readiness.json"),State(p).ToString());}
            Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0")),"deadline; see readiness.json");if(p?.points?.Residency==null||p.Onboarding==null||p.ConnectionWizard==null||p.NavigationMenu==null||p.AssistantNarrator==null||p.motion==null||p.MapBase==null)return;
            if(work!=null){if(!work.IsCompleted)return;work.GetAwaiter().GetResult();work=null;}
            Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation error");
            if(stage==0){if(p.Onboarding.Running){p.Onboarding.Skip();return;}if(p.Onboarding.Closing)return;RerunXR.Client.ReplayTrace.Enable(true);work=p.OpenBundledRecordingAsync(p.BundledRecordings.Single(e=>e.Id=="go2-moving"),CancellationToken.None);stage=1;return;}
            if(stage==1){if(!p.Ready||!p.motion.ContentReady)return;p.Onboarding?.CancelSampleIntroduction();p.ConnectionWizard.CloseMenu();stage=2;return;}
            if(stage==2){if(p.ConnectionWizard.PresentationOpen)return;work=Begin(p);stage=3;return;}
            if(stage==3){if(!p.Ready||p.Loading||!p.Session.LocalPresentationCoversCursor)return;SixRecordingProof.RequireBound(p,"go2-moving");work=Play(p);stage=4;return;}
            if(stage==4){RerunXR.Client.ReplayTrace.Enable(true);phaseCursor=p.Session.Timeline.Current.t;started=lastCommit=EditorApplication.timeSinceStartup;lastRevision=p.Session.PresentedRevision;maximumStall=0;commits=0;lags.Clear();stage=5;return;}
            if(stage==5){double now=EditorApplication.timeSinceStartup;
                Need(p.Session.Scene.Cursor<=p.Session.Timeline.Current.t,"future scene was presented before its clock");
                if(now>=nextObservation){nextObservation=now+.25;observations.Add(new JObject{["seconds"]=now-started,["speed"]=rates[index],["cursor"]=p.Session.Timeline.Current.t.ToString(),["front"]=p.TimelinePresentedCursor?.ToString(),["local"]=p.Session.LocalReplayDiagnostics,["mode"]=p.Session.Timeline.Current.mode,["ready"]=p.Ready,["loading"]=p.Loading,["menu_open"]=p.ConnectionWizard.PresentationOpen});}
                if(p.Session.PresentedRevision!=lastRevision){maximumStall=Math.Max(maximumStall,now-lastCommit);lastCommit=now;lastRevision=p.Session.PresentedRevision;commits++;}
                Need((int)p.Session.LocalReplayDiagnostics["future_states"]<=2,"future-state admission exceeded");
                if(now-started>.5&&p.TimelinePresentedCursor.HasValue)lags.Add(Math.Max(0,(double)((decimal)p.Session.Timeline.Current.t-p.TimelinePresentedCursor.Value)/1e9/rates[index]));
                if(now-started<Math.Min(4,25/rates[index]))return;
                maximumStall=Math.Max(maximumStall,now-lastCommit);lags.Sort();double p95=lags.Count>0?lags[Math.Min(lags.Count-1,(int)Math.Ceiling(lags.Count*.95)-1)]:double.PositiveInfinity;
                Need(commits>=5,"visible presentation stopped advancing at "+rates[index]+"x");
                var decodes=RerunXR.Client.ReplayTrace.Snapshot().Where(e=>e.Stage==RerunXR.Client.ReplayStage.DecodeStart).GroupBy(e=>e.Resource).Select(g=>g.Count()).ToArray();
                int repeated=decodes.Length==0?0:decodes.Max();Need(repeated<=1,"an image was repeatedly decoded before presentation at "+rates[index]+"x");
                double effective=(double)((decimal)p.Session.Timeline.Current.t-phaseCursor)/1e9/(now-started);
                Need(effective>rates[index]*.8&&effective<rates[index]*1.2,"selected source speed was not retained");
                results.Add(new JObject{["speed"]=rates[index],["manifest_sha256"]=p.LocalPackageIdentity,["actual_render_frames"]=p.GetComponent<VerificationRenderPump>().RenderedFrames,["commits"]=commits,["maximum_stall_ms"]=maximumStall*1000,["p95_lag_ms"]=p95*1000,["wall_time_targets_met"]=maximumStall<.5&&p95<.25,["effective_clock_speed"]=effective,["maximum_decodes_per_image"]=repeated});
                if(++index<rates.Length){work=Begin(p);stage=3;return;}
                SessionState.SetBool(Active,false);File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="passed",["rates"]=results,["observations"]=observations,["scope"]="Functional presentation, exact clock and decode progress. Busy-host wall timings are observations, not HMD performance qualification.",["hardware_verified"]=false}.ToString());EditorApplication.Exit(0);
            }
        }catch(Exception error){SessionState.SetBool(Active,false);File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="failed",["speed"]=rates[Math.Min(index,rates.Length-1)],["state"]=State(UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>()),["error"]=error.ToString(),["commits"]=commits,["maximum_stall_ms"]=maximumStall*1000,["observations"]=observations}.ToString());var events=new JArray();foreach(var e in RerunXR.Client.ReplayTrace.Snapshot())events.Add(new JObject{["stage"]=e.Stage.ToString(),["ticks"]=e.Ticks,["cursor"]=e.Cursor.ToString(),["resource"]=e.Resource.ToString(),["value"]=e.Value});File.WriteAllText(Path.Combine(Output,"trace.json"),new JObject{["frequency"]=RerunXR.Client.ReplayTrace.Frequency,["events"]=events}.ToString());Debug.LogException(error);EditorApplication.Exit(1);}}
    }
}
#endif
