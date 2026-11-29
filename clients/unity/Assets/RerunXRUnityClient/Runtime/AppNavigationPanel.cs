using System;
using System.Collections.Generic;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR;
using UnityEngine.XR.Hands;

namespace RerunXR.Presentation
{
    /// <summary>Either-wrist menu with a controller shortcut.</summary>
    public sealed class AppNavigationPanel : MonoBehaviour
    {
        public const int PointerKind=21;
        public static readonly Rect ButtonRect=new Rect(-45,-45,90,90);
        sealed class Surface
        {
            internal Vector3 Position;internal Quaternion Rotation=Quaternion.identity;internal PanelReveal Reveal;internal Transform Root;internal Canvas Canvas;internal RoundedPanelGraphic Fill;
            internal bool Visible;internal readonly PalmGestureGate Gate=new PalmGestureGate();
            internal readonly OneEuroVector3 Filter=new OneEuroVector3();
        }
        readonly List<XRHandSubsystem> hands=new List<XRHandSubsystem>();
        Camera head;Func<bool> expanded,dominantRight;Action openMenu,closeMenu;RerunTheme theme;
        Surface left,right;Surface[] surfaces=Array.Empty<Surface>();bool previousPrimary;
        public Transform TutorialSurface=>left?.Visible==true?left.Root:right?.Visible==true?right.Root:null;
        public bool ScreenHud=>false;
        public bool LeftPalmVisible=>left?.Visible==true;
        public bool RightPalmVisible=>right?.Visible==true;
        public bool Captured {get;private set;}
        public bool Interactive=>isActiveAndEnabled&&head!=null&&(LeftPalmVisible||RightPalmVisible);
        public void Initialize(RerunTheme style,Camera camera,Func<bool> menuVisible,Action open,Action close=null,Func<bool> rightHanded=null)
        {
            theme=style;head=camera;expanded=menuVisible;openMenu=open;closeMenu=close;dominantRight=rightHanded;
            left=MakeSurface("Left palm menu");right=MakeSurface("Right palm menu");surfaces=new[]{left,right};
        }
        Surface MakeSurface(string name)
        {
            var obj=new GameObject(name,typeof(RectTransform),typeof(Canvas));obj.transform.SetParent(transform,false);obj.transform.localScale=Vector3.one*(.024f/90);
            obj.GetComponent<RectTransform>().sizeDelta=ButtonRect.size;var canvas=obj.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;
            var fill=RerunPanelChrome.Surface(obj.transform,"Menu button",ButtonRect,theme.panel,45);
            var hover=fill.gameObject.AddComponent<RadialHoverFeedback>();hover.Initialize(theme,theme.panel);hover.UseOverlay(4200);
            var gear=new GameObject("Gear",typeof(RectTransform),typeof(CanvasRenderer),typeof(WristGearGraphic));gear.transform.SetParent(obj.transform,false);gear.GetComponent<RectTransform>().sizeDelta=new Vector2(48,48);gear.GetComponent<WristGearGraphic>().color=Color.white;
            WristOverlay.Apply(obj.transform);
            canvas.enabled=false;return new Surface{Root=obj.transform,Canvas=canvas,Fill=fill,Reveal=PanelReveal.Ensure(obj)};
        }
        void LateUpdate(){foreach(var surface in surfaces){
            surface.Root.SetPositionAndRotation(surface.Position,surface.Rotation);surface.Root.localScale=Vector3.one*(.024f/90);
            surface.Reveal.SetVisible(surface.Visible);surface.Reveal.Apply(90,Time.unscaledDeltaTime);
            surface.Root.SetPositionAndRotation(surface.Position,surface.Rotation);surface.Root.localScale=Vector3.one*(.024f/90*PanelReveal.Ease(surface.Reveal.Progress));
            surface.Canvas.enabled=surface.Visible||surface.Reveal.Progress>0;
        }}
#if UNITY_EDITOR
        public bool VerificationOwnsWristPose {get;set;}
#endif
        void Update()
        {
#if UNITY_EDITOR
            if(VerificationOwnsWristPose)return;
#endif
            if(head==null||theme==null)return;
            SubsystemManager.GetSubsystems(hands);var subsystem=hands.Find(item=>item.running);
            UpdatePalm(left,subsystem!=null?subsystem.leftHand:default);UpdatePalm(right,subsystem!=null?subsystem.rightHand:default);
            var node=(dominantRight?.Invoke()??true)?XRNode.LeftHand:XRNode.RightHand;
            var controller=InputDevices.GetDeviceAtXRNode(node);controller.TryGetFeatureValue(CommonUsages.primaryButton,out var primary);
            if(primary&&!previousPrimary)Activate();previousPrimary=primary;
        }
        void UpdatePalm(Surface surface,XRHand hand)
        {
            bool tracked=hand.isTracked&&hand.GetJoint(XRHandJointID.Wrist).TryGetPose(out var palm);
            if(!tracked){surface.Gate.Reset();surface.Filter.Reset();surface.Visible=false;surface.Reveal.SetVisible(false);surface.Canvas.enabled=surface.Reveal.Progress>0;return;}
            hand.GetJoint(XRHandJointID.Wrist).TryGetPose(out palm);
            var origin=head.transform.parent;var normal=origin!=null?origin.TransformDirection(palm.rotation*Vector3.up):palm.rotation*Vector3.up;
            var wristPosition=origin!=null?origin.TransformPoint(palm.position):palm.position;
            var position=wristPosition+normal.normalized*theme.wristMenuOffset;
            bool facing=Vector3.Dot(normal.normalized,(head.transform.position-position).normalized)>theme.wristFacingThreshold;
            surface.Visible=surface.Gate.Update(facing,true,Time.realtimeSinceStartupAsDouble,theme.wristOpenDelay,theme.wristCloseDelay);
            var up=origin!=null?origin.TransformDirection(palm.rotation*Vector3.forward):palm.rotation*Vector3.forward;
            position=surface.Filter.Filter(position,Time.realtimeSinceStartupAsDouble,theme.handFilterMinCutoff,theme.handFilterBeta,theme.handFilterDerivativeCutoff);
            surface.Position=position;surface.Rotation=Quaternion.LookRotation(-normal,up);surface.Canvas.enabled=surface.Visible||surface.Reveal.Progress>0;
        }
        void Activate(){NarratorCoordinator.Active?.UserInteraction();if(expanded?.Invoke()==true)closeMenu?.Invoke();else openMenu?.Invoke();}
        bool Hit(Surface surface,Ray ray,out float distance)
        {
            distance=0;return surface!=null&&surface.Visible&&surface.Reveal.Interactive&&new Plane(surface.Root.forward,surface.Root.position).Raycast(ray,out distance)&&distance>=0&&distance<=3&&ButtonRect.Contains((Vector2)surface.Root.InverseTransformPoint(ray.GetPoint(distance)));
        }
        public bool RaycastDistance(Ray ray,out float distance)
        {
            distance=float.PositiveInfinity;if(!Interactive)return false;
            foreach(var surface in surfaces)if(Hit(surface,ray,out var hit)&&hit<distance)distance=hit;
            return !float.IsPositiveInfinity(distance);
        }
        public Transform ContactFrame(Ray ray){Surface best=null;float distance=float.PositiveInfinity;foreach(var surface in surfaces)if(Hit(surface,ray,out var d)&&d<distance){best=surface;distance=d;}return best?.Root;}
        public bool NearSurface(Vector3 point)=>TryNearSurface(point,out _,out _);
        public bool TryNearSurface(Vector3 point,out Ray ray,out float distance)
        {
            ray=default;distance=float.PositiveInfinity;if(!Interactive)return false;
            foreach(var surface in surfaces)
            {
                if(surface==null||!surface.Visible)continue;float d=Mathf.Abs(Vector3.Dot(point-surface.Root.position,surface.Root.forward));
                if(d<=.012f&&d<distance&&ButtonRect.Contains((Vector2)surface.Root.InverseTransformPoint(point))){distance=d;ray=new Ray(point-surface.Root.forward*.1f,surface.Root.forward);}
            }
            return !float.IsPositiveInfinity(distance);
        }
        public bool Pointer(Ray ray,bool pressed,bool held)
        {
            bool hit=RaycastDistance(ray,out _);foreach(var surface in surfaces)if(surface!=null)surface.Fill.color=Hit(surface,ray,out _)?theme.hover:theme.panel;
            if(pressed&&hit){Captured=held;Activate();}if(!held)Captured=false;return hit;
        }
        public void UpdateHover(IReadOnlyList<ControlHover.Pointer> pointers)
        {
            foreach (var surface in surfaces)
            {
                if (surface == null) continue;
                float hovered = 0;
                if (Interactive)
                {
                    foreach (var pointer in pointers)
                    {
                        if (Hit(surface, pointer.Ray, out var distance) && distance <= pointer.Nearest + .0001f)
                        {
                            hovered = Mathf.Max(hovered, pointer.Strength);
                        }
                    }
                }
                ControlHover.Apply(surface.Fill, theme, theme.panel, hovered);
            }
        }
        public void Release(){Captured=false;foreach(var surface in surfaces)if(surface!=null)surface.Fill.color=theme.panel;}
        void OnDisable(){Release();foreach(var surface in surfaces)if(surface!=null){surface.Visible=false;surface.Canvas.enabled=false;surface.Gate.Reset();surface.Filter.Reset();surface.Reveal.HideImmediately();}}
    }
}
