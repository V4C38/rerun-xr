using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;
namespace RerunXR.Presentation {
 public sealed partial class WorkspacePresenter {
  double nextNetworkPose;Task networkPoseTask,networkBudgetTask;double? selectedNetworkLimit=120;string networkDiagnostic;JObject networkDiagnosticStatus;
  void ResetNetworkDelivery(){nextNetworkPose=0;networkDiagnostic=null;networkDiagnosticStatus=null;networkPoseTask=null;networkBudgetTask=null;}
  public string NetworkButtonText=>Session?.IsLocal==true?UiLocalization.Text("Local recording"):Session?.NetworkNegotiated!=true?UiLocalization.Text("Net: legacy"):selectedNetworkLimit.HasValue?UiLocalization.Text("Net: ")+selectedNetworkLimit.Value.ToString("0",CultureInfo.InvariantCulture)+" Mbps":UiLocalization.Text("Net: uncapped");
  public string NetworkDiagnostic=>networkDiagnostic;
  public bool NetworkRecovery=>Session?.NetworkNegotiated==true&&networkDiagnostic!=null&&(!Ready||!motion.ContentReady);
  public string NetworkStatusText {get {if(Session?.IsLocal==true)return UiLocalization.Text("Local recording · prepared quality");var status=Session?.NetworkStatus;var budget=status?["budget"];var cap=(double?)budget?["max_bitrate_mbps"];
   if(networkDiagnostic!=null&&networkDiagnostic.IndexOf("memory",StringComparison.OrdinalIgnoreCase)>=0)return UiLocalization.Text("Network memory limit · reduce data or raise host budget");
   if(networkDiagnostic!=null)return UiLocalization.Text("Network cap rejected · ")+(cap.HasValue?UiLocalization.Text("active ")+cap.Value.ToString("0",CultureInfo.InvariantCulture)+" Mbps · ":"")+UiLocalization.Text("raise Mbps");
   if(status==null)return Session?.NetworkNegotiated==true?UiLocalization.Text("Network: awaiting measured transfer"):"";
   var forecast=(double?)budget?["forecast_bps"];var quality=(int?)budget?["jpeg_quality"];var reduced=(int?)budget?["reduced_clouds"]??0;
   return UiLocalization.Text("Net ")+(cap.HasValue?cap.Value.ToString("0",CultureInfo.InvariantCulture)+" Mbps":UiLocalization.Text("uncapped"))+(forecast.HasValue?UiLocalization.Text(" · est ")+(forecast.Value/1000000).ToString("0.0",CultureInfo.InvariantCulture):"")+(Session.NetworkMegabitsPerSecond.HasValue?UiLocalization.Text(" · wire ")+Session.NetworkMegabitsPerSecond.Value.ToString("0.0",CultureInfo.InvariantCulture):UiLocalization.Text(" · wire pending"))+(quality.HasValue?" · q"+quality:"")+(reduced>0?UiLocalization.Text(" · clouds ")+reduced:"")+((int?)budget?["rate_reduction_steps"]>0?UiLocalization.Text(" · rates reduced"):"");}}
  public void CycleNetworkBudget(){if(Session?.NetworkNegotiated!=true||Session.NetworkBudgetPending||networkBudgetTask!=null&&!networkBudgetTask.IsCompleted)return;var presets=new[]{120d,60d,30d,12d,240d,512d,1024d};var at=Array.IndexOf(presets,selectedNetworkLimit??120);networkBudgetTask=SetNetworkBudget(presets[(at+1)%presets.Length]);}
  public async Task SetNetworkBudget(double? mbps){var session=Session;if(session==null||lifetime==null)return;try{networkDiagnostic=null;await session.SetNetworkBudgetAsync(mbps,lifetime.Token);selectedNetworkLimit=mbps;}catch(OperationCanceledException){}catch(Exception error){if(Session==session)Status=UiLocalization.Text("Network budget: ")+error.Message;}}
  void NetworkRequestRejected(string code,string reason){if(code=="network_budget_unsatisfiable"||code=="network_budget_failed"){networkDiagnostic=reason;networkDiagnosticStatus=Session?.NetworkStatus;}}
  void UpdateNetworkDelivery(){
   if(Session?.NetworkNegotiated!=true||view==null||points==null||!Ready||Time.unscaledTimeAsDouble<nextNetworkPose||networkPoseTask!=null&&!networkPoseTask.IsCompleted)return;
   if(Session.NetworkStatus!=null&&!ReferenceEquals(Session.NetworkStatus,networkDiagnosticStatus)&&!Session.NetworkBudgetPending&&(Session.LastNetworkRequestId==0||(ulong?)Session.NetworkStatus?["budget"]?["request_id"]==Session.LastNetworkRequestId))networkDiagnostic=null;
   nextNetworkPose=Time.unscaledTimeAsDouble+.2;
   // A non-spatial view0 is not an observed camera. Desired membership
   // also fences the interval between an unsubscribe and its acknowledgement.
   var hero=points.SpatialViews?.HeroView;if(!hero.HasValue||subscriptionPending||subscriptionSending)return;
   var id=hero.Value;if(!Session.SubscribedViews.Contains(id)||WorkspacePanels==null||!WorkspacePanels.VisibleViews.Contains(id))return;
   // Only the actual hero camera is observed here; extra views remain neutral rather than guessed.
   var clip=view.projectionMatrix*view.worldToCameraMatrix*points.SceneMatrixFor(id);var values=new double[16];for(var i=0;i<16;i++)values[i]=clip[i];
   networkPoseTask=SendNetworkPose(id,values);
  }
  async Task SendNetworkPose(uint id,double[] matrix){var session=Session;try{if(session!=null&&lifetime!=null)await session.UpdateNetworkPoseAsync(new object[]{new{view_id=id,clip_from_root=matrix}},lifetime.Token);}catch(OperationCanceledException){}catch(Exception error){if(Session==session)Status=UiLocalization.Text("Network pose: ")+error.Message;}}
 }
}
