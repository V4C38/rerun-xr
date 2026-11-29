#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEditor;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    public static class TimelineFacingVerification
    {
        const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException("Timeline facing: "+message);}
        static void Frame(TimelinePanel panel,Vector3 viewer,bool settled)
        {
            var frame=panel.transform;var expected=(frame.position-viewer).normalized;
            if(settled)Need(Vector3.Dot(frame.forward,expected)>.9999f,"surface does not face viewer vertically");
            Need(Mathf.Abs(Vector3.Dot(frame.right,Vector3.up))<.0001f,"surface acquired sideways roll");
            if(!panel.Interactive){Need(!settled,"settled timeline did not admit input");return;}
            var point=frame.TransformPoint(new Vector3(0,-35,0));var ray=new Ray(point-frame.forward*.3f,frame.forward);
            Need(panel.RaycastDistance(ray,out var distance)&&Mathf.Abs(distance-.3f)<.0001f,"rendered frame and ray hit plane differ");
            Need(panel.NearSurface(point)&&!panel.NearSurface(point+frame.forward*.02f),"direct-touch plane differs from rendered frame");
        }
        public static void Check()
        {
            var root=new GameObject("Timeline facing production proof");var head=new GameObject("Timeline viewer",typeof(Camera));var wristObject=new GameObject("Wrist timeline",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));var bottomDriver=new GameObject("Bottom timeline anchor");var bottomObject=new GameObject("Bottom timeline",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));bottomObject.transform.SetParent(bottomDriver.transform,false);var theme=ScriptableObject.CreateInstance<RerunTheme>();
            try{
                var owner=root.AddComponent<WorkspacePresenter>();owner.enabled=false;owner.theme=theme;owner.view=head.GetComponent<Camera>();owner.motion=root.AddComponent<MotionSystem>();owner.motion.enabled=false;owner.motion.theme=theme;owner.motion.requested=owner.motion.ContentReady=true;typeof(WorkspacePresenter).GetProperty("Ready").GetSetMethod(true).Invoke(owner,new object[]{true});
                var wrist=root.AddComponent<WristTimeline>();wrist.enabled=false;typeof(WristTimeline).GetField("owner",Private).SetValue(wrist,owner);
                var wristPanel=wristObject.AddComponent<TimelinePanel>();wristPanel.CompactWrist=true;wristPanel.Initialize(owner,wristObject.GetComponent<CanvasGroup>());typeof(WristTimeline).GetProperty("Panel").GetSetMethod(true).Invoke(wrist,new object[]{wristPanel});
                var bottom=bottomObject.AddComponent<TimelinePanel>();bottom.Initialize(owner,bottomObject.GetComponent<CanvasGroup>());bottomObject.transform.localScale=Vector3.one*.000625f;
                var driver=bottomDriver.AddComponent<MotionSystem>();driver.enabled=false;driver.theme=theme;driver.requested=true;driver.ConfigureChoreography(MotionRole.Timeline);
                var anchor=bottomObject.AddComponent<PanelGrabAnchor>();typeof(PanelGrabAnchor).GetMethod("Configure",Private).Invoke(anchor,new object[]{owner.motion,driver});typeof(PanelGrabAnchor).GetField("head",Private).SetValue(anchor,owner.view);
                typeof(WorkspacePresenter).GetField("panelMotion",Private).SetValue(owner,driver);typeof(WorkspacePresenter).GetField("timelineGrab",Private).SetValue(owner,anchor);typeof(WorkspacePresenter).GetField("fitted",Private).SetValue(owner,true);typeof(WorkspacePresenter).GetProperty("Timeline").GetSetMethod(true).Invoke(owner,new object[]{bottom});
                var follow=typeof(WristTimeline).GetMethod("FollowPose",Private);var setTarget=typeof(WorkspacePresenter).GetMethod("SetTimelineTarget",Private);var tick=typeof(PanelGrabAnchor).GetMethod("BeforeRender",Private);
                double clock=0;
                foreach(var eye in new[]{new Vector3(.2f,1.9f,-.8f),new Vector3(-.2f,-.6f,-.8f),new Vector3(1.2f,.9f,.15f)})foreach(float roll in new[]{-65f,0,70f}){
                    head.transform.SetPositionAndRotation(eye,Quaternion.Euler(20,35,roll));var position=new Vector3(0,.6f,.7f);var desired=UiSurfaceOrientation.FacingViewerNoRoll(position-eye,Quaternion.identity);
                    setTarget.Invoke(owner,new object[]{new Vector3(0,.8f,1)});
                    for(int i=0;i<360;i++){
                        follow.Invoke(wrist,new object[]{position,desired,1f/60});wristPanel.transform.localScale=Vector3.one*.00024f;
                        tick.Invoke(anchor,null);driver.EvaluateAt(clock+=1f/60);
                        Frame(wristPanel,eye,i==359);Frame(bottom,eye,i==359);
                    }
                    // Free placement remains at its chosen world position while facing the viewer.
                    typeof(PanelGrabAnchor).GetField("free",Private).SetValue(anchor,true);typeof(PanelGrabAnchor).GetField("placement",Private).SetValue(anchor,position);
                    tick.Invoke(anchor,null);for(int i=0;i<180;i++)driver.EvaluateAt(clock+=1f/60);
                    Need(Vector3.Distance(driver.targetPosition,position)<.00001f,"billboarding moved a free timeline");Frame(bottom,eye,true);
                    // Drag bookkeeping and slot restoration must retain vertical pitch as well.
                    anchor.BeginGrab(bottom.transform.position);
                    var held=(Quaternion)typeof(PanelGrabAnchor).GetField("heldRotation",Private).GetValue(anchor);
                    Need(Vector3.Dot(held*Vector3.forward,bottom.transform.forward)>.99999f,"begin drag flattened timeline pitch");
                    typeof(PanelGrabAnchor).GetMethod("MoveContentTo",Private).Invoke(anchor,new object[]{position+Vector3.up*.04f});
                    tick.Invoke(anchor,null);for(int i=0;i<180;i++)driver.EvaluateAt(clock+=1f/60);
                    Frame(bottom,eye,true);anchor.EndGrab();
                    held=(Quaternion)typeof(PanelGrabAnchor).GetField("heldRotation",Private).GetValue(anchor);
                    Need(Vector3.Dot(held*Vector3.forward,driver.targetRotation*Vector3.forward)>.99999f,"end drag flattened timeline pitch");
                    typeof(PanelGrabAnchor).GetMethod("BeginContentResize",Private).Invoke(anchor,new object[]{bottom.transform.position});
                    typeof(PanelGrabAnchor).GetMethod("MoveContentTo",Private).Invoke(anchor,new object[]{position});
                    tick.Invoke(anchor,null);driver.EvaluateAt(clock+=1f/60);Frame(bottom,eye,true);anchor.EndGrab();
                    var restored=UiSurfaceOrientation.FacingViewerNoRoll(position-eye,Quaternion.identity);
                    typeof(PanelGrabAnchor).GetMethod("SetSlot",Private).Invoke(anchor,new object[]{position,restored,null});
                    var saved=(Quaternion)typeof(PanelGrabAnchor).GetField("sourceRotation",Private).GetValue(anchor);
                    Need(Vector3.Dot(saved*Vector3.forward,restored*Vector3.forward)>.99999f,"slot restoration flattened timeline pitch");
                    driver.SnapPose(position,restored*Quaternion.Euler(0,0,45),driver.targetScale);
                    Frame(bottom,eye,true);
                    typeof(PanelGrabAnchor).GetField("free",Private).SetValue(anchor,false);
                }
                foreach(var pole in new[]{Vector3.up,Vector3.down,Vector3.zero}){var result=UiSurfaceOrientation.FacingViewerNoRoll(pole,Quaternion.Euler(0,37,0));Need(float.IsFinite(result.x)&&float.IsFinite(result.y)&&float.IsFinite(result.z)&&float.IsFinite(result.w),"pole fallback is invalid");if(pole!=Vector3.zero)Need(Vector3.Dot(result*Vector3.forward,pole)>.99999f,"pole fallback changed vertical facing");}
                Debug.Log("RERUN_XR_TIMELINE_FACING_PASS production wrist and bottom frames, vertical pitch, no roll, free placement, drag/restore, snap no-roll, ray/direct hit planes");
            }finally{typeof(WorkspacePresenter).GetField("panelMotion",Private).SetValue(root.GetComponent<WorkspacePresenter>(),null);UnityEngine.Object.DestroyImmediate(bottomDriver);UnityEngine.Object.DestroyImmediate(wristObject);UnityEngine.Object.DestroyImmediate(head);UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(theme);}
        }
        public static void Run()
        {
            int result=0;try{UiSurfaceOrientationVerification.Check();Check();var output=Environment.GetEnvironmentVariable("RERUN_XR_UI_AUDIT_OUTPUT");if(!string.IsNullOrEmpty(output)){Directory.CreateDirectory(output);File.WriteAllText(Path.Combine(output,"timeline-facing.json"),new JObject{["result"]="passed",["production_wrist_and_bottom"]=true,["above_below_side_and_head_roll"]=true,["matching_ray_and_touch_frames"]=true,["drag_and_slot_pitch"]=true,["resize_pitch"]=true,["snap_pose_no_roll"]=true,["hardware_verified"]=false}.ToString());}}catch(Exception error){Debug.LogException(error);result=1;}EditorApplication.Exit(result);
        }
    }
}
#endif
