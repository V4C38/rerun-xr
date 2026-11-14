using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.Hands;
namespace RerunXR.Presentation
{
    /// <summary>Filtered near/ray grabs, midpoint scale/yaw, and immediate release on tracking loss.</summary>
    public sealed partial class WorkspaceManipulator : MonoBehaviour
    {
        public WorkspacePresenter presenter;
        public MotionSystem motion;
        public Camera view;
        public MapBaseRenderer mapBase;
        public WristTogglePresentation wrist;
        public bool dominantRight=true;
        public string GestureHint=>two&&!scaleUnlocked&&pairStart.magnitude<=.05f?UiLocalization.Text("Spread hands to scale"):null;
        public bool Hovered {get;private set;}
        public bool Scaling=>two;
        public bool Grabbed=>motion!=null && motion.manipulating;
        public event Action Released,GrabStarted,ScaleStarted;
        readonly List<XRHandSubsystem> hands=new List<XRHandSubsystem>();
        readonly OneEuroVector3 leftFilter=new OneEuroVector3(),rightFilter=new OneEuroVector3();
        bool wasToggle,one,two,activeLeft,activeRight,leftPinched,rightPinched,hasBounds;
        bool sourceInitialized,handSourceL,handSourceR,blockedL,blockedR;
        Vector3 anchor,rootStart,pairStart,centerStart,handStart;
        bool rimGrab,gazeTarget,gazeRim;Vector3 gazePoint,rimHandOffset;float layoutYawStart;
        public float? TrueSizeScale;
        readonly RerunXR.Client.ScaleDetent trueSizeDetent=new RerunXR.Client.ScaleDetent();bool detentReady;
        float crossedGate;float lastPairAngle,rotationVelocity,filteredRotation;bool scaleUnlocked;float scaleStart,yawStart,minScale=-1,maxScale=-1;
        Bounds grabBounds;
        PanelGrabAnchor grabbedPanel;
        bool panelLeft;
        public void SetGrabBounds(Bounds bounds){grabBounds=bounds;hasBounds=true;}
        void Awake(){if(GetComponent<ManipulationHint>()==null)gameObject.AddComponent<ManipulationHint>();}
        public void SetScaleLimits(float minimum,float maximum){minScale=Mathf.Max(.000001f,minimum);maxScale=Mathf.Max(minScale,maximum);}
        public void SetDominantHand(bool right){dominantRight=right;}
        void OnEnable(){Application.onBeforeRender+=BeforeRender;}
        void OnDisable(){Application.onBeforeRender-=BeforeRender;Release();}
        void Update(){Poll(true);}
        [BeforeRenderOrder(-100)]
        void BeforeRender(){Poll(false);}
        bool Captured=>presenter!=null && ((presenter.GetComponent<WorkspaceOverview>()?.Captured??false) || (presenter.GetComponent<TimelinePointerInput>()?.PanelDragActive??false) || (presenter.ConnectionWizard?.Captured??false) || (presenter.NavigationMenu?.Captured??false) || (presenter.Timeline?.Captured??false) || (presenter.WorkspacePanels?.Captured??false) || (presenter.images?.Captured??false) || (presenter.depthPanels?.Captured??false) || (presenter.videos?.Captured??false) || (presenter.RecordedCanvases?.Captured??false) || (presenter.Go2Navigation?.Captured??false) || (presenter.Teleop?.Captured??false) || (presenter.LinkPanel?.Captured??false) || (presenter.SelectionPanel?.Captured??false) || presenter.PlotPanels.Any(p=>p.Captured) || presenter.TextPanels.Any(p=>p.Captured) || presenter.AudioPanels.Any(p=>p.Captured) || presenter.TablePanels.Any(p=>p.Captured) || presenter.TensorPanels.Any(p=>p.Captured) || presenter.GraphPanels.Any(p=>p.Captured) || presenter.GeoPanels.Any(p=>p.Captured) || presenter.StatePanels.Any(p=>p.Captured) || presenter.BarPanels.Any(p=>p.Captured));
        public void SetGazeTarget(Ray ray,bool valid)
        {
            gazeTarget=presenter?.Onboarding?.AllowsWorkspace!=false&&valid&&WorkspaceRaycast(ray,out _);gazeRim=false;mapBase?.PointerHover(gazeTarget?ray:default);
            if(gazeTarget){WorkspaceRaycast(ray,out var hit);gazePoint=ray.GetPoint(hit);gazeRim=mapBase!=null&&mapBase.IsRim(gazePoint);}
        }
        public bool HandGrabCandidate(Vector3 point)=>one||(presenter?.Go2DemoEnabled==true?(gazeTarget&&gazeRim||DirectWorkspaceCandidate(point)&&mapBase!=null&&mapBase.IsRim(point)):gazeTarget||DirectWorkspaceCandidate(point));
        void Poll(bool actions)
        {
            if(presenter==null || motion==null || view==null || motion.theme==null)return;
            if(presenter.Onboarding?.AllowsWorkspace==false||motion.MenuSuspended||motion.MenuVisibility<.999f){Release();Hovered=false;mapBase?.SetInteraction(false,false);return;}
            if(PollPointerGrab(actions))return;
            var left=InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);var right=InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            var toggle=false; // Menu affordance owns the controller primary action.
            left.TryGetFeatureValue(CommonUsages.gripButton,out var gripL);right.TryGetFeatureValue(CommonUsages.gripButton,out var gripR);
            var trackedL=left.TryGetFeatureValue(CommonUsages.isTracked,out var tl) && tl && left.TryGetFeatureValue(CommonUsages.devicePosition,out var l);
            var trackedR=right.TryGetFeatureValue(CommonUsages.isTracked,out var tr) && tr && right.TryGetFeatureValue(CommonUsages.devicePosition,out var r);
            // Explicit initialization keeps controller-less/editor paths definite.
            l=trackedL?DevicePosition(left):Vector3.zero;r=trackedR?DevicePosition(right):Vector3.zero;
            left.TryGetFeatureValue(CommonUsages.deviceRotation,out var ql);right.TryGetFeatureValue(CommonUsages.deviceRotation,out var qr);
            // Panel grabs must use the same OpenXR aim pose as the visible pointer.
            // Grip positions remain separate for workspace translation and scaling.
            var rayL=ControllerRay(left,l,ql);var rayR=ControllerRay(right,r,qr);
            if(actions && right.TryGetFeatureValue(CommonUsages.primary2DAxis,out var stick) && Mathf.Abs(stick.x)>.7f){if(presenter.Onboarding?.Running!=true)presenter.AssistantNarrator?.UserInteraction();presenter.Scrub(stick.x>0?1:-1);}
            SubsystemManager.GetSubsystems(hands);var subsystem=hands.Find(h=>h.running);
            var fromHandL=false;var fromHandR=false;
            if(subsystem!=null)
            {
                if(Hand(subsystem.leftHand,ref leftPinched,out var p,out var handRay)){l=p;trackedL=true;gripL=leftPinched;rayL=handRay;fromHandL=true;}
                else if(!trackedL)leftPinched=false;
                if(Hand(subsystem.rightHand,ref rightPinched,out p,out handRay)){r=p;trackedR=true;gripR=rightPinched;rayR=handRay;fromHandR=true;}
                else if(!trackedR)rightPinched=false;
            }
            if(sourceInitialized)
            {
                var lostL=handSourceL!=fromHandL || !trackedL;var lostR=handSourceR!=fromHandR || !trackedR;
                if((activeLeft || (grabbedPanel!=null && panelLeft)) && lostL){blockedL=true;Release();}
                if((activeRight || (grabbedPanel!=null && !panelLeft)) && lostR){blockedR=true;Release();}
            }
            sourceInitialized=true;handSourceL=fromHandL;handSourceR=fromHandR;
            if(trackedL && !gripL)blockedL=false;if(trackedR && !gripR)blockedR=false;
            gripL&=!blockedL;gripR&=!blockedR;
            if(wrist!=null)wrist.enabled=false; // Either-palm menu affordance supersedes the old viewport wrist button.
            if(actions){if(toggle && !wasToggle)presenter.Toggle();wasToggle=toggle;}
            var theme=motion.theme;var now=Time.realtimeSinceStartupAsDouble;
            var rawL=ToWorld(l);var rawR=ToWorld(r);
            if(trackedL)l=leftFilter.Filter(ToWorld(l),now,theme.handFilterMinCutoff,theme.handFilterBeta,theme.handFilterDerivativeCutoff);else leftFilter.Reset();
            if(trackedR)r=rightFilter.Filter(ToWorld(r),now,theme.handFilterMinCutoff,theme.handFilterBeta,theme.handFilterDerivativeCutoff);else rightFilter.Reset();
            // Filter hand pinch origins, but do not displace controller aim rays by
            // the grip filter: that would separate title hits from the visible ray.
            if(trackedL&&fromHandL)rayL.origin+=l-rawL;if(trackedR&&fromHandR)rayR.origin+=r-rawR;
            if(grabbedPanel!=null)
            {
                if(Captured || !motion.requested || !(panelLeft?trackedL&&gripL:trackedR&&gripR)){grabbedPanel.EndGrab();grabbedPanel=null;motion.manipulating=false;}
                else {grabbedPanel.UpdateGrab(panelLeft?rayL:rayR);mapBase?.SetInteraction(false,false);return;}
            }
            if(!one && motion.ContentReady && motion.requested && !Captured)
            {
                PanelGrabAnchor panel=null;float distance=0;bool useLeft=false;
                if(trackedL && !fromHandL && gripL && PanelMotion.TryTitleHit(rayL,out panel,out distance))useLeft=true;
                else if(trackedR && !fromHandR && gripR)PanelMotion.TryTitleHit(rayR,out panel,out distance);
                if(panel!=null){if(presenter.Onboarding?.Running!=true)presenter.AssistantNarrator?.UserInteraction();Release();grabbedPanel=panel;panelLeft=useLeft;panel.BeginGrab(useLeft?rayL:rayR,distance);mapBase?.SetInteraction(false,false);return;}
            }
            var hitL=trackedL && (fromHandL?HandGrabCandidate(l):!UiBlocks(rayL)&&(Near(l)||RayHit(rayL)));var hitR=trackedR && (fromHandR?HandGrabCandidate(r):!UiBlocks(rayR)&&(Near(r)||RayHit(rayR)));
            Hovered=motion.requested && !Captured && (hitL||hitR);
            mapBase?.HoverHands(l,trackedL,r,trackedR);
            gripL&=trackedL && (activeLeft||hitL);gripR&=trackedR && (activeRight||hitR);
            if(!presenter.Ready || !motion.ContentReady || !motion.requested || Captured || (!gripL && !gripR)) {Release();mapBase?.SetInteraction(Hovered,false);return;}
            var near=gripL&&Near(l)||gripR&&Near(r);ApplyTrackedHands(l,gripL,r,gripR,!near&&gazeTarget?(bool?)gazeRim:null,!near&&gazeTarget?(Vector3?)gazePoint:null);
        }
        public void ApplyTrackedHands(Vector3 l,bool gripL,Vector3 r,bool gripR,bool? selectedRim=null,Vector3? selectedPoint=null)
        {
            if(presenter?.Onboarding?.AllowsWorkspace==false){Release();return;}
            if(motion==null||!gripL&&!gripR){Release();return;}var theme=motion.theme;
            var both=gripL && gripR;var center=both?(l+r)*.5f:gripL?l:r;
            if(!one){if(presenter?.Onboarding?.Running!=true)presenter?.AssistantNarrator?.UserInteraction();GrabStarted?.Invoke();}if(both&&!two)ScaleStarted?.Invoke();
            if(!one || two!=both || activeLeft!=gripL || activeRight!=gripR){if(mapBase!=null)mapBase.ScaleGatePreview=0;scaleUnlocked=false;detentReady=false;lastPairAngle=rotationVelocity=filteredRotation=0;anchor=center;rootStart=motion.targetPosition;pairStart=r-l;scaleStart=motion.targetScale;yawStart=motion.targetYaw;layoutYawStart=motion.LayoutYaw;if(!one){rimGrab=false;rimHandOffset=(selectedPoint??center)-center;}centerStart=mapBase!=null?mapBase.Center:rootStart;handStart=center;}
            motion.targetPosition=rootStart+center-anchor;
            if(both && pairStart.magnitude>.005f)
            {
                var minimum=minScale>0?minScale:Mathf.Min(theme.grabMinScale,scaleStart*.2f);var maximum=maxScale>0?maxScale:theme.grabMaxScale;
                var reference=motion.PanelAnchorReferenceScale>0?motion.PanelAnchorReferenceScale:scaleStart;
                var circleStart=(scaleStart/reference+1)*.5f;
                float separation=Vector3.Distance(l,r),change=separation-pairStart.magnitude;if(!scaleUnlocked&&Mathf.Abs(change)>=.05f){scaleUnlocked=true;crossedGate=pairStart.magnitude+Mathf.Sign(change)*.05f;}if(mapBase!=null)mapBase.ScaleGatePreview=scaleUnlocked?0:.08f*Mathf.Sign(change)*Mathf.SmoothStep(0,1,Mathf.Abs(change)/.04f);
                float scaleSeparation=separation;
                if(scaleUnlocked&&TrueSizeScale.HasValue){
                    float Integral(float value)=>value<=1?value:1+2f/3*(Mathf.Pow(value,1.5f)-1);
                    float boundary=crossedGate+pairStart.magnitude/(2*circleStart)*(Integral(TrueSizeScale.Value/reference)-Integral(scaleStart/reference));
                    if(!detentReady){trueSizeDetent.Reset(crossedGate,boundary);detentReady=true;}
                    scaleSeparation=trueSizeDetent.Apply(separation,boundary,pairStart.magnitude*.02f);
                    if(mapBase!=null&&trueSizeDetent.Holding)mapBase.ScaleGatePreview=.08f;
                }
                motion.targetScale=scaleUnlocked?SoftLimit(reference*ScaleCurve(scaleStart/reference,2*circleStart*((scaleSeparation-crossedGate)/pairStart.magnitude)),minimum,maximum,theme.grabResistance):scaleStart;
                var yaw=Vector3.SignedAngle(Vector3.ProjectOnPlane(pairStart,Vector3.up),Vector3.ProjectOnPlane(r-l,Vector3.up),Vector3.up);
                float dt=Mathf.Max(.0001f,Time.unscaledDeltaTime),step=Mathf.DeltaAngle(lastPairAngle,yaw);lastPairAngle=yaw;rotationVelocity=Mathf.Lerp(rotationVelocity,step/dt,1-Mathf.Exp(-dt/.09f));filteredRotation+=step*Mathf.Lerp(.25f,1,Mathf.SmoothStep(0,1,(Mathf.Abs(rotationVelocity)-5)/40));yaw=filteredRotation;
                motion.targetYaw=yawStart+yaw;if(rimGrab)motion.LayoutYaw=layoutYawStart+yaw;
                var ratio=motion.targetScale/Mathf.Max(.000001f,scaleStart);motion.targetPosition=centerStart+(center-anchor)+Quaternion.Euler(0,yaw,0)*(rootStart-centerStart)*ratio;
            }
            else if(rimGrab){var angle=Vector3.SignedAngle(Vector3.ProjectOnPlane(handStart+rimHandOffset-centerStart,Vector3.up),Vector3.ProjectOnPlane(center+rimHandOffset-centerStart,Vector3.up),Vector3.up);motion.targetYaw=yawStart+angle;motion.LayoutYaw=layoutYawStart+angle;motion.targetPosition=centerStart+Quaternion.Euler(0,angle,0)*(rootStart-centerStart);}
            one=true;two=both;activeLeft=gripL;activeRight=gripR;motion.manipulating=true;mapBase?.SetInteraction(Hovered,true);
        }
        internal Ray ControllerRay(InputDevice device,Vector3 gripPosition,Quaternion gripRotation)
        {
            TimelinePointerInput.ReadAimPose(device,ref gripPosition,ref gripRotation);
            return new Ray(ToWorld(gripPosition),Direction(gripRotation*Vector3.forward));
        }
        public static float ScaleCurve(float start,float delta){float integrated=start<=1?start:1+2f/3*(Mathf.Pow(start,1.5f)-1);float target=integrated+delta;return target<=1?Mathf.Max(.01f,target):Mathf.Pow(1+1.5f*(target-1),2f/3);}
        public static float SoftLimit(float value,float min,float max,float resistance)
        {
            return (float)RerunXR.Client.GrabMath.SoftLimit(value,min,max,resistance);
        }
        public void Release()
        {
            if(mapBase!=null)mapBase.ScaleGatePreview=0;
            if(motion==null)return;
            EndPointerWorkspaceGrab();
            if(grabbedPanel!=null){grabbedPanel.EndGrab();grabbedPanel=null;}
            var grabbed=one;
            if(grabbed)
            {
                var minimum=minScale>0?minScale:Mathf.Min(motion.theme.grabMinScale,scaleStart*.2f);var maximum=maxScale>0?maxScale:motion.theme.grabMaxScale;
                motion.targetScale=Mathf.Clamp(motion.targetScale,minimum,maximum);
            }
            one=two=activeLeft=activeRight=motion.manipulating=false;
            if(grabbed)Released?.Invoke();
        }
        bool UiBlocks(Ray ray)
        {
            var router=presenter.GetComponent<TimelinePointerInput>();
            return router!=null&&WorkspaceRaycast(ray,out var hit)&&router.NearestUiDistance(ray)<hit;
        }
        public bool DirectWorkspaceCandidate(Vector3 p)=>presenter!=null&&presenter.Ready&&motion!=null&&motion.requested&&Near(p);
        bool Near(Vector3 p)=>mapBase!=null&&mapBase.Contains(p,.03f);
        bool RayHit(Ray ray)=>mapBase!=null&&mapBase.Raycast(ray,out var distance)&&distance<=motion.theme.grabRayDistance;
        bool Hand(XRHand hand,ref bool pinched,out Vector3 p,out Ray ray)
        {
            p=default;ray=default;
            if(!hand.isTracked || !hand.GetJoint(XRHandJointID.IndexTip).TryGetPose(out var index) || !hand.GetJoint(XRHandJointID.ThumbTip).TryGetPose(out var thumb))return false;
            p=(index.position+thumb.position)*.5f;var router=presenter.GetComponent<TimelinePointerInput>();pinched=router!=null?router.IsPinching(hand,pinched):Vector3.Distance(index.position,thumb.position)<(pinched?.04f:.028f);
            var direction=view.transform.forward;ray=new Ray(ToWorld(index.position),direction);return true;
        }
        static Vector3 DevicePosition(InputDevice device){device.TryGetFeatureValue(CommonUsages.devicePosition,out var p);return p;}
        Vector3 ToWorld(Vector3 p)=>view.transform.parent!=null?view.transform.parent.TransformPoint(p):p;
        Vector3 Direction(Vector3 p)=>view.transform.parent!=null?view.transform.parent.TransformDirection(p):p;
    }
}
