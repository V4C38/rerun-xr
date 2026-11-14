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
                manip.ApplyTrackedHands(edgeL,true,r,true);manip.ApplyTrackedHands(edgeL+Vector3.forward*.2f,true,r-Vector3.right*.2f,true);
                Need(spatial.RadiusMultiplier==1&&spatial.ContentScale==1,"Mixed regions admitted scaling");manip.Release();
                spatial.Initialize(center,0,.3f,new Vector3(.2f,-.4f,.1f),1);
                manip.ApplyTrackedHands(l,true,edgeR,false);manip.ApplyTrackedHands(l,true,edgeR,true);
                manip.ApplyTrackedHands(l,false,edgeR,true);
                Need(!manip.Grabbed&&!manip.Scaling,"Unaccepted mixed-region hand inherited released capture");
                manip.ApplyTrackedHands(edgeL,true,edgeR,true);
                manip.ApplyTrackedHands(midpoint-half*3,true,midpoint+half*3,true);
                Need(!manip.Scaling&&spatial.ContentScale==1&&spatial.RadiusMultiplier==1,"Held mixed-region hand became a scaling partner without a fresh pinch");
                manip.ApplyTrackedHands(edgeL,false,edgeR,false);
                spatial.Initialize(center,0,.3f,new Vector3(.2f,-.4f,.1f),1);
                manip.ApplyTrackedHands(edgeL,true,edgeR,true);manip.ApplyTrackedHands(midpoint-half*3,true,midpoint+half*3,true);
                Need(manip.Scaling&&spatial.RadiusMultiplier>1&&spatial.ContentScale==1,"Fresh same-region edge pair did not regain independent scaling");
                float radiusAfterPair=spatial.RadiusMultiplier;manip.ApplyTrackedHands(midpoint-half*3,true,edgeR,false);
                Need(Mathf.Approximately(spatial.RadiusMultiplier,radiusAfterPair),"Same-region hand release changed circle size");manip.Release();
                spatial.Initialize(center,0,.3f,new Vector3(.2f,-.4f,.1f),1);
                manip.ApplyTrackedHands(edgeL,true,edgeR,true);manip.ApplyTrackedHands(edgeL,false,edgeR,true);
                var retainedPlatform=spatial.PlatformCenter;
                manip.ApplyTrackedHands(l,true,edgeR,true);manip.ApplyTrackedHands(l+Vector3.right*.15f,true,edgeR,true);
                Need(spatial.PlatformCenter==retainedPlatform&&spatial.ContentOffset==Vector3.zero&&!manip.Scaling,"New mixed hand stole retained same-region partner's capture");
                manip.ApplyTrackedHands(l,false,edgeR,false);
                spatial.Initialize(center,0,.3f,new Vector3(.2f,-.4f,.1f),1);
                manip.ApplyTrackedHands(l,true,edgeR,false);manip.ApplyTrackedHands(l,false,edgeR,true);
                Need(manip.CapturedRegion==WorkspaceGrabRegion.Edge,"Nonoverlapping fresh hand inherited previous region");manip.Release();
                spatial.Initialize(center,0,.3f,new Vector3(.2f,-.4f,.1f),1);
                manip.ApplyTrackedHands(edgeL,false,r,true);manip.ApplyTrackedHands(edgeL,true,r,true);
                manip.ApplyTrackedHands(edgeL,true,r,false);
                Need(!manip.Grabbed&&!manip.Scaling,"Right-primary mixed handover retained capture");
                manip.ApplyTrackedHands(edgeL,true,edgeR,true);
                Need(!manip.Scaling&&spatial.ContentScale==1&&spatial.RadiusMultiplier==1,"Left held hand bypassed fresh-pinch requirement");
                manip.ApplyTrackedHands(edgeL,false,edgeR,false);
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
