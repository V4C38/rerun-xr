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
                head.transform.position=new Vector3(0,1.65f,0);var anchor=menu.AddComponent<PanelGrabAnchor>();anchor.ConfigureStandalone(theme,owner.view);menu.GetComponent<MotionSystem>().SetReducedMotion(true);anchor.FollowHead();var tick=typeof(PanelGrabAnchor).GetMethod("BeforeRender",BindingFlags.Instance|BindingFlags.NonPublic);tick.Invoke(anchor,null);var driver=menu.GetComponent<MotionSystem>();var initial=driver.targetPosition;
                head.transform.rotation=Quaternion.Euler(0,15,0);tick.Invoke(anchor,null);Need(Vector3.Distance(driver.targetPosition,initial)<.001f,"Menu follows head inside cone");
                head.transform.rotation=Quaternion.Euler(0,45,0);typeof(PanelGrabAnchor).GetField("outsideSince",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(anchor,Time.realtimeSinceStartupAsDouble-1);tick.Invoke(anchor,null);Need(Vector3.Distance(driver.targetPosition,initial)>.2f,"Menu did not re-anchor beyond cone");
                Debug.Log("RERUN_XR_COMPACT_ANCHOR_PASS wrist bounds, physical targets, world-space menu cone");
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
                var l=center+Vector3.left*.15f;var r=center+Vector3.right*.15f;
                manip.ApplyTrackedHands(l,true,r,false);var first=motion.targetPosition;
                manip.ApplyTrackedHands(l,true,r,true);Need(Vector3.Distance(first,motion.targetPosition)<.0001f,"Second hand caused capture jump");
                var sourceCenter=center-motion.targetPosition;
                manip.ApplyTrackedHands(center+Vector3.left*.17f,true,center+Vector3.right*.17f,true);Need(Mathf.Abs(motion.targetScale-1)<.0001f,"Pre-gate spread changed source scale");
                manip.ApplyTrackedHands(center+Vector3.left*.225f,true,center+Vector3.right*.225f,true);
                Need(motion.targetScale>1.5f&&motion.targetScale<2,"Two-hand scale did not change recording twice as fast as circle");
                Need(Vector3.Distance(motion.targetPosition+Quaternion.Euler(0,motion.targetYaw,0)*sourceCenter*motion.targetScale,center)<.001f,"Scale moved circle center");
                var before=motion.targetPosition;manip.ApplyTrackedHands(center+Vector3.left*.225f,true,r,false);Need(Vector3.Distance(before,motion.targetPosition)<.001f,"Second-hand release caused jump");
                manip.Release();motion.targetPosition=new Vector3(1,1,2);motion.targetYaw=motion.LayoutYaw=0;motion.targetScale=1;
                manip.ApplyTrackedHands(l,true,r,true);manip.ApplyTrackedHands(center+Vector3.left*.13f,true,center+Vector3.right*.13f,true);Need(Mathf.Abs(motion.targetScale-1)<.0001f&&map.ScaleGatePreview<-.07f,"Inward pre-gate movement changed content or lacks feedback");manip.ApplyTrackedHands(center+Vector3.left*.12f,true,center+Vector3.right*.12f,true);Need(motion.targetScale<1&&motion.targetScale>.8f,"Inward scale gate did not unlock without applying pre-gate motion");manip.Release();motion.targetPosition=new Vector3(1,1,2);motion.targetYaw=motion.LayoutYaw=0;motion.targetScale=1;
                var localCenter=center-motion.targetPosition;var rimStart=center+Vector3.forward*map.RimRadius;manip.ApplyTrackedHands(rimStart,true,r,false);manip.ApplyTrackedHands(center+Quaternion.Euler(0,20,0)*Vector3.forward*map.RimRadius,true,r,false);
                Need(Mathf.Abs(motion.targetYaw)<.01f&&Mathf.Abs(motion.LayoutYaw)<.01f,"One-hand segment rotation failed");Need(Vector3.Distance(motion.targetPosition,new Vector3(1,1,2)+Quaternion.Euler(0,20,0)*Vector3.forward*map.RimRadius-Vector3.forward*map.RimRadius)<.001f,"Handle translation differs from disc translation");
                manip.Release();motion.targetPosition=new Vector3(1,1,2);motion.targetYaw=motion.LayoutYaw=0;motion.targetScale=1;
                var distant=center+new Vector3(0,.3f,-.8f);var selection=center+Vector3.forward*map.RimRadius;var ray=new Ray(selection+Vector3.up,Vector3.down);map.GetComponent<MeshRenderer>().enabled=true;
                manip.SetGazeTarget(ray,true);Need(manip.HandGrabCandidate(distant),"Gaze hover cannot start distant pinch");
                manip.ApplyTrackedHands(distant,true,r,false,true,selection);manip.ApplyTrackedHands(distant+Quaternion.Euler(0,20,0)*Vector3.forward*map.RimRadius-Vector3.forward*map.RimRadius,true,r,false,true,selection);
                Need(Mathf.Abs(motion.targetYaw)<.01f&&motion.manipulating,"Gaze-selected handle does not follow distant pinch");manip.Release();manip.SetGazeTarget(ray,false);Need(!manip.HandGrabCandidate(distant),"Invalid eyes retain distant selection");
                manip.SetGrabBounds(new Bounds(center,Vector3.one*2));var gapPoint=center+Quaternion.Euler(0,60,0)*Vector3.forward*map.RimRadius;Need(!manip.WorkspaceRaycast(new Ray(gapPoint+Vector3.up,Vector3.down),out _),"Rim gap falls through to source bounds");
                Debug.Log("RERUN_XR_GAZE_GRAB_PASS distant selection, rim pivot, gap exclusion");
                Debug.Log("RERUN_XR_TWO_HAND_PASS join, scale, center pivot, release; segment gaps and hover");
            }
            finally{UnityEngine.Object.DestroyImmediate(baseObject);UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(theme);}
        }
    }
}
#endif
