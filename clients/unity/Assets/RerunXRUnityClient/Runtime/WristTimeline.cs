using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Hands;
namespace RerunXR.Presentation
{
    public sealed class WristTimeline:MonoBehaviour
    {
        public TimelinePanel Panel {get;private set;}
        WorkspacePresenter owner;Canvas canvas;CanvasGroup group;PanelReveal reveal;
        readonly List<XRHandSubsystem> systems=new List<XRHandSubsystem>();
        bool havePlacement;bool visible,left,pending;double since;bool candidate;
        Vector3 velocity,fullPosition;Quaternion fullRotation=Quaternion.identity;
        void Start()
        {
            owner=GetComponent<WorkspacePresenter>();if(owner==null)return;
            var go=new GameObject("Wrist replay",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));
            canvas=go.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;canvas.overrideSorting=true;canvas.sortingOrder=32761;group=go.GetComponent<CanvasGroup>();
            reveal=PanelReveal.Ensure(go);Panel=go.AddComponent<TimelinePanel>();Panel.CompactWrist=true;Panel.Initialize(owner,group);canvas.enabled=false;
            // A wrist surface has no floating-window chrome or persistence.
            var window=go.GetComponent<PanelWindowController>();if(window!=null)Destroy(window);
        }
        public bool EligibleForPresentation=>owner!=null&&owner.view!=null&&owner.Ready&&owner.ConnectionWizard?.PresentationOpen!=true&&owner.motion!=null&&owner.motion.ContentReady&&owner.motion.requested&&!owner.motion.MenuSuspended&&owner.motion.MenuVisibility>=.999f;
        void LateUpdate()
        {
            if(Panel==null)return;
            if(!EligibleForPresentation){HideImmediately();return;}
            SubsystemManager.GetSubsystems(systems);var system=systems.Find(s=>s.running);
            bool Pose(XRHand hand,out Pose pose){pose=default;return hand.isTracked&&hand.GetJoint(XRHandJointID.Wrist).TryGetPose(out pose);}
            var origin=owner.view.transform.parent;
            bool Eligible(XRHand hand,out Pose pose){if(!Pose(hand,out pose))return false;var normal=origin.TransformDirection(pose.rotation*Vector3.up);return Vector3.Dot(normal,(owner.view.transform.position-origin.TransformPoint(pose.position)).normalized)<(visible?-.25f:-.55f);}
            Pose pose=default;bool valid=false;
            if(system!=null){valid=Eligible(left?system.leftHand:system.rightHand,out pose);if(!visible&&!valid){left=!left;valid=Eligible(left?system.leftHand:system.rightHand,out pose);}}
            bool wants=valid&&owner.Ready;var now=Time.realtimeSinceStartupAsDouble;
            if(wants!=visible){if(!pending||candidate!=wants){pending=true;candidate=wants;since=now;}else if(now-since>=(wants?.2:.3)&&!Panel.Captured){visible=wants;pending=false;}}else pending=false;
            if(system==null||!Pose(left?system.leftHand:system.rightHand,out _)){visible=false;Panel.Release();}
            reveal.SetVisible(visible);canvas.enabled=visible||reveal.Progress>0;group.alpha=1;
            if(!visible){Panel.transform.SetPositionAndRotation(fullPosition,fullRotation);Panel.transform.localScale=Vector3.one*(.24f/1000);reveal.Apply(Panel.EffectiveRect.height,Time.unscaledDeltaTime);if(reveal.Progress<=0)havePlacement=false;return;}
            float scale=.24f/1000;
            var target=origin.TransformPoint(pose.position)+Vector3.up*(.06f+Panel.EffectiveRect.height*scale*.5f);
            var forward=target-owner.view.transform.position;var rotation=UiSurfaceOrientation.FacingViewerNoRoll(forward,fullRotation);
            FollowPose(target,rotation,Time.unscaledDeltaTime);
            Panel.transform.localScale=Vector3.one*scale;reveal.Apply(Panel.EffectiveRect.height,Time.unscaledDeltaTime);Panel.Refresh();
        }
        void FollowPose(Vector3 target,Quaternion rotation,float deltaTime)
        {
            fullPosition=owner.ReducedMotion||!havePlacement?target:Vector3.SmoothDamp(fullPosition,target,ref velocity,.3f,Mathf.Infinity,deltaTime);
            fullRotation=owner.ReducedMotion||!havePlacement?rotation:Quaternion.Slerp(fullRotation,rotation,1-Mathf.Exp(-deltaTime/.4f));
            fullRotation=UiSurfaceOrientation.FacingViewerNoRoll(fullRotation*Vector3.forward,fullRotation);
            Panel.transform.SetPositionAndRotation(fullPosition,fullRotation);
            havePlacement=true;
        }
        public void HideImmediately(){reveal?.HideImmediately();visible=false;pending=false;havePlacement=false;velocity=Vector3.zero;Panel?.Release();if(canvas!=null)canvas.enabled=false;if(group!=null)group.alpha=0;}
        void OnDestroy(){if(Panel!=null)Destroy(Panel.gameObject);}
    }
}
