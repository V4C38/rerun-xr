using System.Linq;
using System.Collections.Generic;
using UnityEngine;
namespace RerunXR.Presentation {
 public sealed partial class OnboardingController {
  System.Action afterHighlight;TutorialStep? pendingStep;float exitAge,exitProgress;bool LeavingHighlight;
  int exitCircleCount;Vector3 exitLeaderStart,exitLeaderMiddle,exitLeaderEnd;
  void BeginHighlightExit(){exitCircleCount=circleOutline.positionCount;exitLeaderStart=leader.GetPosition(0);exitLeaderMiddle=leader.GetPosition(1);exitLeaderEnd=leader.GetPosition(2);LeavingHighlight=true;exitAge=0;exitProgress=Mathf.Clamp01(highlightAge/theme.tutorialOutlineSeconds);}
  void CancelHighlightExit(){LeavingHighlight=false;pendingStep=null;afterHighlight=null;}
  void AdvanceHighlightExit(float dt){UpdateTarget();exitCircleCount=circleOutline.positionCount;exitLeaderStart=leader.GetPosition(0);exitLeaderMiddle=leader.GetPosition(1);exitLeaderEnd=leader.GetPosition(2);exitAge+=dt;float t=Mathf.Clamp01(exitAge/.55f);float shape=1-Mathf.SmoothStep(0,1,(exitAge-.3f)/.25f),line=1-Mathf.SmoothStep(0,1,(exitAge-.15f)/.15f),label=1-Mathf.SmoothStep(0,1,exitAge/.15f);outline.Progress=exitProgress*shape;outline.Refresh();var c=theme.tutorialAccent;c.a=shape;leader.SetPosition(1,Vector3.Lerp(exitLeaderStart,exitLeaderMiddle,line));leader.SetPosition(2,Vector3.Lerp(exitLeaderStart,exitLeaderEnd,line));if(circleOutline.enabled)circleOutline.positionCount=Mathf.Max(2,Mathf.CeilToInt(exitCircleCount*shape));outline.color=c;leader.startColor=leader.endColor=c;circleOutline.startColor=circleOutline.endColor=c;calloutRoot.GetComponent<CanvasGroup>().alpha=label;silhouette.Progress=outline.Progress;if(t>=1){var next=pendingStep;var action=afterHighlight;CancelHighlightExit();SetVisuals(false);calloutRoot.GetComponent<CanvasGroup>().alpha=1;silhouette.Visible=false;highlightAge=0;if(next.HasValue)EnterNow(next.Value);else action?.Invoke();}}
  RectTransform narrationProtectedLabel;
  public void CollectNarrationProtectedUi(List<RectTransform> result){
   if(narrationProtectedLabel==null||calloutRoot==null||!calloutRoot.activeInHierarchy||!calloutRoot.GetComponent<Canvas>().enabled||calloutRoot.GetComponent<CanvasGroup>().alpha<=.001f)return;
   result.Add(narrationProtectedLabel);
  }
  // Placement follows visible authored UI, independently of speech ownership.
  // The final assistant label follows the sphere itself and cannot be its anchor.
  public bool TryPlacementText(out Transform frame,out Rect bounds,out string identity){
   frame=null;bounds=default;identity=null;
   if(Step==TutorialStep.Assistant||narrationProtectedLabel==null||calloutRoot==null||!calloutRoot.activeInHierarchy||!calloutRoot.GetComponent<Canvas>().enabled||calloutRoot.GetComponent<CanvasGroup>().alpha<=.001f)return false;
   frame=narrationProtectedLabel;bounds=narrationProtectedLabel.rect;identity="guidance:"+GetInstanceID()+":"+Step+":"+guidanceRevision;return true;
  }
  string guidanceCue;long guidanceRevision;bool guidanceAttempted;
  void RetireGuidanceNarration(float fadeSeconds=.15f){var id=guidanceCue;guidanceCue=null;var narrator=NarratorCoordinator.Active;if(id!=null&&narrator?.Coordinator.CurrentFocus?.Id==id)narrator.RetireAuthoredNarration(id,fadeSeconds);}
  void ResetGuidanceNarration(){RetireGuidanceNarration();guidanceAttempted=false;guidanceRevision++;}
  bool GuidanceNarrationFinished {
   get {
    if(owner.AssistantNarrator==null)return true;
    if(guidanceCue!=null)return owner.AssistantNarrator.AuthoredCueFinished(guidanceCue)||guidanceCue==robotPlaybackNarrationCue&&RobotPlaybackNarrationRetired;
    // Manipulation and gaze can finish before the guidance label appears. Keep
    // the stage alive until its instruction has actually been presented/spoken.
    return Step!=TutorialStep.Move&&Step!=TutorialStep.Scale&&Step!=TutorialStep.Camera&&Step!=TutorialStep.Play&&Step!=TutorialStep.Entities&&Step!=TutorialStep.AccumulatedMap;
   }
  }
  void NarratePresentedGuidance(Transform targetFrame,Rect targetBounds,bool spatial,bool outlineOnly=false){
   var narrator=NarratorCoordinator.Active;
   if(guidanceAttempted){if(GuidanceNarrationFinished||guidanceCue!=null&&narrator?.Coordinator.State.ActiveSpeech?.Id==guidanceCue)return;guidanceAttempted=false;}
   if(LeavingHighlight||narrator==null||Narration.Visible||!outlineOnly&&(calloutRoot==null||!calloutRoot.activeInHierarchy||calloutRoot.GetComponent<CanvasGroup>().alpha<.99f))return;
   var id=GuidanceId(Step);if(id==null)return;
   guidanceCue="guidance:"+NarrationScope;
   var presentedStep=Step;var lastAnchor=spatial?owner.MapBase.Center:targetFrame.TransformPoint(targetBounds.center);
   Vector3 ResolveAnchor(){if(Step==presentedStep&&TryTarget(out var frame,out var bounds,out _))lastAnchor=spatial?owner.MapBase.Center:frame.TransformPoint(bounds.center);return lastAnchor;}
   guidanceAttempted=narrator.TryNarrateLabel(guidanceCue,AuthoredNarrationCatalogue.Current.Get(id).Text,ResolveAnchor)&&narrator.Coordinator.State.ActiveSpeech?.Id==guidanceCue;
  }
  float highlightAge;bool labelPlaced;Vector3 labelLocalPoint;float labelScaleAtPlacement,labelTargetScale;int labelSide;
  string assistantNarrationCue;bool assistantNarrationStarted;
  public string AssistantNarrationCueId=>assistantNarrationCue;
  public bool AssistantIntroductionComplete=>assistantNarrationStarted&&owner.AssistantNarrator!=null&&owner.AssistantNarrator.AuthoredCueCompleted(assistantNarrationCue);
  string robotPlaybackNarrationCue;bool robotPlaybackNarrationStarted;
  public string RobotPlaybackNarrationCueId=>robotPlaybackNarrationCue;
  public bool RobotPlaybackNarrationComplete=>robotPlaybackNarrationStarted&&owner.AssistantNarrator!=null&&owner.AssistantNarrator.AuthoredCueCompleted(robotPlaybackNarrationCue);
  public bool RobotPlaybackNarrationRetired=>robotPlaybackNarrationStarted&&!RobotPlaybackNarrationComplete&&owner.AssistantNarrator?.Coordinator.State.ActiveSpeech?.Id!=robotPlaybackNarrationCue;
  bool RobotPlaybackNarrationFinished=>RobotPlaybackNarrationComplete||RobotPlaybackNarrationRetired;
  void BeginRobotPlaybackNarration(){robotPlaybackNarrationStarted=false;robotPlaybackNarrationCue="tutorial-robot-playback:"+NarrationScope;AdvanceRobotPlaybackNarration();}
  void AdvanceRobotPlaybackNarration(){
   // One accepted cue per lesson entry. A PIN press can cancel speech; it
   // must not turn that user cancellation into another authored playback.
   if(robotPlaybackNarrationStarted)return;
   if(LeavingHighlight||Narration.Visible||owner.AssistantNarrator==null)return;
   // This explicit instruction is independent of the persistent, silent subject label.
   var narrator=owner.AssistantNarrator;var text=AuthoredNarrationCatalogue.Current.Get("guidance.robot-playback").Text;
   if(narrator.TryNarrateLabel(robotPlaybackNarrationCue,text,()=>owner.TryRecordedSubjectHighlight(out var point)?point:owner.MapBase.Center)&&narrator.Coordinator.State.ActiveSpeech?.Id==robotPlaybackNarrationCue){robotPlaybackNarrationStarted=true;guidanceCue=robotPlaybackNarrationCue;}
  }
  float AngularWidth(Vector3 point,float degrees)=>2*Mathf.Max(.05f,Vector3.Distance(owner.view.transform.position,point))*Mathf.Tan(degrees*Mathf.Deg2Rad*.5f);
  void UpdateAssistantHighlight(bool advanceClock=true){
   outlineRoot.SetActive(false);silhouette.Visible=false;
   var narrator=owner.AssistantNarrator;
   bool ready=TryTarget(out var frame,out _,out _)&&HighlightReady(frame)&&narrator!=null&&narrator.SphereRenderingReady;
   circleOutline.enabled=ready;calloutRoot.SetActive(ready);if(!ready)return;
   // This outline observes the actual rendered body; it never becomes an anchor for its motion.
   outlineFrame=frame;if(advanceClock)highlightAge+=PresentationTime.DeltaTime;
   var center=narrator.SpherePosition;var camera=owner.view.transform;
   float radius=(NarratorOrbPresenter.MaximumVisualRadius+NarratorOrbPresenter.DecorativeMotionRadius)*narrator.SphereScale+.012f;
   int count=Mathf.Max(2,Mathf.CeilToInt(96*Mathf.Clamp01(highlightAge/theme.tutorialOutlineSeconds)));
   circleOutline.positionCount=count;circleOutline.widthCurve=AnimationCurve.Constant(0,1,1);circleOutline.widthMultiplier=AngularWidth(center,theme.tutorialStrokeDegrees);circleOutline.startColor=circleOutline.endColor=theme.tutorialAccent;
   for(int i=0;i<count;i++){float angle=i*2*Mathf.PI/95;circleOutline.SetPosition(i,center+(camera.right*Mathf.Cos(angle)+camera.up*Mathf.Sin(angle))*radius);}
   const float width=430,height=104;
   callout.text=AuthoredNarrationCatalogue.Current.Get("tour.assistant").Text;callout.fontSize=22;callout.alignment=TextAnchor.MiddleLeft;
   var surface=calloutRoot.transform.Find("Annotation surface").GetComponent<RectTransform>();surface.pivot=Vector2.zero;surface.anchoredPosition=Vector2.zero;surface.sizeDelta=new Vector2(width,height);
   callout.rectTransform.pivot=Vector2.zero;callout.rectTransform.anchoredPosition=new Vector2(16,8);callout.rectTransform.sizeDelta=new Vector2(width-32,height-16);
   calloutEdge.rectTransform.anchoredPosition=new Vector2(1.5f,height/2);calloutEdge.rectTransform.sizeDelta=new Vector2(3,height);
   float scale=.001f*Mathf.Clamp(Vector3.Distance(camera.position,center),.6f,2)/1.25f;
   calloutRoot.transform.localScale=Vector3.one*scale;calloutRoot.transform.SetPositionAndRotation(AnnotationPlacement.InFrontOf(owner.view,center,center+camera.right*(radius+.045f)-camera.up*(height*scale*.5f)),camera.rotation);
   float alpha=HighlightAnimation.Label(highlightAge);calloutRoot.GetComponent<CanvasGroup>().alpha=alpha;callout.color=theme.tutorialAccent;
   var point=center+camera.right*radius;var end=calloutRoot.transform.TransformPoint(new Vector3(0,height/2,0));leader.enabled=true;leader.startWidth=leader.endWidth=AngularWidth(center,theme.tutorialLeaderDegrees*1.8f);leader.startColor=leader.endColor=theme.tutorialAccent;leader.SetPosition(0,point);leader.SetPosition(1,Vector3.Lerp(point,end,.7f));leader.SetPosition(2,end);MenuOverlay.Apply(calloutRoot.transform);
   // A retired or interrupted logical instruction is never cold-started again.
   if(advanceClock&&!LeavingHighlight&&!assistantNarrationStarted&&alpha>=.99f&&narrator.TryNarrateTutorialAssistant(assistantNarrationCue,callout.text)){assistantNarrationStarted=true;guidanceCue=assistantNarrationCue;}
  }
  bool HighlightReady(Transform frame){
   if(!frame.gameObject.activeInHierarchy)return false;
   if(Step==TutorialStep.Introduction)return elapsed>=3&&!introLeaving&&Narration.Interactive;
   if(Step==TutorialStep.Welcome)return Narration.Interactive&&!owner.ConnectionWizard.Visible;
   if(Step==TutorialStep.Assistant)return owner.AssistantNarrator?.SphereRenderingReady==true;
   if(Step==TutorialStep.Robot)return elapsed>=2.7f&&Narration.Interactive;
   if(Step==TutorialStep.LocateRobot||Step==TutorialStep.RobotPlayback)return owner.motion.PanelsReady&&owner.motion.PoseAtRest&&!owner.ConnectionWizard.Visible;
   if(Step==TutorialStep.Move||Step==TutorialStep.Scale)return owner.motion.PanelsReady&&(owner.Manipulator.Grabbed||owner.Manipulator.PointerWorkspaceCaptured||highlightAge>0||owner.motion.PoseAtRest&&!owner.motion.manipulating)&&!owner.ConnectionWizard.Visible;
   if(Step==TutorialStep.Library||Step==TutorialStep.Go2||Step==TutorialStep.Finish)return owner.ConnectionWizard.Interactive;
   if(Step>=TutorialStep.Play&&Step<=TutorialStep.Wrist&&!owner.OpeningComplete)return false;
   if(owner.ConnectionWizard.OpenRequested&&!owner.ConnectionWizard.Interactive)return false;
   var drivers=frame.GetComponentsInParent<MotionSystem>();if(drivers.Any(driver=>!driver.Interactive||!driver.PoseAtRest))return false;
   var window=PanelWindowController.Windows.FirstOrDefault(w=>w.Target!=null&&(frame==w.Target||frame.IsChildOf(w.Target)||frame==w.ControlFrame));return window==null||window.ContentInteractive&&(frame!=window.ControlFrame||window.ControlsOpacity>=.99f);
  }
  void UpdateAnnotation(Transform frame,Rect bounds,bool spatial,bool advanceClock){
   var camera=owner.view;var head=camera.transform;callout.text=Copy(Step);callout.fontSize=18;callout.alignment=TextAnchor.MiddleCenter;
   float width=Mathf.Clamp(callout.preferredWidth+32,120,420);
   callout.rectTransform.sizeDelta=new Vector2(width-32,40);
   float height=Mathf.Max(52,callout.preferredHeight+12);
   if(narrationProtectedLabel==null){var node=new GameObject("Narrator protected tutorial label",typeof(RectTransform));node.transform.SetParent(calloutRoot.transform,false);narrationProtectedLabel=node.GetComponent<RectTransform>();}
   narrationProtectedLabel.sizeDelta=new Vector2(width,height);narrationProtectedLabel.anchoredPosition=new Vector2(width/2,height/2);
   var surface=calloutRoot.transform.Find("Annotation surface").GetComponent<RectTransform>();surface.pivot=Vector2.zero;surface.anchoredPosition=Vector2.zero;surface.sizeDelta=new Vector2(width,height);
   callout.rectTransform.pivot=Vector2.zero;callout.rectTransform.anchoredPosition=new Vector2(16,6);callout.rectTransform.sizeDelta=new Vector2(width-32,height-12);
   Vector3 center=spatial?owner.MapBase.Center:frame.TransformPoint(bounds.center);float depth=AnnotationPlacement.LabelDepth(camera,center),scale=.001f*depth/.8f;calloutRoot.transform.localScale=Vector3.one*scale;
   float vh=2*depth*Mathf.Tan(camera.fieldOfView*Mathf.Deg2Rad*.5f),vw=vh*camera.aspect;var size=new Vector2(width*scale/vw,height*scale/vh);
   var rect=new Rect(1,1,-1,-1);float x0=1,y0=1,x1=0,y1=0;
   for(int i=0;i<4;i++){var world=spatial?center+head.right*((i%2==0?-1:1)*owner.MapBase.WorldRadius)+head.up*((i<2?-1:1)*owner.MapBase.WorldRadius*.4f):frame.TransformPoint(new Vector3(i%2==0?bounds.xMin:bounds.xMax,i<2?bounds.yMin:bounds.yMax,0));var v=camera.WorldToViewportPoint(world);if(v.z<=camera.nearClipPlane){var direction=head.InverseTransformDirection(world-head.position);v=new Vector3(.5f+Mathf.Sign(direction.x)*.8f,.5f+Mathf.Sign(direction.y)*.5f,.5f);}x0=Mathf.Min(x0,v.x);x1=Mathf.Max(x1,v.x);y0=Mathf.Min(y0,v.y);y1=Mathf.Max(y1,v.y);}
   rect=Rect.MinMaxRect(x0,y0,x1,y1);float gap=.025f;var candidates=new[]{new Vector2(x1+gap,rect.center.y),new Vector2(x0-gap-size.x,rect.center.y),new Vector2(rect.center.x-size.x*.5f,y1+gap),new Vector2(rect.center.x-size.x*.5f,y0-gap-size.y)};
   float best=float.PositiveInfinity;Vector2 chosen=default;int previousSide=labelSide;
   for(int i=0;i<candidates.Length;i++){var v=candidates[i];v.x=Mathf.Clamp(v.x,.035f,Mathf.Max(.035f,.965f-size.x));v.y=Mathf.Clamp(v.y,.08f,Mathf.Max(.08f,.92f-size.y));var candidate=new Rect(v,size);float overlap=Mathf.Max(0,Mathf.Min(candidate.xMax,x1)-Mathf.Max(candidate.xMin,x0))*Mathf.Max(0,Mathf.Min(candidate.yMax,y1)-Mathf.Max(candidate.yMin,y0));float cost=overlap*100+Vector2.Distance(v,candidates[i])+(labelPlaced&&i!=previousSide ? .02f : 0);if(cost<best){best=cost;chosen=v;labelSide=i;}}
   if(!labelPlaced){labelLocalPoint=frame.InverseTransformPoint(AnnotationPlacement.InFrontOf(camera,center,camera.ViewportToWorldPoint(new Vector3(chosen.x,chosen.y,depth))));labelScaleAtPlacement=scale;labelTargetScale=Mathf.Max(.000001f,Mathf.Abs(frame.lossyScale.x));labelPlaced=true;}
   scale=labelScaleAtPlacement*Mathf.Abs(frame.lossyScale.x)/labelTargetScale;calloutRoot.transform.localScale=Vector3.one*scale;
   calloutRoot.transform.position=frame.TransformPoint(labelLocalPoint);calloutRoot.transform.rotation=AnnotationPlacement.Facing(camera,calloutRoot.transform.position);
   float edge=calloutRoot.transform.InverseTransformPoint(center).x>width*.5f?width:0;calloutEdge.rectTransform.anchoredPosition=new Vector2(edge+(edge==0?1.5f:-1.5f),height/2);calloutEdge.rectTransform.sizeDelta=new Vector2(3,height);var end=calloutRoot.transform.TransformPoint(new Vector3(edge,height/2,0));Vector3 point;
   if(spatial){var direction=Vector3.ProjectOnPlane(end-center,Vector3.up).normalized;point=center+direction*(owner.MapBase.WorldRadius+.04f)+Vector3.up*.004f;}
   else {var local=frame.InverseTransformPoint(end);float padding=(Step==TutorialStep.LocateRobot||Step==TutorialStep.RobotPlayback)?.004f:5;var expanded=new Rect(bounds.x-padding,bounds.y-padding,bounds.width+2*padding,bounds.height+2*padding);local.x=Mathf.Clamp(local.x,expanded.xMin,expanded.xMax);local.y=Mathf.Clamp(local.y,expanded.yMin,expanded.yMax);if(expanded.Contains((Vector2)local)){float dx=Mathf.Min(Mathf.Abs(local.x-expanded.xMin),Mathf.Abs(local.x-expanded.xMax)),dy=Mathf.Min(Mathf.Abs(local.y-expanded.yMin),Mathf.Abs(local.y-expanded.yMax));if(dx<dy)local.x=Mathf.Abs(local.x-expanded.xMin)<Mathf.Abs(local.x-expanded.xMax)?expanded.xMin:expanded.xMax;else local.y=Mathf.Abs(local.y-expanded.yMin)<Mathf.Abs(local.y-expanded.yMax)?expanded.yMin:expanded.yMax;}local.z=0;point=frame.TransformPoint(local)-frame.forward*.002f;}
   var color=theme.tutorialAccent;color.a=Mathf.SmoothStep(0,1,highlightAge/.3f);float labelProgress=HighlightAnimation.Label(highlightAge);calloutRoot.GetComponent<CanvasGroup>().alpha=labelProgress;var labelScale=calloutRoot.transform.localScale;calloutRoot.transform.localScale=new Vector3(labelScale.x*Mathf.Max(.00001f,labelProgress),labelScale.y,labelScale.z);callout.color=color;leader.enabled=highlightAge>=.5f;end=Vector3.Lerp(point,end,HighlightAnimation.Leader(highlightAge));leader.startColor=leader.endColor=color;leader.startWidth=AngularWidth(point,theme.tutorialLeaderDegrees*1.8f);leader.endWidth=AngularWidth(end,theme.tutorialLeaderDegrees*1.8f);leader.SetPosition(0,point);leader.SetPosition(1,Vector3.Lerp(point,end,.7f));leader.SetPosition(2,end);if(advanceClock)NarratePresentedGuidance(frame,bounds,spatial);
  }
 }
}
