using System;
using System.Globalization;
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
    /// <summary>Authentic source and real control transactions; injected pressure
    /// verifies feedback behavior, never device performance.</summary>
    [InitializeOnLoad]public static class LoadReplayVerification
    {
        const string Active="rerunxr.load.verify",Deadline="rerunxr.load.deadline";
        static int stage;static long target,revision;static double clock;static Task request;static string[] keys;static int recoveries;
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"m4-next","load-replay");
        static LoadReplayVerification(){EditorApplication.update+=Update;}
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException("Load feedback replay: "+message);}
        public static void Run(){Directory.CreateDirectory(Output);WalkingSkeletonBuild.Configure();EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(4).Ticks.ToString(CultureInfo.InvariantCulture));EditorApplication.isPlaying=true;}
        static int Cap(WorkspacePresenter p,string name)=>p.Session.Scene.ClassRates[name];
        static void Send(WorkspacePresenter p,object message){request=p.Session.SendAsync(message,CancellationToken.None);}
        static void Stable(WorkspacePresenter p){Need(keys.SequenceEqual(p.Session.Scene.Representations.Select(entity=>entity.Key+":"+entity.kind).OrderBy(key=>key)),"rate adjustment changed visible entity membership");Need(p.Session.Timeline.Current.t==target,"load adjustment moved cursor");}
        static void Update()
        {
            if(!SessionState.GetBool(Active,false))return;
            try{
                Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0"),CultureInfo.InvariantCulture),"deadline stage "+stage);
                if(!EditorApplication.isPlaying)return;if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p==null||!p.Ready||p.Session?.ActiveTimeline==null)return;Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation error");
                if(stage==0){target=p.Session.ActiveTimeline.range[1]-2_000_000_000;Send(p,new{type="time_request",t=target,mode="paused"});stage=1;return;}
                if(p.Loading)return;
                if(stage==1){if(p.Session.Timeline.Current.t!=target)return;Need(Cap(p,"points")==10&&Cap(p,"images")==10,"unexpected baseline rate caps");keys=p.Session.Scene.Representations.Select(entity=>entity.Key+":"+entity.kind).OrderBy(key=>key).ToArray();revision=p.Session.SceneRevision;p.VerifyLoadSample(0,30,0,10);Need(p.Session.SceneRevision==revision,"unsupported GPU timings changed scene");p.VerifyLoadSample(1,30,30,10);p.VerifyLoadSample(2,30,30,10);p.VerifyLoadSample(3,30,30,10);clock=3;stage=2;return;}
                if(stage==2){if(Cap(p,"points")!=8||Cap(p,"images")!=8)return;Need(p.LoadReduced&&p.LoadStatusText.Contains("reduced"),"accepted reduction has no visible warning");Stable(p);var panel=UnityEngine.Object.FindFirstObjectByType<TimelinePanel>();panel.Refresh();Canvas.ForceUpdateCanvases();var warning=panel.GetComponentsInChildren<UnityEngine.UI.Text>().Single(text=>text.name=="Status");Need(panel.Rendering&&warning.isActiveAndEnabled&&warning.text.StartsWith(p.LoadStatusText,StringComparison.Ordinal)&&warning.cachedTextGenerator.characterCountVisible>=p.LoadStatusText.Length,"load warning is clipped or hidden");Go2ReplayVerification.Capture(p,Path.Combine(Output,"load-reduced-workspace.png"));stage=3;return;}
                if(stage==3){
                    if(p.LoadStatusText.Contains("adjusting"))return;
                    if(Cap(p,"points")==10&&Cap(p,"images")==10&&!p.LoadReduced){Need(recoveries>=1,"recovery requests not observed");p.VerifyDesiredLoadRate("points",4);Send(p,new{type="budget_request",rates=new{points=4}});stage=4;return;}
                    p.VerifyLoadSample(++clock,1,1,10);if(p.LoadStatusText.Contains("adjusting"))recoveries++;return;
                }
                if(stage==4){if(Cap(p,"points")!=4)return;Stable(p);for(int sample=0;sample<25;sample++)p.VerifyLoadSample(++clock,1,1,10);Need(!p.LoadStatusText.Contains("adjusting"),"recovery exceeded manual user cap");revision=p.Session.SceneRevision;Send(p,new{type="budget_request",rates=new{images=31}});stage=5;return;}
                if(stage==5){if(!p.Status.StartsWith("request_failed",StringComparison.Ordinal))return;Need(p.Ready&&p.Session.SceneRevision==revision&&Cap(p,"points")==4&&Cap(p,"images")==10,"rejected budget disconnected or replaced valid scene");p.VerifyDesiredLoadRate("images",5);Send(p,new{type="budget_request",rates=new{images=5}});stage=6;return;}
                if(stage==6){if(Cap(p,"images")!=5)return;Stable(p);Need(!p.LoadReduced,"manual caps retained stale load warning");Go2ReplayVerification.Capture(p,Path.Combine(Output,"load-workspace.png"));File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{{"result","passed"},{"authentic_recording",true},{"injected_pressure",true},{"hardware_verified",false},{"device_frame_timings_verified",false},{"rate_reduction",true},{"visible_load_warning",true},{"rate_recovery",true},{"manual_cap_preserved",true},{"missing_timing_ignored",true},{"rejected_budget_retains_scene_connection",true},{"stable_source_membership",true},{"recovery_requests",recoveries}}.ToString());SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_LOAD_FEEDBACK_PASS");EditorApplication.Exit(0);}
            }catch(Exception error){SessionState.SetBool(Active,false);File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{{"result","failed"},{"stage",stage},{"clock",clock},{"error",error.ToString()},{"injected_pressure",true},{"hardware_verified",false}}.ToString());Debug.LogException(error);EditorApplication.Exit(1);}
        }
    }
}
