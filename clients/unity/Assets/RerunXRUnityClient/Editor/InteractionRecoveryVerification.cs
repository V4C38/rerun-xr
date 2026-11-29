#if UNITY_EDITOR
using System;
using System.Reflection;
using UnityEngine;
using RerunXR.Presentation;
namespace RerunXR.Spikes.Editor
{
    public static class InteractionRecoveryVerification
    {
        static void Need(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
        public static void CheckPanels()
        {
            var root=new GameObject("Compact controls proof");var head=new GameObject("Anchor head",typeof(Camera));var panel=new GameObject("Wrist controls",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));var menu=new GameObject("Latched menu",typeof(RectTransform));var theme=ScriptableObject.CreateInstance<RerunTheme>();
            try
            {
                var owner=root.AddComponent<WorkspacePresenter>();owner.enabled=false;owner.theme=theme;owner.motion=root.AddComponent<MotionSystem>();owner.motion.enabled=false;owner.view=head.GetComponent<Camera>();typeof(WorkspacePresenter).GetProperty("Ready").GetSetMethod(true).Invoke(owner,new object[]{true});
                var group=panel.GetComponent<CanvasGroup>();group.alpha=1;panel.transform.localScale=Vector3.one*.000234375f;var timeline=panel.AddComponent<TimelinePanel>();timeline.CompactWrist=true;timeline.Initialize(owner,group);timeline.Refresh();
                Need(timeline.EffectiveRect.width==1000,"Wrist transport is not compact");var playRect=panel.transform.Find("Play").GetComponent<RectTransform>();var speedRect=panel.transform.Find("Speed").GetComponent<RectTransform>();Need(!(new Rect(playRect.anchoredPosition-playRect.sizeDelta/2,playRect.sizeDelta)).Overlaps(new Rect(speedRect.anchoredPosition-speedRect.sizeDelta/2,speedRect.sizeDelta)),"Dedicated wrist transport buttons overlap");var previous=panel.transform.Find("Play").GetComponent<UnityEngine.UI.Graphic>();Need(previous.rectTransform.sizeDelta.y*panel.transform.lossyScale.x>=.022f,"Wrist button below physical minimum");Need(panel.transform.Find("Show all views")==null,"Wrist retains nonessential view controls");
                head.transform.position=new Vector3(0,1.65f,0);menu.transform.position=head.transform.position+Vector3.forward*RerunXR.Presentation.Connectivity.ConnectWizard.DefaultDistance-Vector3.up*.12f;var anchor=menu.AddComponent<PanelGrabAnchor>();anchor.ConfigureStandalone(theme,owner.view);menu.GetComponent<MotionSystem>().SetReducedMotion(true);anchor.FollowHead();var tick=typeof(PanelGrabAnchor).GetMethod("BeforeRender",BindingFlags.Instance|BindingFlags.NonPublic);tick.Invoke(anchor,null);var driver=menu.GetComponent<MotionSystem>();var initial=driver.targetPosition;
                foreach(float degrees in new[]{15f,45f}){
                    head.transform.rotation=Quaternion.Euler(0,degrees,0);tick.Invoke(anchor,null);
                    var expected=head.transform.position+Quaternion.Euler(0,degrees,0)*Vector3.forward*RerunXR.Presentation.Connectivity.ConnectWizard.DefaultDistance-Vector3.up*.12f;
                    Need(Vector3.Distance(driver.targetPosition,expected)<.00001f,"Standalone menu did not continuously follow the head at "+degrees+" degrees");
                    Need(Vector3.Distance(driver.targetPosition,initial)>.2f,"Standalone menu retained an obsolete follow deadzone");
                }
                Debug.Log("RERUN_XR_COMPACT_ANCHOR_PASS wrist bounds, physical targets, continuous menu following");
            }
            finally{UnityEngine.Object.DestroyImmediate(panel);UnityEngine.Object.DestroyImmediate(menu);UnityEngine.Object.DestroyImmediate(head);UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(theme);}
        }
        public static void Check()
        {
            var root=new GameObject("Gesture proof");var baseObject=new GameObject("Segment proof");var theme=ScriptableObject.CreateInstance<RerunTheme>();
            try
            {
                var motion=root.AddComponent<MotionSystem>();motion.enabled=false;motion.theme=theme;theme.grabMaxScale=4;motion.targetScale=1;motion.PanelAnchorReferenceScale=1;motion.targetPosition=new Vector3(1,1,2);
                var map=baseObject.AddComponent<MapBaseRenderer>();map.Configure(motion,theme);var center=new Vector3(1.25f,1,2.5f);baseObject.transform.position=center;
                Need(map.SegmentAt(center+Vector3.forward*map.RimRadius)==0,"Front rotation segment missing");
                Need(map.SegmentAt(center+Quaternion.Euler(0,60,0)*Vector3.forward*map.RimRadius)==-1,"Rotation gap is interactive");
                map.PointerHover(new Ray(center+Vector3.up,Vector3.down));Need((int)typeof(MapBaseRenderer).GetField("hoveredSegment",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(map)==-1,"Central hover highlights rim");
                var manip=root.AddComponent<WorkspaceManipulator>();manip.enabled=false;manip.motion=motion;manip.mapBase=map;
                var spatial=motion.EnsureSpatialPresentation();spatial.Initialize(center,0,.3f,new Vector3(.2f,-.4f,.1f),1);
                var l=center+Vector3.left*.15f;var r=center+Vector3.right*.15f;
                spatial.Initialize(center,0,.3f,new Vector3(.2f,-.4f,.1f),.015f);manip.SetScaleLimits(.1f,4);
                manip.ApplyTrackedHands(l,true,r,false);manip.Release();Need(Mathf.Abs(spatial.ContentScale-.015f)<.000001f,"grab/release without scale clamped fitted 40m data to an unrelated minimum");
                manip.SetScaleLimits(.000001f,4);spatial.Initialize(center,0,.3f,new Vector3(.2f,-.4f,.1f),1);
                int accepted=0;manip.GrabStarted+=()=>{Need(manip.Grabbed,"Grab event preceded committed capture");accepted++;};
                manip.ApplyTrackedHands(l,true,r,false);Need(accepted==1,"Accepted stationary grab did not notify once");
                manip.ApplyTrackedHands(l+new Vector3(.1f,.3f,.1f),true,r,false);
                Need(spatial.PlatformCenter==center&&Mathf.Abs(spatial.ContentOffset.y)<.00001f&&spatial.ContentOffset.magnitude>.1f,"Center drag moved platform or left its plane");
                manip.Release();spatial.Initialize(center,0,.3f,new Vector3(.2f,-.4f,.1f),1);
                manip.ApplyTrackedHands(l,true,r,false);var offset=spatial.ContentOffset;
                manip.ApplyTrackedHands(l,true,r,true);Need(spatial.ContentOffset==offset,"Second hand caused capture jump");
                manip.ApplyTrackedHands(center+Vector3.left*.17f,true,center+Vector3.right*.17f,true);
                Need(Mathf.Abs(spatial.ContentScale-1)<.0001f&&map.ScaleGatePreview>0,"Pre-gate spread changed content or lost bump");
                manip.ApplyTrackedHands(center+Vector3.left*.225f,true,center+Vector3.right*.225f,true);
                Need(spatial.ContentScale>1&&spatial.RadiusMultiplier==1,"Center scale changed circle radius");
                var before=spatial.ContentOffset;manip.ApplyTrackedHands(center+Vector3.left*.225f,true,r,false);
                Need(Vector3.Distance(before,spatial.ContentOffset)<.001f,"Second-hand release caused jump");manip.Release();
                spatial.Initialize(center,0,.3f,new Vector3(.2f,-.4f,.1f),1);
                var edgeL=center+Vector3.forward*map.RimRadius;var edgeR=center+Quaternion.Euler(0,120,0)*Vector3.forward*map.RimRadius;
                manip.ApplyTrackedHands(edgeL,true,edgeR,true);
                var midpoint=(edgeL+edgeR)*.5f;var half=(edgeR-edgeL)*.5f;
                manip.ApplyTrackedHands(midpoint-half*5,true,midpoint+half*5,true);
                Need(spatial.RadiusMultiplier==2.5f&&spatial.ContentScale==1,"Edge scaling failed independent 250 percent cap");manip.Release();
                spatial.Initialize(center,0,.3f,new Vector3(.2f,-.4f,.1f),1);
                manip.ApplyTrackedHands(edgeL,true,r,false);var delta=new Vector3(.1f,.2f,-.1f);manip.ApplyTrackedHands(edgeL+delta,true,r,false);
                Need(Vector3.Distance(spatial.PlatformCenter,center+delta)<.00001f&&spatial.ContentOffset==Vector3.zero,"Handle drag did not carry data with platform");manip.Release();
                spatial.Initialize(center,0,.3f,new Vector3(.2f,-.4f,.1f),1);
                manip.ApplyTrackedHands(l,false,edgeR,false);
                manip.ApplyTrackedHands(l,true,edgeR,false);var beforeJoin=spatial.ContentOffset;
                manip.ApplyTrackedHands(l,true,edgeR,true);
                Need(manip.Scaling&&Vector3.Distance(beforeJoin,spatial.ContentOffset)<.00001f,"Fresh remote second pinch did not join without a jump");
                manip.ApplyTrackedHands(l,false,edgeR,true);
                Need(manip.Grabbed&&!manip.Scaling,"Admitted second hand did not retain capture");manip.Release();
                manip.ApplyTrackedHands(l,false,edgeR,false);
                spatial.Initialize(center,0,.3f,new Vector3(.2f,-.4f,.1f),1);
                var offCenter=center+new Vector3(.12f,0,.08f);
                var handA=offCenter+Vector3.left*.15f;var handB=offCenter+Vector3.right*.15f;
                manip.ApplyTrackedHands(handA,true,handB,true,false,offCenter);
                manip.ApplyTrackedHands(offCenter+Vector3.left*.25f,true,offCenter+Vector3.right*.25f,true);
                var expected=(offCenter-center)*(1-spatial.ContentScale);
                Need(Vector3.Distance(spatial.ContentOffset,expected)<.00001f,"Off-center scaling lost the grabbed point");manip.Release();
                float valid=spatial.ContentScale;spatial.SetContentScale(float.NaN);spatial.SetContentScale(float.PositiveInfinity);spatial.SetContentScale(0);spatial.SetContentScale(-1);
                Need(spatial.ContentScale==valid,"Invalid scale corrupted accepted content state");
                spatial.SetContentScale(.0000000001f);Need(spatial.ContentScale==.0000000001f,"Positive small content scale was clamped");
                spatial.SetContentScale(1000000);Need(spatial.ContentScale==1000000,"Large positive content scale was clamped");
                spatial.SetSubjectAnchor(new Vector3(.4f,0,.2f),true);
                spatial.Evaluate(center,Quaternion.identity,2,.1f,true,true,0,out var pinnedPosition,out var pinnedRotation,out var pinnedScale);
                var subject=pinnedPosition+pinnedRotation*(new Vector3(.4f,0,.2f)*pinnedScale);
                Need(Vector3.ProjectOnPlane(subject-center,Vector3.up).magnitude<.00001f,"Pin did not center subject at presented scale");
                manip.ApplyTrackedHands(l,false,r,false);manip.ApplyTrackedHands(l,true,r,false);manip.ApplyTrackedHands(l+Vector3.right*.1f,true,r,false);
                Need(!spatial.SubjectPinned,"Dragging content did not release subject pin");manip.Release();
                // A held second hand that UI did not admit cannot join on a later sample.
                spatial.Initialize(center,0,.3f,Vector3.zero,1);manip.ApplyTrackedHands(l,false,r,false);
                var observe=typeof(WorkspaceManipulator).GetMethod("ObserveGripRelease",BindingFlags.Instance|BindingFlags.NonPublic);
                var apply=typeof(WorkspaceManipulator).GetMethod("ApplyAcceptedHands",BindingFlags.Instance|BindingFlags.NonPublic);
                observe.Invoke(manip,new object[]{true,true,true,true});apply.Invoke(manip,new object[]{l,true,r,false,null,null,false});
                observe.Invoke(manip,new object[]{true,true,true,true});apply.Invoke(manip,new object[]{l,true,r,true,null,null,false});
                Need(!manip.Scaling&&manip.HandCaptured(true)&&!manip.HandCaptured(false),"Pre-held unadmitted partner entered gesture");
                manip.ApplyTrackedHands(l,true,r,false);manip.ApplyTrackedHands(l,true,r,true);
                Need(manip.Scaling&&manip.HandCaptured(false),"Fresh second press after rejection did not join");manip.Release();
                // The smallest positive float must still admit and translate real hand grabs.
                spatial.Initialize(Vector3.zero,0,.3f,Vector3.zero,float.Epsilon);manip.ApplyTrackedHands(Vector3.left*.15f,false,Vector3.right*.15f,false);
                manip.ApplyTrackedHands(Vector3.left*.15f,true,Vector3.right*.15f,false);
                manip.ApplyTrackedHands(Vector3.left*.05f,true,Vector3.right*.15f,false);
                Need(Mathf.Abs(spatial.ContentOffset.x-.1f)<.00001f&&spatial.ContentScale==float.Epsilon,"Smallest positive data scale disabled hand translation");manip.Release();
                spatial.Initialize(Vector3.zero,0,.3f,Vector3.zero,float.Epsilon);manip.ApplyTrackedHands(Vector3.left*.15f,false,Vector3.right*.15f,false);
                // Select the actual centre point for this centred-pivot case.
                manip.ApplyTrackedHands(Vector3.left*.15f,true,Vector3.right*.15f,true,false,Vector3.zero);
                manip.ApplyTrackedHands(Vector3.left*.225f,true,Vector3.right*.225f,true);
                // 4/3 * float.Epsilon rounds to the same positive representable float.
                Need(spatial.ContentScale==float.Epsilon,"Subnormal rounding lost the smallest accepted positive scale");
                manip.ApplyTrackedHands(Vector3.left*.325f,true,Vector3.right*.325f,true);
                Need(spatial.ContentScale==float.Epsilon*2&&spatial.ContentOffset==Vector3.zero,"Smallest positive data scale disabled representable 2x centred hand scaling");manip.Release();
                var gapPoint=center+Quaternion.Euler(0,60,0)*Vector3.forward*map.RimRadius;map.GetComponent<MeshRenderer>().enabled=true;
                Need(!manip.WorkspaceRaycast(new Ray(gapPoint+Vector3.up,Vector3.down),out _),"Rim gap acquires workspace gesture");
                Debug.Log("RERUN_XR_GAZE_GRAB_PASS distant selection, rim pivot, gap exclusion");
                Debug.Log("RERUN_XR_TWO_HAND_PASS join, scale, center pivot, release; segment gaps and hover");
            }
            finally{UnityEngine.Object.DestroyImmediate(baseObject);UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(theme);}
        }
    }
}
#endif
