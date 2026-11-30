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
        public bool HandCaptured(bool left)=>one&&(left?activeLeft:activeRight);
        bool handCaptureUsesEye,handContentFull3D,handLaser;
        Vector3 laserGestureOrigin,laserGestureAccepted,laserRawBase,laserRawCurrent;double laserGestureTime;
        public bool EyeGestureCaptured => one && handCaptureUsesEye;
        public event Action Released,GrabStarted,ScaleStarted;
        readonly List<XRHandSubsystem> hands=new List<XRHandSubsystem>();
        readonly OneEuroVector3 leftFilter=new OneEuroVector3(),rightFilter=new OneEuroVector3();
        bool wasToggle,one,two,activeLeft,activeRight,leftPinched,rightPinched;
        bool sourceInitialized,handSourceL,handSourceR,blockedL,blockedR;
        bool modeInitialized;
        InteractionMode previousMode;
        Vector3 anchor,rootStart,pairStart,grabRelative,grabWorld,lastGrabWorld,platformGrabRelative;
        bool previousHeldLeft,previousHeldRight,freshLeft,freshRight,scaleSoundPlayed;
        bool gazeTarget,gazeRim;Vector3 gazePoint;
        WorkspaceGrabRegion leftRegion,rightRegion,capturedRegion;
        Vector3 contentOffsetStart;float contentYawStart,platformYawStart,radiusStart,grabRadiusStart;
        bool primaryLeft,rejectedHeldLeft,rejectedHeldRight;object capturedSession;long capturedGeneration,capturedRequest;
        public WorkspaceGrabRegion CapturedRegion=>capturedRegion;
        public float ContentScale=>motion?.SpatialPresentation?.Initialized==true?motion.SpatialPresentation.ContentScale:motion!=null?motion.targetScale:1;
        bool CaptureCurrent=>presenter==null||ReferenceEquals(capturedSession,presenter.Session)&&capturedGeneration==(presenter.Session?.SourceGeneration??-1)&&capturedRequest==presenter.SourcePresentationRequest;
        WorkspaceSpatialPresentation Spatial{get{var value=motion.EnsureSpatialPresentation();if(!value.Initialized){var c=mapBase!=null?mapBase.Center:motion.targetPosition;float size=Finite(motion.targetScale)&&motion.targetScale>0?motion.targetScale:1;value.Initialize(c,motion.targetYaw,mapBase!=null?mapBase.WorldRadius:.3f,Quaternion.Inverse(Quaternion.Euler(0,motion.targetYaw,0))*(c-motion.targetPosition)/size,size);}return value;}}
        WorkspaceGrabRegion RegionAt(Vector3 point,bool? selected)=>selected.HasValue?(selected.Value?WorkspaceGrabRegion.Edge:WorkspaceGrabRegion.Center):mapBase!=null&&mapBase.IsRim(point)?WorkspaceGrabRegion.Edge:WorkspaceGrabRegion.Center;
        public float? TrueSizeScale;
        float crossedGate;float lastPairAngle,rotationVelocity,filteredRotation;bool scaleUnlocked;float scaleStart;
        PanelGrabAnchor grabbedPanel;
        bool panelLeft;
        void Awake(){if(GetComponent<ManipulationHint>()==null)gameObject.AddComponent<ManipulationHint>();}
        // Kept for source compatibility: data has no application scale bounds.
        public void SetScaleLimits(float minimum,float maximum){}
        public void SetDominantHand(bool right){dominantRight=right;}
        void OnEnable(){Application.onBeforeRender+=BeforeRender;}
        void OnDisable(){Application.onBeforeRender-=BeforeRender;Release();}
        void Update(){Poll(true);}
        [BeforeRenderOrder(-100)]
        void BeforeRender(){Poll(false);}
        bool Captured=>presenter!=null && ((presenter.GetComponent<WorkspaceOverview>()?.Captured??false) || (presenter.GetComponent<TimelinePointerInput>()?.PanelDragActive??false) || (presenter.ConnectionWizard?.Captured??false) || (presenter.NavigationMenu?.Captured??false) || (presenter.Timeline?.Captured??false) || (presenter.WorkspacePanels?.Captured??false) || (presenter.images?.Captured??false) || (presenter.depthPanels?.Captured??false) || (presenter.videos?.Captured??false) || (presenter.RecordedCanvases?.Captured??false) || (presenter.Teleop?.Captured??false) || (presenter.LinkPanel?.Captured??false) || (presenter.SelectionPanel?.Captured??false) || presenter.PlotPanels.Any(p=>p.Captured) || presenter.TextPanels.Any(p=>p.Captured) || presenter.AudioPanels.Any(p=>p.Captured) || presenter.TablePanels.Any(p=>p.Captured) || presenter.TensorPanels.Any(p=>p.Captured) || presenter.GraphPanels.Any(p=>p.Captured) || presenter.GeoPanels.Any(p=>p.Captured) || presenter.StatePanels.Any(p=>p.Captured) || presenter.BarPanels.Any(p=>p.Captured));
        public void SetGazeTarget(Ray ray,bool valid)
        {
            gazeTarget=presenter?.Onboarding?.AllowsWorkspace!=false&&valid&&WorkspaceRaycast(ray,out _);gazeRim=false;mapBase?.PointerHover(gazeTarget?ray:default);
            if(gazeTarget){WorkspaceRaycast(ray,out var hit);gazePoint=ray.GetPoint(hit);gazeRim=mapBase!=null&&mapBase.IsRim(gazePoint);}
        }
        public bool HandGrabCandidate(Vector3 point)=>one||DirectWorkspaceCandidate(point);
        void Poll(bool actions)
        {
            if(presenter==null || motion==null || view==null || motion.theme==null)return;
            if(one&&!CaptureCurrent){InvalidateSourceCapture();Hovered=false;mapBase?.SetInteraction(false,false);return;}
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
            var mode = InteractionModeSettings.Mode;
            bool eyeOnly = mode == InteractionMode.EyePinchOnly;
            if (modeInitialized && previousMode != mode)
            {
                blockedL |= trackedL && gripL;
                blockedR |= trackedR && gripR;
                InvalidateSourceCapture();
            }
            modeInitialized = true;
            previousMode = mode;
            if(sourceInitialized)
            {
                var lostL=handSourceL!=fromHandL || !trackedL;var lostR=handSourceR!=fromHandR || !trackedR;
                if((activeLeft || (grabbedPanel!=null && panelLeft)) && lostL){blockedL=true;Release();}
                if((activeRight || (grabbedPanel!=null && !panelLeft)) && lostR){blockedR=true;Release();}
            }
            sourceInitialized=true;handSourceL=fromHandL;handSourceR=fromHandR;
            if(trackedL && !gripL)blockedL=false;if(trackedR && !gripR)blockedR=false;
            gripL&=!blockedL;gripR&=!blockedR;
            ObserveGripRelease(trackedL,gripL,trackedR,gripR);gripL&=!rejectedHeldLeft;gripR&=!rejectedHeldRight;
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
            if(!eyeOnly && !one && motion.ContentReady && motion.requested && !Captured)
            {
                PanelGrabAnchor panel=null;float distance=0;bool useLeft=false;
                if(trackedL && !fromHandL && gripL && PanelMotion.TryTitleHit(rayL,out panel,out distance))useLeft=true;
                else if(trackedR && !fromHandR && gripR)PanelMotion.TryTitleHit(rayR,out panel,out distance);
                if(panel!=null){if(presenter.Onboarding?.Running!=true)presenter.AssistantNarrator?.UserInteraction();Release();grabbedPanel=panel;panelLeft=useLeft;panel.BeginGrab(useLeft?rayL:rayR,distance);mapBase?.SetInteraction(false,false);return;}
            }
            var router=presenter.GetComponent<TimelinePointerInput>();
            bool blockedUiL=!eyeOnly&&(router?.WorkspaceHandInputBlocked(rayL,fromHandL)==true||UiBlocks(rayL));
            bool blockedUiR=!eyeOnly&&(router?.WorkspaceHandInputBlocked(rayR,fromHandR)==true||UiBlocks(rayR));
            var hitL=trackedL&&!blockedUiL&&(eyeOnly?one:fromHandL?HandGrabCandidate(l):Near(l));
            var hitR=trackedR&&!blockedUiR&&(eyeOnly?one:fromHandR?HandGrabCandidate(r):Near(r));
            Hovered=motion.requested&&!Captured&&(hitL||hitR);mapBase?.HoverHands(l,trackedL&&!eyeOnly,r,trackedR&&!eyeOnly);
            gripL&=trackedL&&(activeLeft||!blockedUiL&&(hitL||one&&freshLeft));
            gripR&=trackedR&&(activeRight||!blockedUiR&&(hitR||one&&freshRight));
            if(!presenter.Ready || !motion.ContentReady || !motion.requested || Captured || (!gripL && !gripR)) {Release();mapBase?.SetInteraction(Hovered,false);return;}
            var near=!eyeOnly&&(gripL&&Near(l)||gripR&&Near(r));ApplyAcceptedHands(l,gripL,r,gripR,!near&&gazeTarget?(bool?)gazeRim:null,!near&&gazeTarget?(Vector3?)gazePoint:null,!near&&gazeTarget);
        }
        void ObserveGripRelease(bool trackedL,bool heldL,bool trackedR,bool heldR)
        {
            freshLeft=trackedL&&heldL&&!previousHeldLeft;freshRight=trackedR&&heldR&&!previousHeldRight;
            previousHeldLeft=trackedL&&heldL;previousHeldRight=trackedR&&heldR;
            if(trackedL&&!heldL)rejectedHeldLeft=false;
            if(trackedR&&!heldR)rejectedHeldRight=false;
        }
        public void ApplyTrackedHands(Vector3 l,bool gripL,Vector3 r,bool gripR,bool? selectedRim=null,Vector3? selectedPoint=null)
        {
            ObserveGripRelease(true,gripL,true,gripR);
            ApplyAcceptedHands(l,gripL&&!rejectedHeldLeft,r,gripR&&!rejectedHeldRight,selectedRim,selectedPoint);
        }
        void ApplyAcceptedHands(Vector3 l,bool gripL,Vector3 r,bool gripR,bool? selectedRim=null,Vector3? selectedPoint=null,bool eyeCapture=false)
        {
            if(!Finite(l)||!Finite(r))return;
            if(one&&!CaptureCurrent){InvalidateSourceCapture();return;}
            if(presenter?.Onboarding?.AllowsWorkspace==false){Release();return;}
            if(motion==null||!gripL&&!gripR){Release();return;}
            if(presenter!=null&&(!presenter.Ready||!motion.ContentReady||!motion.requested||motion.MenuSuspended)){Release();return;}
            // Only a new press may join; a held, previously unadmitted hand cannot enter.
            if(one){if(gripL&&!activeLeft&&!freshLeft)gripL=false;if(gripR&&!activeRight&&!freshRight)gripR=false;}
            if(!gripL&&!gripR){Release();return;}
            if(one&&two&&gripL!=gripR)primaryLeft=gripL;
            else if(one&&!two&&(primaryLeft?!gripL:!gripR))Release();
            var spatial=Spatial;bool starting=!one;
            if(gripL&&!activeLeft)leftRegion=RegionAt(selectedPoint??l,selectedRim);
            if(gripR&&!activeRight)rightRegion=RegionAt(selectedPoint??r,selectedRim);
            if(starting){handCaptureUsesEye=eyeCapture;primaryLeft=gripL;capturedRegion=primaryLeft?leftRegion:rightRegion;capturedSession=presenter?.Session;capturedGeneration=presenter?.Session?.SourceGeneration??-1;capturedRequest=presenter?.SourcePresentationRequest??-1;}
            if(starting){handContentFull3D=capturedRegion==WorkspaceGrabRegion.Center;handLaser=false;spatial.AcquirePresentedPose(handContentFull3D);motion.AcquirePresentedWorkspacePose();}
            bool both=gripL&&gripR;
            var center=primaryLeft?l:r;
            if(starting||two!=both||activeLeft!=gripL||activeRight!=gripR){
                spatial.SetPreview(capturedRegion,0);if(mapBase!=null)mapBase.ScaleGatePreview=0;
                scaleUnlocked=false;lastPairAngle=rotationVelocity=filteredRotation=0;
                anchor=center;if(handLaser){laserRawBase=laserRawCurrent;}
                // Joining/leaving changes the hand midpoint, never the captured material point.
                grabWorld=starting?(selectedPoint??(primaryLeft?l:r)):(spatial.TryPresentedGrabPoint(out var shownGrab)?shownGrab:lastGrabWorld);
                rootStart=capturedRegion==WorkspaceGrabRegion.Edge?spatial.PresentedClip.Center:spatial.PlatformCenter;contentOffsetStart=spatial.ContentOffset;
                platformYawStart=capturedRegion==WorkspaceGrabRegion.Edge?spatial.PresentedPlatformYaw:spatial.PlatformYaw;
                var platformRotation=Quaternion.Euler(0,platformYawStart,0);
                contentYawStart=spatial.PresentedContentYaw;
                if(!spatial.TryCaptureContentGrab(grabWorld,out grabRelative,out scaleStart))return;
                platformGrabRelative=Quaternion.Inverse(platformRotation)*Vector3.ProjectOnPlane(grabWorld-rootStart,Vector3.up);
                pairStart=r-l;radiusStart=capturedRegion==WorkspaceGrabRegion.Edge?spatial.PresentedClip.Radius/spatial.DefaultRadius:spatial.RadiusMultiplier;grabRadiusStart=spatial.DefaultRadius*radiusStart;
                lastGrabWorld=grabWorld;
            }
            var previousLaserAnchor=laserGestureAccepted;var previousLaserRaw=laserRawCurrent;double previousLaserTime=laserGestureTime;
            var delta=center-anchor;
            if(handLaser){
                laserRawCurrent=laserRawBase+delta;var desired=laserGestureOrigin+LaserDisplacement(laserRawCurrent);
                double now=Time.realtimeSinceStartupAsDouble;float dt=(float)System.Math.Max(0,System.Math.Min(.05,now-laserGestureTime));laserGestureTime=now;
                laserGestureAccepted=Vector3.MoveTowards(laserGestureAccepted,desired,.5f*dt);delta=laserGestureAccepted-grabWorld;
            }
            float requestedScale=scaleStart,requestedYaw=contentYawStart,requestedRadius=spatial.RadiusMultiplier;
            if(both&&pairStart.magnitude>.005f){
                float separation=Vector3.Distance(l,r),change=separation-pairStart.magnitude;
                if(!scaleUnlocked&&Mathf.Abs(change)>=.05f){scaleUnlocked=true;crossedGate=pairStart.magnitude+Mathf.Sign(change)*.05f;}
                float preview=scaleUnlocked?0:.08f*Mathf.Sign(change)*Mathf.SmoothStep(0,1,Mathf.Abs(change)/.04f);
                if(mapBase!=null)mapBase.ScaleGatePreview=preview;spatial.SetPreview(capturedRegion,preview);
                float yaw=Vector3.SignedAngle(Vector3.ProjectOnPlane(pairStart,Vector3.up),Vector3.ProjectOnPlane(r-l,Vector3.up),Vector3.up);
                float dt=Mathf.Max(.0001f,Time.unscaledDeltaTime),step=Mathf.DeltaAngle(lastPairAngle,yaw);lastPairAngle=yaw;
                rotationVelocity=Mathf.Lerp(rotationVelocity,step/dt,1-Mathf.Exp(-dt/.09f));filteredRotation+=step*Mathf.Lerp(.25f,1,Mathf.SmoothStep(0,1,(Mathf.Abs(rotationVelocity)-5)/40));
                requestedYaw=contentYawStart+filteredRotation;
                if(scaleUnlocked){
                    float travel=(separation-crossedGate)/pairStart.magnitude;
                    if(capturedRegion==WorkspaceGrabRegion.Edge)requestedRadius=radiusStart*Mathf.Max(.001f,1+travel);
                    else{
                        float actual=separation;
                        // Hand gain is relative to this gesture's presented starting size.
                        // The same separation ratio doubles 1x, 4x or 32x content.
                        requestedScale=ScaleCurve(scaleStart,((double)actual-crossedGate)/pairStart.magnitude);
                    }
                }
            }
            bool scaled=false,accepted;
            if(capturedRegion==WorkspaceGrabRegion.Center){
                var point=Quaternion.Inverse(Quaternion.Euler(0,platformYawStart,0))*(grabWorld+(handContentFull3D?delta:Vector3.ProjectOnPlane(delta,Vector3.up))-rootStart);
                bool transformed=Vector3.ProjectOnPlane(delta,Vector3.up).sqrMagnitude>.00000001f||Mathf.Abs(Mathf.DeltaAngle(contentYawStart,requestedYaw))>.0001f||requestedScale!=scaleStart;
                bool pinned=spatial.SubjectPinned&&!handContentFull3D&&!transformed;
                float before=spatial.ContentScale;
                accepted=pinned?spatial.TrySetContentState(spatial.ContentOffset,requestedYaw,requestedScale,true,true):TryAnchoredContentOffset(point,grabRelative,requestedYaw,scaleStart,requestedScale,out var offset,handContentFull3D)&&spatial.TrySetContentState(offset,requestedYaw,requestedScale,false,true);
                if(accepted&&!pinned)spatial.SetContentGrabAnchor(grabRelative,scaleStart,grabWorld+(handContentFull3D?delta:Vector3.ProjectOnPlane(delta,Vector3.up)),handContentFull3D);
                scaled=accepted&&spatial.ContentScale!=before;
            }else{
                var angle=platformYawStart+(both?filteredRotation:0);
                var radius=spatial.ConstrainRadiusMultiplier(requestedRadius);float before=spatial.RadiusMultiplier;
                accepted=WorkspaceSpatialPresentation.TryGrabPlatformCenter(grabWorld+delta,platformGrabRelative,angle,grabRadiusStart,spatial.DefaultRadius*radius,rootStart.y+delta.y,out var position)&&spatial.TrySetPlatformState(position,angle,radius,true);
                if(accepted){spatial.SetPlatformGrabAnchor(platformGrabRelative,grabRadiusStart,grabWorld+delta);scaled=spatial.RadiusMultiplier!=before;}
            }
            if(!accepted&&handLaser){laserGestureAccepted=previousLaserAnchor;laserRawCurrent=previousLaserRaw;laserGestureTime=previousLaserTime;}
            if(!accepted&&!one)return;
            if(accepted)lastGrabWorld=grabWorld+(capturedRegion==WorkspaceGrabRegion.Center&&!handContentFull3D?Vector3.ProjectOnPlane(delta,Vector3.up):delta);
            spatial.AcceptInteraction();one=true;two=both;activeLeft=gripL;activeRight=gripR;motion.manipulating=true;spatial.ApplyRequested(motion);mapBase?.SetInteraction(Hovered,true);
            if(starting){if(presenter?.Onboarding?.Running!=true)presenter?.AssistantNarrator?.UserInteraction();GrabStarted?.Invoke();}
            if(scaled)RaiseScaleStarted();
        }
        internal Ray ControllerRay(InputDevice device,Vector3 gripPosition,Quaternion gripRotation)
        {
            TimelinePointerInput.ReadAimPose(device,ref gripPosition,ref gripRotation);
            return new Ray(ToWorld(gripPosition),Direction(gripRotation*Vector3.forward));
        }
        static bool Finite(float value)=>!float.IsNaN(value)&&!float.IsInfinity(value);
        static bool Finite(Vector3 value)=>Finite(value.x)&&Finite(value.y)&&Finite(value.z);
        // Keep captured geometry in world-sized units. Dividing it by a tiny valid
        // content scale would overflow float before a perfectly valid gesture starts.
        public static bool TryAnchoredContentOffset(Vector3 point,Vector3 relative,float yaw,float initialScale,float nextScale,out Vector3 offset,bool full3D=false)=>WorkspaceSpatialPresentation.TryGrabContentOffset(point,relative,yaw,initialScale,nextScale,out offset,full3D);
        void RaiseScaleStarted(){if(!scaleSoundPlayed){scaleSoundPlayed=true;UiSound.PlayScale();}ScaleStarted?.Invoke();}
        public static float ScaleCurve(float start,double delta){return (float)(start*(1d+delta));}
        public static float SoftLimit(float value,float min,float max,float resistance)
        {
            return (float)RerunXR.Client.GrabMath.SoftLimit(value,min,max,resistance);
        }
        public void InvalidateSourceCapture()
        {
            rejectedHeldLeft|=activeLeft;rejectedHeldRight|=activeRight;
            bool pointerWasCaptured=pointerWorkspaceCaptured;
            var router=presenter!=null?presenter.GetComponent<TimelinePointerInput>():null;
            Release();
            if(router!=null&&(pointerWasCaptured||router.LastHeld))router.RequireInputRelease();
        }
        public void Release()
        {
            handCaptureUsesEye=handContentFull3D=handLaser=false;
            if(mapBase!=null)mapBase.ScaleGatePreview=0;
            if(motion==null)return;
            motion.SpatialPresentation?.SetPreview(capturedRegion,0);
            EndPointerWorkspaceGrab();
            if(grabbedPanel!=null){grabbedPanel.EndGrab();grabbedPanel=null;}
            var grabbed=one;
            one=two=activeLeft=activeRight=motion.manipulating=false;
            if(grabbed)Released?.Invoke();scaleSoundPlayed=false;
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
