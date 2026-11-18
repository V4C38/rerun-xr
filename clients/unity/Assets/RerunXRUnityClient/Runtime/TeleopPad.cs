using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR;
using UnityEngine.XR.Hands;
using CommonUsages=UnityEngine.XR.CommonUsages;

namespace RerunXR.Presentation
{
    /// <summary>Capability-gated, hand-relative teleoperation. Transport results are authoritative.</summary>
    public sealed class TeleopPad:MonoBehaviour
    {
        public event Action<double[],double[]> TwistRequested;
        public event Action StopRequested;
        public event Action GoalRequested;
        public float MaximumForward=.5f,MaximumYaw=.8f;
        static readonly Rect Full=new Rect(-300,-230,600,460),Collapsed=new Rect(-220,-35,440,70);
        static readonly Rect EmergencyStop=new Rect(144,-30,132,60);
        static readonly Rect Goal=new Rect(-276,-206,552,60);
        static readonly Rect Close=new Rect(156,110,120,60),Stick=new Rect(-100,-110,200,200);
        readonly List<XRHandSubsystem> hands=new List<XRHandSubsystem>();
        RectTransform panel,thumb,collapsed; Canvas canvas,collapsedCanvas; Text status,toggle,goal;
        MotionSystem workspace,panelMotion,collapsedMotion; CanvasGroup panelFade,collapsedFade; Camera head;Transform trackingOrigin;
        bool available,configured,open=true,visible,held;Vector2 demand;double nextSend,lastPointer;bool goalAvailable;
        public static Rect PanelRect=>Full;public static Rect GoalRect=>Goal;
        public static IEnumerable<Rect> ControlBounds=>new[]{Close,EmergencyStop,Goal,Stick};
        public bool Captured=>held;
        public bool Visible=>visible;
        public RectTransform Panel=>panel;
        public void Initialize(RerunTheme theme,MotionSystem root,Camera camera,Transform origin)
        {
            workspace=root;head=camera;trackingOrigin=origin;
            var go=new GameObject("DimOS teleoperation",typeof(RectTransform),typeof(Canvas));
            go.transform.SetParent(transform,false);panel=go.GetComponent<RectTransform>();panel.sizeDelta=Full.size;
            canvas=go.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;
            var chrome=go.AddComponent<RerunPanelChrome>();chrome.Initialize(theme,PanelIcon.Entities,UiLocalization.Text("DimOS teleop"),panel.sizeDelta);
            toggle=ControlHover.Button(RerunPanelChrome.Label(panel,UiLocalization.Text("Collapse"),Close,theme,16),theme);
            var stop=ControlHover.Button(RerunPanelChrome.Label(panel,UiLocalization.Text("STOP"),EmergencyStop,theme,16),theme);stop.color=theme.error;
            status=RerunPanelChrome.Label(panel,"",new Rect(-276,110,420,60),theme,16);
            ControlHover.Bind(RerunPanelChrome.Surface(panel,"Joystick",Stick,theme.title,100),theme);
            thumb=RerunPanelChrome.Surface(panel,"Joystick position",new Rect(-14,-24,28,28),theme.selection,14).rectTransform;
            goal=ControlHover.Button(RerunPanelChrome.Label(panel,UiLocalization.Text("Select a goal, then send explicitly"),Goal,theme,16),theme);
            var closed=new GameObject("Open DimOS teleoperation",typeof(RectTransform),typeof(Canvas));closed.transform.SetParent(transform,false);
            collapsed=closed.GetComponent<RectTransform>();collapsedCanvas=closed.GetComponent<Canvas>();collapsedCanvas.renderMode=RenderMode.WorldSpace;
            closed.AddComponent<RerunPanelChrome>().Initialize(theme,PanelIcon.Entities,UiLocalization.Text("Teleop · tap to open"),new Vector2(440,70));
            panelMotion=go.AddComponent<MotionSystem>();panelMotion.theme=theme;panelMotion.ConfigureChoreography(MotionRole.Wrist);
            collapsedMotion=closed.AddComponent<MotionSystem>();collapsedMotion.theme=theme;collapsedMotion.ConfigureChoreography(MotionRole.Wrist);
            panelFade=go.AddComponent<CanvasGroup>();collapsedFade=closed.AddComponent<CanvasGroup>();
            canvas.enabled=collapsedCanvas.enabled=false;
        }
        public void SetGoal(bool value,string text){goalAvailable=value;if(goal!=null)goal.text=text;}
        public void SetAvailable(bool value,string reason,bool isConfigured=true)
        {
            if(available&&!value)Release();available=value;configured=isConfigured;
            if(status!=null)status.text=value?UiLocalization.Text("Ready · hold to drive"):reason??"Disconnected";
        }
        public void SetResult(bool ok,string reason)
        {
            if(status!=null)status.text=ok?UiLocalization.Text("Command delivered"):reason??UiLocalization.Text("Command failed");
            if(!ok)Release();
        }
        public void Release()
        {
            if(!held)return;held=false;demand=Vector2.zero;
            if(thumb!=null)thumb.anchoredPosition=Stick.center;
            StopRequested?.Invoke();
        }
        void OnDisable(){Release();if(panelMotion!=null)panelMotion.requested=false;if(collapsedMotion!=null)collapsedMotion.requested=false;if(canvas!=null)PanelWindowController.PresentCanvas(canvas,panelMotion,false);if(collapsedCanvas!=null)PanelWindowController.PresentCanvas(collapsedCanvas,collapsedMotion,false);visible=false;}
        void OnApplicationPause(bool paused){if(paused)Release();}
        void OnApplicationFocus(bool focused){if(!focused)Release();}
        bool HandPosition(out Vector3 position)
        {
            var controller=InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
            if(controller.TryGetFeatureValue(CommonUsages.isTracked,out var tracked)&&tracked&&controller.TryGetFeatureValue(CommonUsages.devicePosition,out var local))
            {position=trackingOrigin.TransformPoint(local);return true;}
            SubsystemManager.GetSubsystems(hands);
            foreach(var subsystem in hands)if(subsystem.running&&subsystem.leftHand.isTracked&&subsystem.leftHand.GetJoint(XRHandJointID.Wrist).TryGetPose(out var wrist))
            {position=trackingOrigin.TransformPoint(wrist.position);return true;}
            #if UNITY_EDITOR
            position=head.transform.position-head.transform.right*.35f+head.transform.forward*.65f-head.transform.up*.25f;return true;
            #else
            position=default;return false;
            #endif
        }
        void LateUpdate()
        {
            if(panel==null)return;
            var hand=Vector3.zero;
            visible=configured&&workspace!=null&&workspace.requested&&workspace.ContentReady&&HandPosition(out hand);
            panelMotion.requested=visible&&open;collapsedMotion.requested=visible&&!open;
            panelMotion.reducedMotion=collapsedMotion.reducedMotion=workspace!=null&&workspace.reducedMotion;
            panelFade.alpha=panelMotion.Opacity;collapsedFade.alpha=collapsedMotion.Opacity;
            PanelWindowController.PresentCanvas(canvas,panelMotion);PanelWindowController.PresentCanvas(collapsedCanvas,collapsedMotion);
            if(!visible){Release();return;}
            var position=hand+Vector3.up*.13f;
            var orientation=Quaternion.LookRotation(position-head.transform.position,Vector3.up);
            panelMotion.SetFullPose(position,orientation,.00065f);collapsedMotion.SetFullPose(position,orientation,.00065f);
            // A held boolean is not input: right-hand/controller loss or stopped
            // pointer dispatch must not keep a valid left-wrist anchor driving.
            if(held&&Time.realtimeSinceStartupAsDouble-lastPointer>.15)Release();
            if(held&&Time.realtimeSinceStartupAsDouble>=nextSend)
            {
                nextSend=Time.realtimeSinceStartupAsDouble+.05;
                TwistRequested?.Invoke(new[]{(double)demand.y*MaximumForward,0d,0d},new[]{0d,0d,-(double)demand.x*MaximumYaw});
            }
        }
        bool Hit(Ray ray,out float distance,out Vector2 local)
        {
            local=default;distance=0;
            var target=open?panel:collapsed;
            if(!visible||!(open?panelMotion:collapsedMotion).Interactive||!new Plane(target.forward,target.position).Raycast(ray,out distance)||distance<0||distance>5)return false;
            local=target.InverseTransformPoint(ray.GetPoint(distance));return (open?Full:Collapsed).Contains(local);
        }
        internal enum PointerControl { None, Toggle, EmergencyStop, Goal, Stick }
        internal Transform PointerSurface=>open?panel:collapsed;
        internal PointerControl ControlAt(Vector2 local)
        {
            if(!open||Close.Contains(local))return PointerControl.Toggle;
            if(EmergencyStop.Contains(local))return PointerControl.EmergencyStop;
            if(goalAvailable&&Goal.Contains(local))return PointerControl.Goal;
            return available&&Stick.Contains(local)?PointerControl.Stick:PointerControl.None;
        }
        public bool RaycastDistance(Ray ray,out float distance)=>Hit(ray,out distance,out _);
        public bool TryNearSurface(Vector3 point,out Ray ray,out float distance)
        {
            ray=default;distance=float.PositiveInfinity;if(!visible)return false;
            var target=open?panel:collapsed;var local=target.InverseTransformPoint(point);if(!(open?Full:Collapsed).Contains((Vector2)local))return false;
            distance=Mathf.Abs(Vector3.Dot(point-target.position,target.forward));if(distance>.012f)return false;
            ray=new Ray(point-target.forward*.1f,target.forward);return true;
        }
        public void Pointer(Ray ray,bool pressed,bool down)
        {
            if(!down){Release();return;}
            lastPointer=Time.realtimeSinceStartupAsDouble;
            if(!Hit(ray,out _,out var local)){if(!held)return;local=Stick.center;}
            if(pressed&&(!open||Close.Contains(local))){Release();open=!open;return;}
            if(pressed&&open&&EmergencyStop.Contains(local)){Release();StopRequested?.Invoke();return;}
            if(pressed&&open&&Goal.Contains(local)&&goalAvailable){GoalRequested?.Invoke();return;}
            if(pressed&&open&&available&&Stick.Contains(local)){held=true;nextSend=0;}
            if(!held)return;
            demand=Vector2.ClampMagnitude((local-Stick.center)/(Stick.width*.5f),1);
            if(demand.magnitude<.08f)demand=Vector2.zero;
            thumb.anchoredPosition=Stick.center+demand*80;
        }
    }
}
