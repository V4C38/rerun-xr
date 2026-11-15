#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Spikes.Editor {
 [InitializeOnLoad]
 public static class RecordedPinControlsVerification {
  const string Active="rerunxr.pin-controls.active",Deadline="rerunxr.pin-controls.deadline";
  const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
  static int stage,stable;static Task operation;static Vector3 wristFullPosition;static Quaternion wristFullRotation;
  static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"ui-audit","pin-controls");
  static RecordedPinControlsVerification(){EditorApplication.update+=Update;}
  static void Need(bool value,string message){if(!value)throw new InvalidOperationException("PIN controls: "+message);}
  public static void Run(){
   RecordedLabelsVerification.Verify();Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="running"}.ToString());
   Environment.SetEnvironmentVariable("RERUN_XR_TOKEN",null);Environment.SetEnvironmentVariable("RERUN_XR_CONNECT_CODE",null);Environment.SetEnvironmentVariable("RERUN_XR_VERIFY_ONBOARDING","1");
   EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();p.token="";p.endpoint="ws://127.0.0.1:1/ws";VerificationRenderPump.Install(p);
   SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(3).Ticks.ToString());EditorApplication.isPlaying=true;
  }
  static void Update(){
   if(!SessionState.GetBool(Active,false)||!EditorApplication.isPlaying)return;
   try{
    Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0")),"single recording admission timed out");
    var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p?.points?.Residency==null||p.Onboarding==null||p.ConnectionWizard==null||p.AssistantNarrator==null)return;
    if(operation!=null){if(!operation.IsCompleted)return;operation.GetAwaiter().GetResult();operation=null;}
    Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation error");
    if(stage==0){if(p.Onboarding.Running){p.Onboarding.Skip();return;}if(p.Onboarding.Closing)return;operation=p.OpenBundledRecordingAsync(p.BundledRecordings.Single(row=>row.Id=="go2-moving"),CancellationToken.None);stage=1;return;}
    if(stage==1){if(!p.Ready||!p.motion.ContentReady)return;p.CancelOpeningAutoplay();p.DiscardMenuPlaybackResume();p.Onboarding.CancelSampleIntroduction();p.ConnectionWizard.CloseMenu();operation=p.Session.SetPlayingAsync(false,CancellationToken.None);stage=2;return;}
    if(!p.Ready||p.Loading||!p.motion.ContentReady||!p.OpeningComplete||p.Session.PresentedRevision!=p.Session.SceneRevision)return;
    var labels=p.GetComponentsInChildren<RecordedSubjectAnnotation>(true).Where(row=>row.IsFor(p)).SelectMany(row=>row.GetComponentsInChildren<FeatureAnnotation>(true)).Where(row=>row.IsPresented).ToArray();
    if(labels.Length==0)return;var label=labels.Single(row=>row.GetComponentInChildren<PinGraphic>()!=null);
    var wrist=p.GetComponent<WristTimeline>();var panel=wrist?.Panel;if(panel==null)return;
    if(stage==2){RecordedLabelsVerification.VerifyRuntimePinControls(p);wrist.enabled=false;wristFullPosition=p.view.ViewportToWorldPoint(new Vector3(.72f,.72f,.65f));wristFullRotation=Quaternion.LookRotation(p.view.transform.forward,Vector3.up);panel.transform.SetPositionAndRotation(wristFullPosition,wristFullRotation);panel.transform.localScale=Vector3.one*.0003f;panel.GetComponent<Canvas>().enabled=true;panel.GetComponent<PanelReveal>().SetVisible(true);stage=3;return;}
    if(stage==3){
     // Match the production wrist driver: reveal composes onto a fresh full pose,
     // never onto the preceding frame's already collapsed transform.
     panel.transform.SetPositionAndRotation(wristFullPosition,wristFullRotation);panel.transform.localScale=Vector3.one*.0003f;
     panel.GetComponent<PanelReveal>().Apply(panel.EffectiveRect.height,1);panel.Refresh();if(!panel.Interactive||++stable<3)return;
     SixRecordingProof.RequireBound(p,"go2-moving");Need(p.SubjectPinEnabled&&p.SubjectPinControlAvailable,"source default subject follow missing");
     var input=p.GetComponent<TimelinePointerInput>();input.enabled=false;input.CancelCapturedInput();var wristButton=panel.transform.Find("Follow Object").GetComponent<Graphic>();
     Ray At(RectTransform rect){var point=rect.TransformPoint(rect.rect.center);return new Ray(point-rect.forward*.02f,rect.forward);}
     var wristRay=At(wristButton.rectTransform);PrepareAdmission(input,wristButton,wristRay);input.SubmitRay(wristRay,true);
     Need(input.WaitingForInputRelease&&p.SubjectPinEnabled,"early wrist PIN press was admitted: release_fence="+input.WaitingForInputRelease+" pinned="+p.SubjectPinEnabled+" route="+input.LastTargetKind);Age(wristButton);input.SubmitRay(wristRay,true);Need(input.WaitingForInputRelease&&p.SubjectPinEnabled,"held wrist PIN activated after delay");input.SubmitRay(wristRay,false);input.SubmitRay(wristRay,true);input.SubmitRay(wristRay,false);Need(!p.SubjectPinEnabled,"wrist PIN did not change shared source follow");
     var labelButton=label.transform.Find("Annotation label/Pin subject").GetComponent<Graphic>();var labelRay=At(labelButton.rectTransform);input.SubmitRay(labelRay,false);ButtonActivationGuard.Blocks(labelRay,input.NearestUiDistance(labelRay));Age(labelButton);input.SubmitRay(labelRay,true);input.SubmitRay(labelRay,false);Need(p.SubjectPinEnabled,"main label PIN did not restore shared source follow");
     var normal=p.Timeline;Need(normal!=null&&normal.Interactive,"normal floating timeline is not interactive");normal.Refresh();var normalButton=normal.transform.Find("Follow Object").GetComponent<Graphic>();var normalRay=At(normalButton.rectTransform);
     PrepareAdmission(input,normalButton,normalRay);input.SubmitRay(normalRay,true);Need(input.WaitingForInputRelease&&p.SubjectPinEnabled,"early normal-timeline Follow Object press admitted");Age(normalButton);input.SubmitRay(normalRay,true);Need(input.WaitingForInputRelease&&p.SubjectPinEnabled,"held normal-timeline Follow Object activated");input.SubmitRay(normalRay,false);input.SubmitRay(normalRay,true);input.SubmitRay(normalRay,false);Need(!p.SubjectPinEnabled,"normal timeline did not toggle shared source follow");input.SubmitRay(normalRay,true);input.SubmitRay(normalRay,false);Need(p.SubjectPinEnabled,"normal timeline did not restore shared source follow");
     foreach(var control in new[]{wristButton,normalButton})Need(control.GetComponentInChildren<Text>().text==UiLocalization.Text("Follow Object"),"Follow Object caption missing on a timeline presentation");
     Need(Vector3.Distance(panel.transform.TransformPoint(Vector3.left*500),panel.transform.TransformPoint(Vector3.right*500))>.29f,"wrist capture fixture retained a collapsed transform despite completed reveal");
     label.Advance(0);panel.Refresh();normal.Refresh();Capture(p,label.LabelRect,"subject-pin.png");Capture(p,panel.GetComponent<RectTransform>(),"wrist-pin.png");Capture(p,normal.GetComponent<RectTransform>(),"normal-pin.png");
     File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="passed",["recordings_opened"]=1,["recording"]="go2-moving",["manifest_sha256"]=p.LocalPackageIdentity,["vector_label_icon"]=true,["vector_wrist_icon"]=true,["vector_normal_timeline_icon"]=true,["timeline_caption"]=UiLocalization.Text("Follow Object"),["normal_timeline_admission_verified"]=true,["shared_subject_follow_owner"]=true,["head_follow_added"]=false,["early_press_rejected"]=true,["held_through_delay_rejected"]=true,["fresh_wrist_press_toggled"]=true,["label_press_restored_shared_state"]=true,["render"]="actual Unity application; wrist pose placed by software fixture",["hardware_verified"]=false,["subject"]=p.RecordedSubjectDiagnostics}.ToString());
     Debug.Log("RERUN_XR_PIN_CONTROLS_PASS source-bound subject/wrist vector icons, admission and shared state");SessionState.SetBool(Active,false);EditorApplication.Exit(0);
    }
   }catch(Exception error){SessionState.SetBool(Active,false);Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="failed",["stage"]=stage,["error"]=error.ToString()}.ToString());Debug.LogException(error);EditorApplication.Exit(1);}
  }
  static void PrepareAdmission(TimelinePointerInput input,Graphic button,Ray ray){
   // EditorApplication.update can run several times before the next rendered
   // frame. Materialize the newly revealed canvas before testing its visibility clock.
   input.SubmitRay(ray,false);Canvas.ForceUpdateCanvases();
   var rect=button.rectTransform;Need(new Plane(rect.forward,rect.position).Raycast(ray,out var hit)&&hit>=0&&rect.rect.Contains((Vector2)rect.InverseTransformPoint(ray.GetPoint(hit))),"admission fixture ray misses canonical button");
   float nearest=input.NearestUiDistance(ray);Need(Mathf.Abs(nearest-hit)<=.002f,"admission fixture targets nearer UI: button="+button.name+" hit="+hit+" nearest="+nearest);
   var guard=button.GetComponent<ButtonActivationGuard>();Need(guard!=null,"visible follow control has no shared admission owner");ButtonActivationGuard.Rearm(button);
   Need(!guard.Admitted&&(bool)typeof(ButtonActivationGuard).GetField("visible",Private).GetValue(guard),"admission fixture is not visibly rendered: button="+button.name+" enabled="+button.isActiveAndEnabled+" canvas="+button.canvas.isActiveAndEnabled+" inherited_alpha="+button.canvasRenderer.GetInheritedAlpha());
   Need(ButtonActivationGuard.Blocks(ray,nearest),"fresh visible canonical follow control did not block early press");
  }
  static void Age(Graphic button){typeof(ButtonActivationGuard).GetField("appeared",Private).SetValue(button.GetComponent<ButtonActivationGuard>(),Time.realtimeSinceStartupAsDouble-1);}
  static void Capture(WorkspacePresenter p,RectTransform target,string name){var rotation=p.view.transform.rotation;float fov=p.view.fieldOfView;try{p.view.transform.LookAt(target.TransformPoint(target.rect.center),Vector3.up);p.view.fieldOfView=name.StartsWith("subject")?22:32;Canvas.ForceUpdateCanvases();Go2ReplayVerification.Capture(p,Path.Combine(Output,name));
    var canvas=target.GetComponentInParent<Canvas>();var audit=new JObject{["target"]=target.name,["position"]=target.position.ToString(),["rect"]=target.rect.ToString(),["scale"]=new JArray(target.lossyScale.x,target.lossyScale.y,target.lossyScale.z),["world_width"]=Vector3.Distance(target.TransformPoint(new Vector3(target.rect.xMin,0,0)),target.TransformPoint(new Vector3(target.rect.xMax,0,0))),["camera"]=p.view.transform.position.ToString(),["camera_forward"]=p.view.transform.forward.ToString(),["canvas_enabled"]=canvas?.enabled,["group_alpha"]=canvas?.GetComponent<CanvasGroup>()?.alpha,["graphics"]=new JArray(canvas.GetComponentsInChildren<Graphic>(true).Select(graphic=>new JObject{["name"]=graphic.name,["enabled"]=graphic.isActiveAndEnabled,["culled"]=graphic.canvasRenderer.cull,["alpha"]=graphic.canvasRenderer.GetInheritedAlpha(),["position"]=graphic.transform.position.ToString(),["viewport"]=p.view.WorldToViewportPoint(graphic.transform.position).ToString(),["material"]=graphic.material?.shader?.name}))};File.WriteAllText(Path.Combine(Output,name+".json"),audit.ToString());}finally{p.view.transform.rotation=rotation;p.view.fieldOfView=fov;}}
 }
}
#endif
