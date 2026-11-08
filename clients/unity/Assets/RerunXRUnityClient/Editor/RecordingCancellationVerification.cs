#if UNITY_EDITOR
using System;using System.IO;using System.Linq;using System.Reflection;using System.Threading;using System.Threading.Tasks;using Newtonsoft.Json.Linq;using RerunXR.Presentation;using RerunXR.Presentation.Connectivity;using UnityEngine;
namespace RerunXR.Spikes.Editor {
 public static class RecordingCancellationVerification {
  static void Need(bool value,string why){if(!value)throw new Exception("Recording cancellation: "+why);}
  static async Task Until(Func<bool> ready){var deadline=DateTime.UtcNow.AddSeconds(45);while(!ready()){Need(DateTime.UtcNow<deadline,"deadline");await Task.Delay(10);}}
  public static async Task Check(WorkspacePresenter p,string root,string output){
   foreach(bool staging in new[]{false,true}){
    p.ShowConnectionWizard();var wizard=p.ConnectionWizard;wizard.ShowLocalLibrary();Task opening=null;var previous=p.Session;
    Func<CancellationToken,Task> open=async token=>{await Until(()=>wizard.Interactive);token.ThrowIfCancellationRequested();opening=p.OpenLocalPackageAsync(Path.Combine(root,"dicom-mri-full"),token,true);await opening;};
    typeof(ConnectWizard).GetMethod("OpenRecording",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(wizard,new object[]{open,"MRI volume",null});
    if(staging)await Until(()=>p.Session!=previous&&p.Session!=null);else await Until(()=>wizard.Interactive);
    Need(wizard.TryControlRect("local-cancel",out var area),"visible opening must provide Cancel");var point=wizard.transform.TransformPoint(area.center);wizard.Pointer(new Ray(point-wizard.transform.forward*.1f,wizard.transform.forward),true,true);wizard.Release();
    Need(wizard.Page=="home"&&!p.Ready&&!p.MapBase.BaseVisible,"cancel did not return to an empty main menu");
    if(opening!=null)try{await opening;}catch(OperationCanceledException){}
    await Until(()=>p.Session==null);await Task.Delay(50);
    Need(!p.MapBase.BaseVisible&&!p.PlotPanels.Any()&&!p.TextPanels.Any()&&p.RecordedCanvases.CanvasCount==0,"cancel retained recording assets");
    var example=p.BundledRecordings.Single(e=>e.Id=="go2-moving");await p.OpenLocalPackageAsync(Path.Combine(root,"go2-moving"),CancellationToken.None,true,example);await Until(()=>p.Ready&&!p.Loading&&p.motion.ContentReady);
    Need(p.ActiveExampleId=="go2-moving"&&p.Session?.IsLocal==true&&p.PlotPanels.Count()==2,"new source after cancellation was cleared by stale completion");
   }
   File.WriteAllText(Path.Combine(output,"cancellation.json"),new JObject{{"result","passed"},{"actual_cancel_button",true},{"before_preparation_and_staging",true},{"scene_panels_and_circle_cleared",true},{"new_source_survives_old_completion",true},{"hardware_verified",false}}.ToString());
  }
 }
}
#endif
