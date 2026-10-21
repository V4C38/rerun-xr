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
namespace RerunXR.Spikes.Editor {
/// <summary>Production replay/controls/telemetry test. Egress is measured on the
/// host's monotonic clock; this does not certify physical Wi-Fi throughput.</summary>
[InitializeOnLoad] public static class NetworkReplayVerification {
 const string Active="rerunxr.network.verify",Deadline="rerunxr.network.deadline";
 static int stage;static long target,revision;static string[] members;static double wait;static Task request;
 static bool InitialMode=>SessionState.GetBool("rerunxr.network.initial",false);
 static bool DepthMode=>SessionState.GetBool("rerunxr.network.depth",false);
 static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"network-next",InitialMode?"unity-initial-recovery":DepthMode?"unity-depth-recovery":"unity-replay");
 static NetworkReplayVerification(){EditorApplication.update+=Update;}
 static void Need(bool value,string reason){if(!value)throw new InvalidOperationException("Network replay: "+reason);}
 public static void Run(){Start(false);}
 public static void RunDepthRecovery(){Start(true);}
 public static void RunInitialRecovery(){Start(true,true);}
 static void Start(bool depth,bool initial=false){SessionState.SetBool("rerunxr.network.initial",initial);SessionState.SetBool("rerunxr.network.depth",depth);Directory.CreateDirectory(Output);WalkingSkeletonBuild.Configure();EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(6).Ticks.ToString(CultureInfo.InvariantCulture));EditorApplication.isPlaying=true;}
 static string[] Members(WorkspacePresenter p)=>p.Session.Scene.Representations.Select(e=>e.Key+":"+e.kind).OrderBy(s=>s,StringComparer.Ordinal).ToArray();
 static bool AtCap(WorkspacePresenter p,double value)=>(double?)p.Session.NetworkStatus?["budget"]?["max_bitrate_mbps"]==value&&!p.Session.NetworkBudgetPending;
 static void Update(){if(!SessionState.GetBool(Active,false))return;try{
 Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0"),CultureInfo.InvariantCulture),"deadline stage "+stage);
 if(!EditorApplication.isPlaying)return;var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p==null)return;Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation error");
 if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
 if(InitialMode&&stage==8){InitialUpdate(p);return;}
 if(!p.Ready||p.Session?.ActiveTimeline==null||p.Loading)return;
 if(DepthMode){DepthUpdate(p);return;}
 if(stage==0){Need(p.Session.NetworkNegotiated,"normal product path did not negotiate network delivery");if(!AtCap(p,120))return;target=Math.Max(p.Session.ActiveTimeline.range[0],p.Session.ActiveTimeline.range[1]-2_000_000_000);revision=p.Session.SceneRevision;request=p.Session.SendAsync(new{type="time_request",t=target,mode="paused"},CancellationToken.None);stage=1;return;}
 if(stage==1){if(p.Session.Timeline.Current.t!=target||p.Session.Scene.Cursor!=target||p.Session.SceneRevision<=revision)return;members=Members(p);Need(members.Length>0,"authentic source has no presentations");Need(p.Session.Scene.Representations.Any(e=>e.kind=="points"),"authentic Go2 points missing");request=p.SetNetworkBudget(1024);stage=2;return;}
 if(stage==2){if(!AtCap(p,1024))return;Need(members.SequenceEqual(Members(p)),"raising cap changed source membership");Need(p.Session.Timeline.Current.t==target,"raising cap moved source cursor");request=p.SetNetworkBudget(120);stage=3;return;}
 if(stage==3||stage==9){if(!AtCap(p,120))return;Need(members.SequenceEqual(Members(p)),"restoring cap changed source membership");revision=p.Session.SceneRevision;request=p.Session.SendAsync(new{type="budget_request",budgets=new{max_bitrate_mbps=0}},CancellationToken.None);stage=4;return;}
 if(stage==4){if(!p.Status.StartsWith("request_failed",StringComparison.Ordinal))return;Need(p.Ready&&p.Session.SceneRevision==revision&&AtCap(p,120),"rejected cap replaced valid scene or connection");request=p.Session.SendAsync(new{type="time_request",t=target-1_000_000_000,mode="paused"},CancellationToken.None);stage=5;return;}
 if(stage==5){if(p.Session.Timeline.Current.t!=target-1_000_000_000)return;request=p.Session.SendAsync(new{type="time_request",t=target,mode="paused"},CancellationToken.None);stage=6;return;}
 if(stage==6){if(p.Session.Timeline.Current.t!=target)return;Need(members.SequenceEqual(Members(p)),"reverse/repeat seek lost source membership");Need(p.Session.NetworkStatus["segments"].Value<ulong>()>0,"production immutable resources did not use segmented transfer");wait=EditorApplication.timeSinceStartup;stage=7;return;}
 if(stage==7){if(EditorApplication.timeSinceStartup-wait<1)return;Need(p.NetworkStatusText.Contains("120 Mbps"),"active cap is not visible");var timeline=UnityEngine.Object.FindFirstObjectByType<TimelinePanel>();timeline.Refresh();Canvas.ForceUpdateCanvases();Need(timeline.Rendering,"functional control panel is hidden");Need(p.Session.NetworkStatus["wire_bytes"].Value<ulong>()>0,"actual egress counters absent");Go2ReplayVerification.Capture(p,Path.Combine(Output,"network-workspace.png"));File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{{"result","passed"},{"authentic_go2",true},{"default_mbps",120},{"high_profile_mbps",1024},{"stable_membership",true},{"reverse_repeat",true},{"rejected_transaction_retains_scene",true},{"segmented_resources",true},{"status",p.Session.NetworkStatus.DeepClone()},{"hardware_wifi_verified",false}}.ToString());SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_NETWORK_REPLAY_PASS");EditorApplication.Exit(0);}
 }catch(Exception error){SessionState.SetBool(Active,false);File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{{"result","failed"},{"stage",stage},{"error",error.ToString()}}.ToString());Debug.LogException(error);EditorApplication.Exit(1);}}
 static void DepthUpdate(WorkspacePresenter p){
  if(stage==0){Need(p.Session.NetworkNegotiated,"network negotiation missing");if(!AtCap(p,120))return;target=Math.Max(p.Session.ActiveTimeline.range[0],p.Session.ActiveTimeline.range[1]-2_000_000_000);revision=p.Session.SceneRevision;request=p.Session.SendAsync(new{type="time_request",t=target,mode="paused"},CancellationToken.None);stage=1;return;}
  if(stage==1){if(p.Session.Timeline.Current.t!=target||p.Session.Scene.Cursor!=target||p.Session.SceneRevision<=revision)return;Need(p.Session.Scene.Representations.Any(e=>e.kind=="depth"),"authentic depth floor source missing");members=Members(p);revision=p.Session.SceneRevision;request=p.SetNetworkBudget(1);stage=2;return;}
  if(stage==2){if(p.Session.NetworkBudgetPending||string.IsNullOrEmpty(p.NetworkDiagnostic))return;Need(p.Ready&&p.Session.SceneRevision==revision&&AtCap(p,120),"unsatisfiable depth floor changed valid scene: ready="+p.Ready+", revision="+p.Session.SceneRevision+", expected="+revision+", cursor="+p.Session.Scene.Cursor+", target="+target+", cap="+p.Session.NetworkStatus?["budget"]?["max_bitrate_mbps"]);Need(p.Session.Timeline.Current.t==target&&members.SequenceEqual(Members(p)),"failed cap changed source time/membership");Need(p.NetworkStatusText.Contains("rejected"),"rejection notice missing");if(InitialMode){p.Connect();stage=8;return;}var panel=p.Timeline;if(!panel.Interactive)return;Go2ReplayVerification.Capture(p,Path.Combine(Output,"network-rejected-workspace.png"));var local=TimelinePanel.NetworkRect.center;var world=panel.transform.TransformPoint(new Vector3(local.x,local.y,0));var ray=new Ray(world-panel.transform.forward*.5f,panel.transform.forward);panel.Pointer(ray,true,true);Need(panel.Captured,"network control did not capture pointer");panel.Pointer(ray,false,false);Need(!panel.Captured,"network control did not release pointer");stage=3;return;}
  if(stage==3||stage==9){if(!AtCap(p,120)||p.Session.SceneRevision<=(InitialMode?0:revision)||!string.IsNullOrEmpty(p.NetworkDiagnostic))return;Need(members.SequenceEqual(Members(p))&&p.Session.Timeline.Current.t==target,"pointer recovery changed source facts");Go2ReplayVerification.Capture(p,Path.Combine(Output,"network-recovered-workspace.png"));File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{{"result","passed"},{"authentic_rgbd",!InitialMode},{"synthetic_initial_floor_fixture",InitialMode},{"initial_no_scene_recovery",InitialMode},{"minimum_rate_floor_rejection",true},{"valid_scene_retained",true},{"actual_timeline_pointer_capture_release",true},{"restored_mbps",120},{"status",p.Session.NetworkStatus.DeepClone()},{"hardware_wifi_verified",false}}.ToString());SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_NETWORK_DEPTH_RECOVERY_PASS");EditorApplication.Exit(0);}
 }

 static void InitialUpdate(WorkspacePresenter p){
  if(p.Session?.NetworkNegotiated!=true||string.IsNullOrEmpty(p.NetworkDiagnostic))return;
  Need(!p.Ready&&p.Session.SceneRevision==0&&p.Session.NetworkStatus==null,"fixture did not reject its first1Mbps scene");
  Need(p.NetworkRecovery,"initial cap recovery not exposed");var panel=p.Timeline;if(!panel.Interactive)return;
  target=p.Session.Timelines.Single(t=>t.name=="recording").range[0];Go2ReplayVerification.Capture(p,Path.Combine(Output,"initial-cap-rejected.png"));
  var local=TimelinePanel.NetworkRect.center;var world=panel.transform.TransformPoint(new Vector3(local.x,local.y,0));var ray=new Ray(world-panel.transform.forward*.5f,panel.transform.forward);panel.Pointer(ray,true,true);Need(panel.Captured,"initial recovery control did not capture pointer");panel.Pointer(ray,false,false);stage=9;
 }

}}
