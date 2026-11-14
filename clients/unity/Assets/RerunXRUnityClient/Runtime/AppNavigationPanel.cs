using System;
using System.Collections.Generic;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR;
using UnityEngine.XR.Hands;

namespace RerunXR.Presentation
{
    /// <summary>Persistent screen-edge recovery menu, with additional either-palm access on a headset.</summary>
    public sealed class AppNavigationPanel : MonoBehaviour
    {
        public const int PointerKind=21;
        public static readonly Rect ButtonRect=new Rect(-45,-30,90,60);
        sealed class Surface
        {
            internal Vector3 Position;internal Quaternion Rotation=Quaternion.identity;internal PanelReveal Reveal;internal Transform Root;internal Canvas Canvas;internal RoundedPanelGraphic Fill;
            internal RoundedPanelGraphic WorkspaceFill;internal Image WorkspaceIcon;
            internal bool Visible;internal readonly PalmGestureGate Gate=new PalmGestureGate();
            internal readonly OneEuroVector3 Filter=new OneEuroVector3();
        }
        readonly List<XRHandSubsystem> hands=new List<XRHandSubsystem>();
        Camera head;Func<bool> expanded,dominantRight;Action openMenu,closeMenu;RerunTheme theme;
        Action toggleWorkspace;Func<bool> workspaceAvailable,workspaceShown;
        static readonly Rect WorkspaceButtonRect=new Rect(65,-45,90,90);
        public void ConfigureWorkspaceToggle(Func<bool> available,Func<bool> shown,Action toggle){workspaceAvailable=available;workspaceShown=shown;toggleWorkspace=toggle;}
        Surface hud,left,right;Surface[] surfaces=Array.Empty<Surface>();bool previousPrimary,trackingUnavailable=true;
        public Transform TutorialSurface=>left?.Visible==true?left.Root:right?.Visible==true?right.Root:hud?.Visible==true?hud.Root:null;
        public bool ScreenHud {get;private set;}
        public bool LeftPalmVisible=>left?.Visible==true;
        public bool RightPalmVisible=>right?.Visible==true;
        public bool Captured {get;private set;}
        public bool Interactive=>isActiveAndEnabled&&head!=null&&(hud?.Visible==true||LeftPalmVisible||RightPalmVisible);
        public void Initialize(RerunTheme style,Camera camera,Func<bool> menuVisible,Action open,Action close=null,Func<bool> rightHanded=null)
        {
            theme=style;head=camera;expanded=menuVisible;openMenu=open;closeMenu=close;dominantRight=rightHanded;
            ScreenHud=UseScreenHud();hud=MakeSurface("Screen menu");left=MakeSurface("Left palm menu");right=MakeSurface("Right palm menu");surfaces=new[]{hud,left,right};
            // The recovery button draws over scene geometry, including full-screen volumes.
            hud.Canvas.overrideSorting=true;hud.Canvas.sortingOrder=32760;
            foreach(var graphic in hud.Root.GetComponentsInChildren<Graphic>())
            {
                var material=new Material(graphic.material){renderQueue=5000};
                material.SetInt("unity_GUIZTestMode",(int)UnityEngine.Rendering.CompareFunction.Always);
                graphic.material=material;hudMaterials.Add(material);VolumePanelDepth.RegisterOverlay(graphic);
            }
            PlaceHud();
        }
        // Keep a recovery affordance even when Android emulator hardware strings vary.
        static bool UseScreenHud()
        {
            if(Application.isEditor)return true;
#if UNITY_ANDROID
            using(var build=new AndroidJavaClass("android.os.Build"))
            {
                var hardware=build.GetStatic<string>("HARDWARE")??"";
                var model=build.GetStatic<string>("MODEL")??"";
                return hardware.Contains("goldfish")||hardware.Contains("ranchu")||model.Contains("sdk_gphone")||model.Contains("Emulator");
            }
#else
            return false;
#endif
        }
        readonly List<Material> hudMaterials=new List<Material>();
        void OnEnable(){Application.onBeforeRender+=PlaceHud;}
        void OnDestroy(){foreach(var material in hudMaterials){if(Application.isPlaying)Destroy(material);else DestroyImmediate(material);}}
        Surface MakeSurface(string name)
        {
            var obj=new GameObject(name,typeof(RectTransform),typeof(Canvas));obj.transform.SetParent(transform,false);obj.transform.localScale=Vector3.one*.001f;
            bool wrist=name!="Screen menu";if(wrist)obj.transform.localScale=Vector3.one*(.024f/90);
            obj.GetComponent<RectTransform>().sizeDelta=ButtonRect.size;var canvas=obj.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;
            var fill=RerunPanelChrome.Surface(obj.transform,"Menu button",ButtonRect,theme.panel,wrist?45:theme.radiusPanel);
            var hover=fill.gameObject.AddComponent<RadialHoverFeedback>();hover.Initialize(theme,theme.panel);hover.UseOverlay(wrist?4200:5000);
            if(wrist)fill.rectTransform.sizeDelta=new Vector2(90,90);
            if(wrist){var gear=new GameObject("Gear",typeof(RectTransform),typeof(CanvasRenderer),typeof(WristGearGraphic));gear.transform.SetParent(obj.transform,false);gear.GetComponent<RectTransform>().sizeDelta=new Vector2(48,48);gear.GetComponent<WristGearGraphic>().color=Color.white;}
            else {var label=RerunPanelChrome.Label(obj.transform,UiLocalization.Text("Menu"),new Rect(-39,-26,78,52),theme,18);label.alignment=TextAnchor.MiddleCenter;}
            if(wrist)WristOverlay.Apply(obj.transform);
            var workspaceFill=RerunPanelChrome.Surface(obj.transform,"Workspace toggle",WorkspaceButtonRect,theme.panel,45);
            var workspaceIcon=RerunPanelChrome.Icon(obj.transform,PanelIcon.Spatial,new Rect(86,-24,48,48),theme.text);
            workspaceFill.gameObject.SetActive(false);workspaceIcon.gameObject.SetActive(false);if(wrist)WristOverlay.Apply(workspaceFill.transform);
            canvas.enabled=false;return new Surface{Root=obj.transform,Canvas=canvas,Fill=fill,WorkspaceFill=workspaceFill,WorkspaceIcon=workspaceIcon,Reveal=PanelReveal.Ensure(obj)};
        }
        void PlaceHud()
        {
            if(head==null||hud==null)return;
            // Inset into the visible central eye region: the emulator crops the outer XR viewport.
            const float depth=.4f;var position=head.ViewportToWorldPoint(new Vector3(.28f,.72f,depth));
            hud.Position=position;hud.Rotation=head.transform.rotation;hud.Root.SetPositionAndRotation(position,head.transform.rotation);hud.Visible=ScreenHud||trackingUnavailable;hud.Canvas.enabled=hud.Visible||hud.Reveal.Progress>0;
            // Keep the public component pose aligned with the HUD for external input helpers.
            if(ScreenHud){transform.SetPositionAndRotation(position,head.transform.rotation);hud.Root.localPosition=Vector3.zero;hud.Root.localRotation=Quaternion.identity;}
        }
        void LateUpdate(){foreach(var surface in surfaces){if(surface==null)continue;bool workspace=workspaceAvailable?.Invoke()==true;surface.WorkspaceFill.gameObject.SetActive(workspace);surface.WorkspaceIcon.gameObject.SetActive(workspace);surface.WorkspaceIcon.color=workspaceShown?.Invoke()==true?theme.selection:theme.text;surface.Root.SetPositionAndRotation(surface.Position,surface.Rotation);surface.Root.localScale=Vector3.one*(surface==hud ? .001f : .024f/90);surface.Reveal.SetVisible(surface.Visible);surface.Reveal.Apply(surface==hud?60:90,Time.unscaledDeltaTime);if(surface!=hud){surface.Root.SetPositionAndRotation(surface.Position,surface.Rotation);surface.Root.localScale=Vector3.one*(.024f/90*PanelReveal.Ease(surface.Reveal.Progress));}surface.Canvas.enabled=surface.Visible||surface.Reveal.Progress>0;}}
        void Update()
        {
            if(head==null||theme==null)return;PlaceHud();
            SubsystemManager.GetSubsystems(hands);var subsystem=hands.Find(item=>item.running);trackingUnavailable=subsystem==null||!subsystem.leftHand.isTracked&&!subsystem.rightHand.isTracked;PlaceHud();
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
            var alongHand=origin!=null?origin.TransformDirection(palm.rotation*Vector3.forward):palm.rotation*Vector3.forward;
            if(hand.GetJoint(XRHandJointID.MiddleProximal).TryGetPose(out var middle))
            {
                var middlePosition=origin!=null?origin.TransformPoint(middle.position):middle.position;
                if((middlePosition-wristPosition).sqrMagnitude>0.000001f)alongHand=(middlePosition-wristPosition).normalized;
            }
            var position=wristPosition+normal.normalized*.025f;
            bool facing=Vector3.Dot(normal.normalized,(head.transform.position-position).normalized)>theme.wristFacingThreshold;
            surface.Visible=surface.Gate.Update(facing,true,Time.realtimeSinceStartupAsDouble,theme.wristOpenDelay,theme.wristCloseDelay);
            var up=origin!=null?origin.TransformDirection(palm.rotation*Vector3.forward):palm.rotation*Vector3.forward;
            position=surface.Filter.Filter(position,Time.realtimeSinceStartupAsDouble,theme.handFilterMinCutoff,theme.handFilterBeta,theme.handFilterDerivativeCutoff);
            surface.Position=position;surface.Rotation=Quaternion.LookRotation(-normal,up);surface.Canvas.enabled=surface.Visible||surface.Reveal.Progress>0;
        }
        void Activate(){NarratorCoordinator.Active?.UserInteraction();if(expanded?.Invoke()==true)closeMenu?.Invoke();else openMenu?.Invoke();}
        bool Hit(Surface surface,Ray ray,out float distance)
        {
            distance=0;return surface!=null&&surface.Visible&&surface.Reveal.Interactive&&new Plane(surface.Root.forward,surface.Root.position).Raycast(ray,out distance)&&distance>=0&&distance<=3&&Contains(surface,(Vector2)surface.Root.InverseTransformPoint(ray.GetPoint(distance)));
        }
        bool Contains(Surface surface,Vector2 local)=>(surface==hud?ButtonRect:new Rect(-45,-45,90,90)).Contains(local)||workspaceAvailable?.Invoke()==true&&WorkspaceButtonRect.Contains(local);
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
                if(d<=.012f&&d<distance&&Contains(surface,(Vector2)surface.Root.InverseTransformPoint(point))){distance=d;ray=new Ray(point-surface.Root.forward*.1f,surface.Root.forward);}
            }
            return !float.IsPositiveInfinity(distance);
        }
        public bool Pointer(Ray ray,bool pressed,bool held)
        {
            bool hit=RaycastDistance(ray,out _);foreach(var surface in surfaces)if(surface!=null)surface.Fill.color=Hit(surface,ray,out _)?theme.hover:theme.panel;
            if(pressed&&hit){Captured=held;bool toggle=false;foreach(var surface in surfaces)if(Hit(surface,ray,out var d)&&workspaceAvailable?.Invoke()==true&&WorkspaceButtonRect.Contains((Vector2)surface.Root.InverseTransformPoint(ray.GetPoint(d)))){toggle=true;break;}if(toggle)toggleWorkspace?.Invoke();else Activate();}if(!held)Captured=false;return hit;
        }
        public void Release(){Captured=false;foreach(var surface in surfaces)if(surface!=null)surface.Fill.color=theme.panel;}
        void OnDisable(){Application.onBeforeRender-=PlaceHud;Release();foreach(var surface in surfaces)if(surface!=null){surface.Visible=false;surface.Canvas.enabled=false;surface.Gate.Reset();}}
    }
}
