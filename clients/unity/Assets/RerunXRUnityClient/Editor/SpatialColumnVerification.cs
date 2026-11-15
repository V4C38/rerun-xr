#if UNITY_EDITOR
using System;
using System.Reflection;
using UnityEngine;
using RerunXR.Presentation;
namespace RerunXR.Spikes.Editor
{
 public static class SpatialColumnVerification
 {
  static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
  public static void ValidateAndBuild(){OpaqueMesh();RerunXR.Presentation.Editor.WristOverlayVerification.Check();WalkingSkeletonBuild.AudioAndroid();}
  public static void OpaqueMesh()
  {
   RerunXR.Spikes.Editor.WalkingSkeletonBuild.Configure();
   RerunXR.Presentation.Editor.MeshDrawVerification.Verify(System.IO.Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_MESH_OUTPUT"),"opaque-mesh.png"),"RerunXR/MeshesOpaque");
  }
  public static void Check()
  {
   var root=new GameObject("Columns regression");var head=new GameObject("Columns head",typeof(Camera));var panel=new GameObject("Detached graph",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));var theme=ScriptableObject.CreateInstance<RerunTheme>();
   try {
    var workspace=root.AddComponent<MotionSystem>();workspace.enabled=false;workspace.theme=theme;workspace.requested=workspace.ContentReady=true;workspace.SetReducedMotion(true);workspace.Place(new Vector3(0,1,1),0);workspace.EvaluateAt(1);
    panel.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;panel.AddComponent<RerunPanelChrome>().Initialize(theme,PanelIcon.Entities,"Graph",new Vector2(720,400));var anchor=panel.AddComponent<PanelGrabAnchor>();anchor.SetPersistenceIdentity("columns-test","graph");
    var driver=PanelMotion.Apply(panel.transform,workspace,Vector3.zero,Quaternion.identity,.001f,true);driver.enabled=false;driver.SetReducedMotion(true);var tick=typeof(PanelGrabAnchor).GetMethod("BeforeRender",BindingFlags.Instance|BindingFlags.NonPublic);tick.Invoke(anchor,null);driver.EvaluateAt(10);var initial=panel.transform.position;
    var ray=new Ray(initial-panel.transform.forward*.2f,panel.transform.forward);anchor.BeginGrab(ray,.2f);anchor.UpdateGrab(new Ray(ray.origin+Vector3.left*.3f,ray.direction));anchor.EndGrab();driver.EvaluateAt(11);var detached=driver.targetPosition;
    workspace.Place(new Vector3(1,1,1),90);workspace.EvaluateAt(12);workspace.LayoutYaw=90;tick.Invoke(anchor,null);Need(Vector3.Distance(detached,driver.targetPosition)<.0001f,"Detached panel follows workspace");anchor.PinToDefault();tick.Invoke(anchor,null);Need(Vector3.Distance(detached,driver.targetPosition)>.5f,"Pin did not restore column attachment");
    var window=panel.GetComponent<PanelWindowController>();EditModeLifecycle.Invoke(window,"LateUpdate");Need(!window.PinRect.Overlaps(window.MinimizeRect)&&!window.PinRect.Overlaps(window.CloseRect)&&!window.PinRect.Overlaps(window.PrimaryRect),"Pin overlaps another window action");
    Need(Mathf.Abs(WorkspaceManipulator.ScaleCurve(4,.1f)/4-WorkspaceManipulator.ScaleCurve(1,.1f))<.000001f&&Mathf.Abs(WorkspaceManipulator.ScaleCurve(32,.1f)/32-WorkspaceManipulator.ScaleCurve(1,.1f))<.000001f,"Gesture-relative scale gain depends on previous object size");
    var mapObject=new GameObject("Disc targeting");try{var map=mapObject.AddComponent<MapBaseRenderer>();map.Configure(workspace,theme);mapObject.transform.position=Vector3.zero;map.GetComponent<MeshRenderer>().enabled=true;var grab=root.AddComponent<WorkspaceManipulator>();grab.motion=workspace;grab.mapBase=map;Need(!grab.WorkspaceRaycast(new Ray(new Vector3(2,1,2),Vector3.down),out _),"Content bounds still acquire circle gestures");}finally{UnityEngine.Object.DestroyImmediate(mapObject);}
    var pivotLocal=new Vector3(.2f,0,.1f);var pivot=workspace.transform.TransformPoint(pivotLocal);var spatial=workspace.EnsureSpatialPresentation();spatial.Initialize(pivot,workspace.targetYaw,.3f,pivotLocal,1);spatial.SetContentScale(4);workspace.SetReducedMotion(false);workspace.manipulating=true;workspace.EvaluateAt(12.016);Need(workspace.transform.localScale.x<4,"Workspace scaling bypasses smoothing");Need(Vector3.Distance(workspace.transform.TransformPoint(pivotLocal),spatial.PresentedClip.Center)<.001f,"Smoothed scaling moves content base off circle");Need(Mathf.Abs(spatial.PresentedClip.Radius-.3f)<.0001f,"Content scaling changed circle radius");
    Need(ReadmeMediaPreview.Excerpt("# Title\n\nFirst sentence. Second sentence. Third sentence.").Contains("Second sentence.")&&!ReadmeMediaPreview.Excerpt("# Title\n\nFirst sentence. Second sentence. Third sentence.").Contains("Third sentence."),"README is not a concise source excerpt");
    Debug.Log("RERUN_XR_COLUMNS_PASS room-space detach, pin, bounded disc acquisition, scale falloff");
   }finally{UnityEngine.Object.DestroyImmediate(panel);UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(head);UnityEngine.Object.DestroyImmediate(theme);}
  }
 }
}
#endif
