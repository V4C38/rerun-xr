using RerunXR.Client;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR;
using UnityEngine.XR.Hands;
namespace RerunXR.Presentation
{
    /// <summary>Debounced wrist viewport button, with an explicit controller fallback.</summary>
    public sealed class WristTogglePresentation : MonoBehaviour
    {
        public RerunTheme theme;
        public bool ControllerFallback {get;private set;}
        public bool Hovered {get;private set;}
        public bool Contact {get;private set;}
        public bool Visible=>anchor!=null && anchor.Visibility!=WorkspaceVisibility.Hidden;
        public bool RightWrist {get;private set;}
        public PalmGestureGate Gate {get;}=new PalmGestureGate();
        readonly OneEuroVector3 filter=new OneEuroVector3();
        MotionSystem anchor,pressMotion;
        Canvas canvas;
        CanvasGroup group;
        RoundedPanelGraphic fill;
        Image icon;
        Transform face;
        bool wasPressed,hasMode,lastController;
        public void Configure(RerunTheme colors)
        {
            theme=colors;if(anchor!=null)return;
            var canvasRoot=new GameObject("Wrist viewport toggle",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));canvasRoot.transform.SetParent(transform,false);
            canvas=canvasRoot.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;canvas.overrideSorting=true;canvas.sortingOrder=32760;group=canvasRoot.GetComponent<CanvasGroup>();
            WristOverlay.Apply(canvasRoot.transform);
            canvas.enabled=false;group.alpha=0;canvasRoot.transform.localScale=Vector3.one*(theme.wristDiameter/26);
            canvasRoot.GetComponent<RectTransform>().sizeDelta=new Vector2(26,26);
            RerunPanelChrome.Surface(canvasRoot.transform,"Wrist edge",new Rect(-13,-13,26,26),theme.stroke,13);
            fill=RerunPanelChrome.Surface(canvasRoot.transform,"Wrist viewport",new Rect(-12.5f,-12.5f,25,25),theme.title,12.5f);
            face=fill.transform;
            icon=RerunPanelChrome.Icon(face,PanelIcon.Spatial,new Rect(-7,-7,14,14),theme.text);
            WristOverlay.Apply(canvasRoot.transform);
            anchor=canvasRoot.AddComponent<MotionSystem>();anchor.theme=theme;anchor.ConfigureChoreography(MotionRole.Wrist);
            anchor.SetFullPose(canvasRoot.transform.position,canvasRoot.transform.rotation,theme.wristDiameter/26);anchor.SetInitialScale(theme.wristDiameter/26);
            pressMotion=face.gameObject.AddComponent<MotionSystem>();pressMotion.theme=theme;pressMotion.ConfigureChoreography(MotionRole.Wrist);pressMotion.requested=true;
        }
        public void ResetTracking(){Gate.Reset();filter.Reset();wasPressed=false;Hovered=Contact=false;if(anchor!=null)anchor.requested=false;if(canvas!=null)canvas.enabled=false;if(group!=null)group.alpha=0;}
        public bool UpdateTracking(XRHandSubsystem subsystem,InputDevice leftController,InputDevice rightController,Camera head,bool dominantRight,bool shown,bool reduced,bool allowPress=true)
        {
            if(theme==null || anchor==null || head==null){ResetTracking();return false;}
            RightWrist=!dominantRight;
            var hand=subsystem!=null?(RightWrist?subsystem.rightHand:subsystem.leftHand):default;
            var other=subsystem!=null?(RightWrist?subsystem.leftHand:subsystem.rightHand):default;
            var origin=head.transform.parent;
            Vector3 World(Vector3 p)=>origin!=null?origin.TransformPoint(p):p;
            Vector3 Direction(Vector3 p)=>origin!=null?origin.TransformDirection(p):p;
            UnityEngine.Pose wrist=default,palm=default;
            var tracked=hand.isTracked && hand.GetJoint(XRHandJointID.Wrist).TryGetPose(out wrist) && hand.GetJoint(XRHandJointID.Palm).TryGetPose(out palm);
            Vector3 position;Quaternion orientation;bool facing;
            ControllerFallback=!tracked;
            if(hasMode && lastController!=ControllerFallback){Gate.Reset();filter.Reset();wasPressed=false;}
            hasMode=true;lastController=ControllerFallback;
            if(tracked)
            {
                // The button is offset off the wrist surface; its local +Z points away from the user.
                var normal=Direction(palm.rotation*Vector3.up).normalized;
                position=World(wrist.position)+normal*.04f+Direction((wrist.position-palm.position).normalized)*.02f;
                var toHead=(head.transform.position-position).normalized;
                facing=Vector3.Dot(normal,toHead)>theme.wristFacingThreshold;
                var up=Direction(wrist.rotation*Vector3.forward);
                orientation=Quaternion.LookRotation(-normal,up);
            }
            else
            {
                var controller=RightWrist?rightController:leftController;
                if(!controller.TryGetFeatureValue(CommonUsages.isTracked,out var isTracked) || !isTracked || !controller.TryGetFeatureValue(CommonUsages.devicePosition,out var p) || !controller.TryGetFeatureValue(CommonUsages.deviceRotation,out var q)) {ResetTracking();return false;}
                position=World(p+q*new Vector3(0,.03f,-.015f));
                var forward=(position-head.transform.position).normalized;orientation=Quaternion.LookRotation(forward,Vector3.up);facing=true;tracked=true;
            }
            var now=Time.realtimeSinceStartupAsDouble;
            position=filter.Filter(position,now,theme.handFilterMinCutoff,theme.handFilterBeta,theme.handFilterDerivativeCutoff);
            var visible=ControllerFallback || Gate.Update(facing,tracked,now,theme.wristOpenDelay,theme.wristCloseDelay);
            anchor.SetReducedMotion(reduced);anchor.SetFullPose(position,orientation,theme.wristDiameter/26);anchor.requested=visible;
            Hovered=Contact=false;
            if(visible && other.isTracked && other.GetJoint(XRHandJointID.IndexTip).TryGetPose(out var tip))
            {
                var local=Quaternion.Inverse(orientation)*(World(tip.position)-position);
                var inside=new Vector2(local.x,local.y).magnitude<=theme.wristDiameter*.5f;
                Hovered=inside && Mathf.Abs(local.z)<=theme.wristHoverDistance;
                Contact=inside && Mathf.Abs(local.z)<=theme.wristContactDistance;
            }
            var rayHeld=false;
            if(visible && other.isTracked && other.GetJoint(XRHandJointID.IndexTip).TryGetPose(out var rayTip) && other.GetJoint(XRHandJointID.ThumbTip).TryGetPose(out var rayThumb) && other.GetJoint(XRHandJointID.Palm).TryGetPose(out var rayPalm))
            {
                var ray=new Ray(World(rayTip.position),Direction(rayTip.position-rayPalm.position).normalized);
                if(new Plane(orientation*Vector3.forward,position).Raycast(ray,out var distance) && distance>=0 && distance<=theme.grabRayDistance)
                {
                    var local=Quaternion.Inverse(orientation)*(ray.GetPoint(distance)-position);
                    var inside=new Vector2(local.x,local.y).magnitude<=theme.wristDiameter*.5f;
                    Hovered|=inside;rayHeld=inside && Vector3.Distance(rayTip.position,rayThumb.position)<.025f;
                }
            }
            fill.color=Hovered?theme.hover:theme.title;icon.color=shown?theme.selection:theme.text;
            pressMotion.SetReducedMotion(reduced);pressMotion.SetFullPose(position+orientation*Vector3.forward*(Contact||rayHeld?theme.wristPressDepth:0),orientation,1);
            canvas.enabled=anchor.Visibility!=WorkspaceVisibility.Hidden;group.alpha=anchor.Opacity;
            if(!allowPress)return false;
            var down=Contact||rayHeld;var pressed=down && !wasPressed;wasPressed=down;return pressed;
        }
        void OnDisable(){ResetTracking();}
    }
}
