#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Real original recording through an owned loopback proxy; actual disconnect, restore and pointer cancel/retry.</summary>
    [InitializeOnLoad]
    public static class TransportRecoveryVerification
    {
        const string Active="rerunxr.recovery.active",Deadline="rerunxr.recovery.deadline";
        static int stage,stable,pointers,gpuChecks,cancelAttempts;
        static double nextProgress;
        static long cursor,sceneRevision;static string timeline,store;
        static uint hiddenView,hiddenSource;static bool hasHiddenView,hasHiddenSource,rateRequested;
        static RerunXRSession first,second;static Task request;static double since;
        static string Output=>Environment.GetEnvironmentVariable("RERUN_XR_RECOVERY_OUTPUT")??Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"transport-recovery");
        static TransportRecoveryVerification(){EditorApplication.update+=Update;}
        static void Need(bool value,string why){if(!value)throw new InvalidOperationException("Transport recovery replay: "+why);}
        public static void Run()
        {
            Need(long.TryParse(Environment.GetEnvironmentVariable("RERUN_XR_RECOVERY_TIME"),NumberStyles.Integer,CultureInfo.InvariantCulture,out cursor),"set an independently verified original source cursor");
            Need(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RERUN_XR_RECOVERY_CONTROL_NONCE")),"start the owned recovery-proxy first");
            Directory.CreateDirectory(Output);WalkingSkeletonBuild.Configure();EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(8).Ticks.ToString(CultureInfo.InvariantCulture));EditorApplication.isPaused=false;EditorApplication.isPlaying=true;
        }
        static async Task Control(string command)
        {
            var port=Environment.GetEnvironmentVariable("RERUN_XR_RECOVERY_CONTROL_PORT")??"8820";var nonce=Environment.GetEnvironmentVariable("RERUN_XR_RECOVERY_CONTROL_NONCE");
            using var client=new HttpClient{Timeout=TimeSpan.FromSeconds(4)};using var response=await client.PostAsync("http://127.0.0.1:"+port+"/"+command+"?"+nonce,new StringContent(""));response.EnsureSuccessStatusCode();
        }
        static bool RateAccepted(WorkspacePresenter p)=>p.Session.NetworkNegotiated?(int?)p.Session.NetworkStatus?["budget"]?["desired_rates"]?["points"]==7:p.Session.Scene.ClassRates.TryGetValue("points",out var actual)&&actual==7;
        static bool RatePolicyReady(WorkspacePresenter p)=>p.Session.Scene.ClassRates.TryGetValue("points",out var effective)&&effective<=7&&effective>=p.Session.Scene.MinimumRate;
        static bool Settled(WorkspacePresenter p)=>p.Session!=null&&p.Ready&&!p.Loading&&p.RecoveryState==RecoveryPhase.Connected&&p.Session.Scene.MatchesCursor(timeline,cursor)&&p.SubscriptionStateSettled&&(!rateRequested||(RateAccepted(p)&&RatePolicyReady(p)))&&++stable>=8;
        static void CheckRestored(WorkspacePresenter p)
        {
            Need((string)p.Session.Recording["store_id"]==store,"original StoreID changed");
            Need(p.Session.Timeline.Current.mode=="paused"&&p.Session.Timeline.Current.speed==.5,"original mode/speed changed");
            if(hasHiddenView){
                Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"subscription-fence-stage-"+stage+".json"),new JObject{["stage"]=stage,["hidden_view"]=hiddenView,["locally_visible"]=p.WorkspacePanels.VisibleViews.Contains(hiddenView),["authoritative_subscribed"]=p.Session.SubscribedViews.Contains(hiddenView),["desired_views"]=new JArray(p.WorkspacePanels.VisibleViews),["acknowledged_views"]=new JArray(p.Session.SubscribedViews),["fence_settled"]=p.SubscriptionStateSettled}.ToString());
                Need(!p.WorkspacePanels.VisibleViews.Contains(hiddenView)&&!p.Session.SubscribedViews.Contains(hiddenView),"hidden view membership was not restored with ACK");
            }
            if(hasHiddenSource)Need(!p.WorkspacePanels.SourceVisible(hiddenSource),"hidden source path was not restored");
            Need(RateAccepted(p),"explicit user class-rate intent was not authoritatively accepted");
            Need(p.Session.Scene.ClassRates.TryGetValue("points",out var effectiveRate)&&effectiveRate<=7&&effectiveRate>=p.Session.Scene.MinimumRate,"effective rate escaped requested class cap/minimum policy");
            File.WriteAllText(Path.Combine(Output,"query-ack-stage-"+stage+".json"),new JObject{["network_negotiated"]=p.Session.NetworkNegotiated,["requested_points_hz"]=7,["authoritative_desired_points_hz"]=p.Session.NetworkStatus?["budget"]?["desired_rates"]?["points"],["effective_points_hz"]=effectiveRate,["minimum_hz"]=p.Session.Scene.MinimumRate,["network_reason"]=p.Session.NetworkStatus?["budget"]?["reason"]}.ToString());
            Need(!p.Session.Links.Current.HasValue,"clock group was rejoined automatically");
            int count=0;foreach(var id in p.Session.Scene.Representations.Where(e=>e.kind=="mesh"&&p.WorkspacePanels.SourceVisible(e.entity_idx)).SelectMany(e=>e.blob_ids).Distinct()){
                var frame=p.Session.Blobs.Get(id);var resource=p.points.Residency.Mesh(id);if(frame==null||resource==null)continue;
                var values=new uint[(frame.Length-BinaryHeader.Size)/4];resource.Buffer.GetData(values);var bytes=new byte[values.Length*4];Buffer.BlockCopy(values,0,bytes,0,bytes.Length);Need(bytes.SequenceEqual(frame.Skip(BinaryHeader.Size)),"restored production GPU mesh differs from original payload");count++;
            }Need(count>0,"choose a real source/cursor with an admitted visible mesh");gpuChecks+=count;
        }
        static void Click(WorkspacePresenter p,string name)
        {
            var wizard=p.ConnectionWizard;Need(wizard!=null&&wizard.Interactive&&wizard.TryControlRect(name,out _),"missing pointer control "+name);wizard.TryControlRect(name,out var rect);
            var ray=new Ray(wizard.transform.TransformPoint(new Vector3(rect.center.x,rect.center.y,-100)),wizard.transform.forward);var input=UnityEngine.Object.FindFirstObjectByType<TimelinePointerInput>();Need(input!=null,"production pointer missing");input.SubmitRay(ray,false,2);input.SubmitRay(ray,true,2);input.SubmitRay(ray,false,2);pointers++;
        }
        static void Update()
        {
            if(!SessionState.GetBool(Active,false))return;
            try{
                Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0"),CultureInfo.InvariantCulture),"timeout stage "+stage);
                if(!EditorApplication.isPlaying)return;var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p==null)return;
                if(EditorApplication.timeSinceStartup>=nextProgress){nextProgress=EditorApplication.timeSinceStartup+.5;var status=p.Status??"";Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"progress.json"),new JObject{["composition"]=p.RecoveryDiagnostics,["stage"]=stage,["recovery_phase"]=p.RecoveryState.ToString(),["recovery_status"]=p.RecoveryStatus,["status"]=status.Substring(0,Math.Min(512,status.Length)),["ready"]=p.Ready,["loading"]=p.Loading,["subscription_settled"]=p.SubscriptionStateSettled,["desired_views"]=new JArray(p.WorkspacePanels?.VisibleViews??Array.Empty<uint>()),["acknowledged_views"]=new JArray(p.Session?.SubscribedViews??Array.Empty<uint>()),["recording"]=p.Session?.Recording?["store_id"],["cursor"]=p.Session?.Scene.Cursor,["gpu_scene_revision"]=p.Session?.SceneRevision}.ToString());}
                Need(p.RecoveryState!=RecoveryPhase.SourceUnavailable&&p.RecoveryState!=RecoveryPhase.ConnectionFailed&&p.RecoveryState!=RecoveryPhase.ShutdownBlocked,"terminal recovery failure: "+p.RecoveryState+" · "+p.RecoveryStatus);

                if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
                if(stage==0){if(p.Session?.ActiveTimeline==null||p.Session.Recording==null)return;first=p.Session;store=(string)first.Recording["store_id"];timeline=first.ActiveTimeline.name;cursor=long.Parse(Environment.GetEnvironmentVariable("RERUN_XR_RECOVERY_TIME"),CultureInfo.InvariantCulture);sceneRevision=first.SceneRevision;request=first.SendAsync(new{type="time_request",timeline,t=cursor,mode="paused",speed=.5},CancellationToken.None);stage=1;return;}
                if(stage==1){if(p.Session.SceneRevision<=sceneRevision||!Settled(p))return;
                    var views=p.Session.Blueprint["views"]as JArray;var hide=views?.FirstOrDefault(v=>(string)v["class"]=="Spatial2D");if(hide!=null){hiddenView=(uint)hide["view_id"];hasHiddenView=true;p.WorkspacePanels.SetViewVisible(hiddenView,false);}
                    var source=p.Session.Scene.Representations.FirstOrDefault(e=>e.kind=="points");if(source!=null){hiddenSource=source.entity_idx;hasHiddenSource=true;p.WorkspacePanels.SetSourceVisible(hiddenSource,false);}rateRequested=true;p.VerifyDesiredLoadRate("points",7);request=p.Session.SendAsync(new{type="budget_request",rates=new System.Collections.Generic.Dictionary<string,int>{{"points",7}}},CancellationToken.None);stable=0;stage=2;return;}
                if(stage==2){if(!Settled(p))return;CheckRestored(p);request=Control("drop");stable=0;stage=3;return;}
                if(stage==3){if(p.Session==null||ReferenceEquals(first,p.Session)||!Settled(p))return;CheckRestored(p);second=p.Session;request=Control("offline");stage=4;return;}
                if(stage==4){if(p.RecoveryState!=RecoveryPhase.Backoff&&p.RecoveryState!=RecoveryPhase.RetryRequired)return;Click(p,"recovery-cancel");since=EditorApplication.timeSinceStartup;cancelAttempts=p.RecoveryAttempts;stage=5;return;}
                if(stage==5){if(EditorApplication.timeSinceStartup-since<1.2)return;Need(p.RecoveryState==RecoveryPhase.Stopped&&p.RecoveryAttempts==cancelAttempts,"cancel scheduled another transport attempt");request=Control("online");stage=6;return;}
                if(stage==6){Click(p,"recovery-retry");stable=0;stage=7;return;}
                if(stage==7){if(p.Session==null||ReferenceEquals(second,p.Session)||!Settled(p))return;CheckRestored(p);var input=UnityEngine.Object.FindFirstObjectByType<TimelinePointerInput>();input.RequireInputRelease();Need(input.WaitingForInputRelease,"input release gate missing");input.SubmitRay(new Ray(Vector3.zero,Vector3.forward),true,2);Need(input.WaitingForInputRelease,"held input rearmed after loss");input.SubmitRay(new Ray(Vector3.zero,Vector3.forward),false,2);Need(!input.WaitingForInputRelease,"real release did not unblock fresh input");
                    Write(new JObject{["result"]="passed",["original_store_id"]=store,["original_cursor"]=cursor,["mode"]="paused",["speed"]=.5,["real_transport_interruptions"]=2,["gpu_payload_checks"]=gpuChecks,["pointer_actions"]=pointers,["hidden_view_restored"]=hasHiddenView,["hidden_source_restored"]=hasHiddenSource,["hardware_verified"]=false});SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_TRANSPORT_RECOVERY_REPLAY_PASS");EditorApplication.Exit(0);
                }
            }catch(Exception error){Write(new JObject{["result"]="failed",["stage"]=stage,["error"]=error.ToString()});SessionState.SetBool(Active,false);Debug.LogException(error);EditorApplication.Exit(1);}
        }
        static void Write(JObject value){Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),value.ToString());}
    }
}
#endif
