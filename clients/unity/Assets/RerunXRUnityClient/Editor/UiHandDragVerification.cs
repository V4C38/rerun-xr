#if UNITY_EDITOR
using System;using System.Reflection;using UnityEngine;using UnityEngine.UI;using RerunXR.Presentation;
namespace RerunXR.Spikes.Editor {
 public static class UiHandDragVerification {
  const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
  public static void Check(){var root=new GameObject("Shared hand capture");var head=new GameObject("Capture eye",typeof(Camera));var surface=new GameObject("Dedicated wrist capture",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));var theme=ScriptableObject.CreateInstance<RerunTheme>();
   try{var owner=root.AddComponent<WorkspacePresenter>();owner.enabled=false;owner.theme=theme;owner.motion=root.AddComponent<MotionSystem>();owner.motion.enabled=false;owner.motion.requested=true;owner.view=head.GetComponent<Camera>();typeof(WorkspacePresenter).GetProperty("Ready").GetSetMethod(true).Invoke(owner,new object[]{true});var wrist=root.AddComponent<WristTimeline>();wrist.enabled=false;typeof(WristTimeline).GetField("owner",Private).SetValue(wrist,owner);var panel=surface.AddComponent<TimelinePanel>();panel.CompactWrist=true;panel.Initialize(owner,surface.GetComponent<CanvasGroup>());surface.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;surface.GetComponent<CanvasGroup>().alpha=1;surface.transform.position=Vector3.forward;surface.transform.localScale=Vector3.one*.00019f;typeof(WristTimeline).GetProperty("Panel").GetSetMethod(true).Invoke(wrist,new object[]{panel});var input=root.AddComponent<TimelinePointerInput>();input.enabled=false;input.presenter=owner;var hand=new Vector3(-.2f,-.2f,.3f);void Hand(Vector3 p){typeof(TimelinePointerInput).GetField("currentHandPosition",Private).SetValue(input,p);}void Submit(Ray ray,bool held){typeof(TimelinePointerInput).GetMethod("SubmitHand",Private).Invoke(input,new object[]{panel,ray,held,3,false});}float Fraction()=> (float)typeof(TimelinePanel).GetField("lastRailFraction",Private).GetValue(panel);void Need(bool valid,string message){if(!valid)throw new InvalidOperationException(message);}
    Need(wrist.EligibleForPresentation,"Wrist capture fixture did not admit a ready requested recording");
    var point=surface.transform.TransformPoint(new Vector3(-300,-35,0));var aim=new Ray(head.transform.position,(point-head.transform.position).normalized);Hand(hand);Submit(aim,true);Need(panel.Captured,"Gaze-selected wrist rail did not capture");float initial=Fraction();Hand(hand+Vector3.right*.04f);Submit(new Ray(Vector3.zero,Vector3.right),true);Need(Mathf.Abs(Fraction()-initial-.04f/(.00019f*940))<.002f,"Hand movement did not scrub while gaze looked away");float before=Fraction();surface.transform.position+=Vector3.right*.02f;Hand(hand+Vector3.right*.06f);Submit(aim,true);Need(Mathf.Abs(Fraction()-before)<.002f,"Moving wrist frame caused a scrub jump");Hand(hand+Vector3.right*.07f);Submit(aim,false);Need(!panel.Captured&&Mathf.Abs(Fraction()-before-.01f/(.00019f*940))<.002f,"Release used gaze instead of final hand position");
    // Losing focus while captured must cancel without synthesizing a release action,
    // and held input on resume must stay fenced until physical release.
    Hand(hand);Submit(aim,true);Need(panel.Captured,"Focus fixture did not capture rail");
    typeof(TimelinePointerInput).GetMethod("OnApplicationFocus",Private).Invoke(input,new object[]{false});
    Need(!panel.Captured&&input.WaitingForInputRelease,"Focus loss retained capture or omitted release fence");
    typeof(TimelinePointerInput).GetMethod("OnApplicationFocus",Private).Invoke(input,new object[]{true});
    Submit(aim,true);Need(!panel.Captured&&input.WaitingForInputRelease,"Held input resumed capture after focus loss");
    Submit(aim,false);Need(!input.WaitingForInputRelease,"Physical release did not restore input");
    Hand(hand);Submit(aim,true);Need(panel.Captured,"Fresh press after focus recovery was rejected");
    typeof(TimelinePointerInput).GetMethod("OnApplicationPause",Private).Invoke(input,new object[]{true});
    Need(!panel.Captured&&input.WaitingForInputRelease,"Pause retained capture or omitted release fence");Submit(aim,false);
    // A hand-owned laser uses its current aim, anchored at the actual rail hit.
    input.CancelCapturedInput();typeof(TimelinePointerInput).GetField("pointerOwner",Private).SetValue(input,0);typeof(TimelinePointerInput).GetField("ownerEye",Private).SetValue(input,false);
    Hand(hand);Submit(aim,true);Need(panel.Captured,"Hand laser rail did not capture");initial=Fraction();
    var angularAim=new Ray(aim.origin,(point+Vector3.right*.04f-aim.origin).normalized);
    Submit(angularAim,true);Need(Mathf.Abs(Fraction()-initial-.04f/(.00019f*940))<.002f,"Hand laser ignored angular aim or jumped from its actual hit");
    Need(!input.EyeGestureActive,"Hand laser was marked as an eye capture");
    Submit(angularAim,false);Need(!panel.Captured,"Hand laser release retained capture");
    typeof(TimelinePointerInput).GetField("pointerOwner",Private).SetValue(input,-1);
    input.CancelCapturedInput();var touch=surface.transform.TransformPoint(new Vector3(-300,-35,0));var normal=surface.transform.forward;typeof(TimelinePointerInput).GetMethod("SubmitDirectTouch",Private).Invoke(input,new object[]{panel,touch,new Ray(touch-normal*.1f,normal),touch-normal*.02f,true});Need(panel.Captured,"Direct touch did not capture wrist rail");initial=Fraction();typeof(TimelinePointerInput).GetMethod("ContinueDirectTouch",Private).Invoke(input,new object[]{panel,touch+Vector3.right*.04f});Need(panel.Captured&&Fraction()>initial+.2f,"Direct-touch scrub cancelled at the old 8 mm lateral limit");float heldFraction=Fraction();surface.transform.position+=Vector3.right*.03f;touch+=Vector3.right*.03f;typeof(TimelinePointerInput).GetMethod("ContinueDirectTouch",Private).Invoke(input,new object[]{panel,touch+Vector3.right*.04f});Need(Mathf.Abs(Fraction()-heldFraction)<.002f,"Wrist following caused a direct-touch scrub jump");typeof(TimelinePointerInput).GetMethod("ContinueDirectTouch",Private).Invoke(input,new object[]{panel,touch+Vector3.right*.04f-normal*.04f});Need(!panel.Captured,"Direct-touch withdrawal did not release slider");RecordedLabelsVerification.VerifyPinRouting(owner,input,panel);var cursorSetting=WorkspacePassthrough.ShowEyeCursor;bool hadCursorSetting=PlayerPrefs.HasKey("rerunxr.showEyeCursor");try{
     var showAim=typeof(TimelinePointerInput).GetMethod("ShowAim",Private);var cursorField=typeof(TimelinePointerInput).GetField("aimCursor",Private);
     bool CursorHidden(){var cursor=(GameObject)cursorField.GetValue(input);return cursor==null||!cursor.activeSelf;}
     foreach(bool legacySetting in new[]{false,true}) {
      WorkspacePassthrough.ShowEyeCursor=legacySetting;
      foreach(var ray in new[]{aim,new Ray(Vector3.zero,Vector3.up)}) {
       showAim.Invoke(input,new object[]{ray,true,false,false});Need(CursorHidden(),"Eye cursor appeared from a legacy preference");
      }
     }
     var draw=typeof(TimelinePointerInput).GetMethod("DrawPointer",Private);
     draw.Invoke(input,new object[]{0,aim,1f,false,0f,1f,null});
     Need(root.transform.Find("Eye hover cursor")==null,"Semantic eye targeting allocated a visual dot");
     var cursors=(GameObject[])typeof(TimelinePointerInput).GetField("pointerCursors",Private).GetValue(input);
     var staleEye=new GameObject("Legacy eye hover cursor");staleEye.transform.SetParent(root.transform,false);cursors[0]=staleEye;
     draw.Invoke(input,new object[]{0,aim,1f,false,0f,1f,null});Need(!staleEye.activeSelf,"Reused eye cursor was not deactivated");
     owner.view=null;typeof(TimelinePointerInput).GetMethod("Update",Private).Invoke(input,null);Need(CursorHidden(),"Early input return retained a stale eye dot");
    }finally{if(hadCursorSetting)WorkspacePassthrough.ShowEyeCursor=cursorSetting;else{PlayerPrefs.DeleteKey("rerunxr.showEyeCursor");PlayerPrefs.Save();}}
    Debug.Log("RERUN_XR_HAND_SCRUB_PASS eye selection, hand translation, moving wrist compensation, final release and direct-touch lateral drag");
   }finally{UnityEngine.Object.DestroyImmediate(surface);UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(head);UnityEngine.Object.DestroyImmediate(theme);}
  }
 }
}
#endif
