using UnityEngine;
using UnityEngine.XR;

namespace RerunXR.Presentation
{
    public sealed partial class WorkspaceManipulator
    {
        bool pointerWorkspaceCaptured,pointerWorkspaceMoved,pointerWorkspaceScaled,pointerPending,pointerLaser,pointerFull3D,pointerEye;
        long pointerAdmission;float pointerDepth;Ray pointerInitialRay;Vector3 pointerAcceptedAnchor,pointerRawDelta;double pointerAnchorTime,pointerAdmissionDeadline;
        RecordingGeometryGrabResolver geometryResolver;System.Func<bool> pointerStillHeld;System.Action<RecordingGeometryGrabHit> pointerResolved;
        public bool PointerGeometryPending=>pointerPending;
        WorkspaceGrabRegion pointerRegion;Vector3 pointerContentOffset,pointerGrabRelative,pointerPlatformRelative;float pointerContentYaw,pointerGrabReferenceScale,pointerPlatformYaw,pointerRadiusStart;
        int pointerWorkspaceSource;
        bool pointerHandLeft, pointerSecondHandReady;
        Plane pointerPlane;
        Vector3 pointerPoint,pointerRoot,pointerDelta;
        public bool PointerWorkspaceCaptured=>pointerWorkspaceCaptured;
        bool WorkspacePointerAvailable=>presenter?.Onboarding?.AllowsWorkspace!=false&&presenter!=null&&presenter.Ready&&view!=null&&motion!=null&&motion.ContentReady&&motion.Interactive&&!Captured;
        public bool WorkspaceRaycast(Ray ray,out float distance)
        {
            distance=float.PositiveInfinity;if(mapBase!=null&&mapBase.RayInRimGap(ray))return false;
            if(mapBase!=null&&mapBase.Raycast(ray,out var baseHit))distance=baseHit;

            if(presenter!=null){geometryResolver=RecordingGeometryGrabResolver.Ensure(presenter);geometryResolver?.ObserveRay(ray);if(geometryResolver!=null&&geometryResolver.TryGetCurrentHit(ray,out var geometry))distance=Mathf.Min(distance,geometry.RayDistance);}
            return motion?.theme!=null&&distance<=motion.theme.grabRayDistance;
        }
        public bool BeginPointerWorkspaceGrab(Ray ray,int source,bool laser=false,bool eye=false)
        {
            if(!WorkspacePointerAvailable||!Finite(ray.origin)||!Finite(ray.direction)||Mathf.Abs(ray.direction.sqrMagnitude-1)>.01f)return false;
            float diskDistance=0;bool disk=mapBase!=null&&mapBase.Raycast(ray,out diskDistance);float distance=disk?diskDistance:0;
            bool rim=disk&&mapBase.IsRim(ray.GetPoint(distance));
            Release();geometryResolver=RecordingGeometryGrabResolver.Ensure(presenter);geometryResolver?.Cancel();
            pointerWorkspaceCaptured=pointerPending=true;pointerLaser=laser;pointerInitialRay=ray;pointerAdmissionDeadline=Time.realtimeSinceStartupAsDouble+3;
            capturedSession=presenter.Session;capturedGeneration=presenter.Session?.SourceGeneration??-1;capturedRequest=presenter.SourcePresentationRequest;
            long serial=++pointerAdmission;
            bool held()=>pointerWorkspaceCaptured&&pointerPending&&pointerAdmission==serial&&CaptureCurrent&&WorkspacePointerAvailable;
            pointerStillHeld=held;pointerResolved=hit=>{
                if(!held())return;if(hit==null&&!geometryResolver.LastResultWasMiss)return;pointerPending=false;pointerWorkspaceCaptured=false;
                if(hit!=null)BeginPointerAt(ray,source,laser,eye,hit.WorldPoint,true);
                else if(rim&&geometryResolver.LastResultWasMiss&&CaptureCurrent)BeginPointerAt(ray,source,laser,eye,ray.GetPoint(distance),false);
                else presenter.GetComponent<TimelinePointerInput>()?.RequireInputRelease();
            };
            if(geometryResolver!=null){geometryResolver.Request(ray,held,pointerResolved);return true;}
            pointerWorkspaceCaptured=pointerPending=false;return false;
        }
        bool BeginPointerAt(Ray ray,int source,bool laser,bool eye,Vector3 point,bool full3D)
        {
            if(!WorkspacePointerAvailable)return false;
            var spatial=Spatial;if(!Finite(point)||!spatial.TryCaptureContentGrab(point,out _,out _))return false;
            UiSound.Play();spatial.AcquirePresentedPose(full3D);motion.AcquirePresentedWorkspacePose();
            pointerPoint=pointerAcceptedAnchor=point;pointerInitialRay=ray;pointerRawDelta=Vector3.zero;pointerDepth=Vector3.Dot(point-ray.origin,ray.direction.normalized);pointerAnchorTime=Time.realtimeSinceStartupAsDouble;
            pointerLaser=laser;pointerFull3D=full3D;pointerEye=eye;handCaptureUsesEye=eye;pointerRegion=full3D?WorkspaceGrabRegion.Center:RegionAt(point,null);capturedRegion=pointerRegion;
            pointerRoot=spatial.PlatformCenter;pointerPlatformYaw=spatial.PlatformYaw;pointerRadiusStart=spatial.PresentedClip.Radius;
            pointerPlatformRelative=Quaternion.Inverse(Quaternion.Euler(0,pointerPlatformYaw,0))*Vector3.ProjectOnPlane(point-pointerRoot,Vector3.up);pointerContentOffset=spatial.ContentOffset;pointerContentYaw=spatial.ContentYaw;pointerDelta=Vector3.zero;
            if(!spatial.TryCaptureContentGrab(point,out pointerGrabRelative,out pointerGrabReferenceScale))return false;
            pointerWorkspaceMoved=pointerWorkspaceScaled=false;pointerWorkspaceSource=source;previousMode=InteractionModeSettings.Mode;modeInitialized=true;
            var input=presenter.GetComponent<TimelinePointerInput>();input?.BindWorkspaceCaptureRay(ray);pointerHandLeft=input!=null&&input.ActivePointerIsLeft;pointerSecondHandReady=false;
            capturedSession=presenter.Session;capturedGeneration=presenter.Session?.SourceGeneration??-1;capturedRequest=presenter.SourcePresentationRequest;
            pointerPlane=new Plane(pointerRegion==WorkspaceGrabRegion.Center?Vector3.up:view.transform.forward,point);
            if(full3D)spatial.SetContentGrabAnchor(pointerGrabRelative,pointerGrabReferenceScale,point,true);
            spatial.AcceptInteraction();pointerWorkspaceCaptured=true;pointerPending=false;motion.manipulating=true;spatial.ApplyRequested(motion);mapBase?.SetInteraction(true,true);GrabStarted?.Invoke();return true;
        }
        public static Vector3 LaserDisplacement(Vector3 delta){
            if(!Finite(delta))return Vector3.zero;
            double radius=System.Math.Sqrt((double)delta.x*delta.x+(double)delta.y*delta.y+(double)delta.z*delta.z);if(radius<=0)return Vector3.zero;
            double u=System.Math.Min(1,radius/.60);double gain=.30*(2*u-u*u)/radius;return new Vector3((float)(delta.x*gain),(float)(delta.y*gain),(float)(delta.z*gain));
        }
        public bool TryPointerLaserAnchor(Ray ray,out Vector3 anchor){anchor=pointerAcceptedAnchor;if((pointerWorkspaceCaptured&&!pointerPending&&pointerLaser||one&&handLaser)&&CaptureCurrent){if(Spatial.TryCurrentContentGrabPoint(out var shown))anchor=shown;return true;}return false;}
        void PumpPendingPointer(){
            if(!pointerPending)return;
            if(Time.realtimeSinceStartupAsDouble>pointerAdmissionDeadline){EndPointerWorkspaceGrab();presenter.GetComponent<TimelinePointerInput>()?.RequireInputRelease();return;}
            if(geometryResolver!=null&&!geometryResolver.Pending&&pointerStillHeld?.Invoke()==true)geometryResolver.Request(pointerInitialRay,pointerStillHeld,pointerResolved);
        }
        public void UpdatePointerWorkspaceGrab(Ray ray)
        {
            if(pointerPending){PumpPendingPointer();return;}
            if(!pointerWorkspaceCaptured||pointerPending||!Finite(ray.origin)||!Finite(ray.direction)||Mathf.Abs(ray.direction.sqrMagnitude-1)>.01f)return;
            if(!CaptureCurrent){InvalidateSourceCapture();return;}
            if(!WorkspacePointerAvailable){EndPointerWorkspaceGrab();return;}
            Vector3 delta;var previousAnchor=pointerAcceptedAnchor;
            if(pointerLaser){
                var raw=ray.GetPoint(pointerDepth)-pointerInitialRay.GetPoint(pointerDepth);pointerRawDelta=raw;
                var desired=pointerPoint+LaserDisplacement(raw);double now=Time.realtimeSinceStartupAsDouble;float dt=(float)System.Math.Max(0,System.Math.Min(.05,now-pointerAnchorTime));pointerAnchorTime=now;
                pointerAcceptedAnchor=Vector3.MoveTowards(pointerAcceptedAnchor,desired,.5f*dt);delta=pointerAcceptedAnchor-pointerPoint;
            }else if(pointerFull3D){delta=pointerEye?ray.origin-pointerInitialRay.origin:ray.GetPoint(pointerDepth)-pointerInitialRay.GetPoint(pointerDepth);pointerAcceptedAnchor=pointerPoint+delta;}
            else{if(!pointerPlane.Raycast(ray,out var distance)||distance<0)return;delta=ray.GetPoint(distance)-pointerPoint;pointerAcceptedAnchor=pointerPoint+delta;}
            if(delta.sqrMagnitude<.00000001f)return;
            var spatial=Spatial;bool accepted;
            if(pointerRegion==WorkspaceGrabRegion.Edge){
                accepted=WorkspaceSpatialPresentation.TryGrabPlatformCenter(pointerPoint+delta,pointerPlatformRelative,pointerPlatformYaw,pointerRadiusStart,spatial.DefaultRadius*spatial.RadiusMultiplier,pointerRoot.y+delta.y,out var position)&&spatial.TrySetPlatformState(position,pointerPlatformYaw,spatial.RadiusMultiplier,true);
                if(accepted)spatial.SetPlatformGrabAnchor(pointerPlatformRelative,pointerRadiusStart,pointerPoint+delta);
            }
            else{
                var local=Quaternion.Inverse(Quaternion.Euler(0,spatial.PlatformYaw,0))*(pointerPoint+(pointerFull3D?delta:Vector3.ProjectOnPlane(delta,Vector3.up))-spatial.PlatformCenter);
                accepted=TryAnchoredContentOffset(local,pointerGrabRelative,pointerContentYaw,pointerGrabReferenceScale,spatial.ContentScale,out var offset,pointerFull3D)&&spatial.TrySetContentState(offset,pointerContentYaw,spatial.ContentScale,false,true);
                if(accepted)spatial.SetContentGrabAnchor(pointerGrabRelative,pointerGrabReferenceScale,pointerPoint+(pointerFull3D?delta:Vector3.ProjectOnPlane(delta,Vector3.up)),pointerFull3D);
            }
            if(!accepted){pointerAcceptedAnchor=previousAnchor;return;}
            pointerDelta=delta;pointerWorkspaceMoved=true;
            spatial.ApplyRequested(motion);motion.manipulating=true;mapBase?.SetInteraction(true,true);
        }

        public bool EndPointerWorkspaceGrab()
        {
            geometryResolver?.Cancel();pointerAdmission++;pointerPending=false;pointerStillHeld=null;pointerResolved=null;
            if(!pointerWorkspaceCaptured)return false;
            bool moved=pointerWorkspaceMoved;pointerWorkspaceCaptured=pointerWorkspaceMoved=false;motion?.SpatialPresentation?.SetPreview(pointerRegion,0);
            if(motion!=null)motion.manipulating=false;
            mapBase?.SetInteraction(false,false);
            if(moved){if(!pointerWorkspaceScaled)UiSound.Play();Released?.Invoke();}scaleSoundPlayed=false;
            return moved;
        }
        public bool ScaleWorkspaceAtRay(Ray ray,float logarithmicDelta)
        {
            if(!Finite(logarithmicDelta)||!Finite(ray.origin)||!Finite(ray.direction)||Mathf.Abs(ray.direction.sqrMagnitude-1)>.01f||Mathf.Abs(logarithmicDelta)<.00001f||!WorkspacePointerAvailable||pointerWorkspaceCaptured)return false;
            geometryResolver=RecordingGeometryGrabResolver.Ensure(presenter);geometryResolver?.ObserveRay(ray);
            if(geometryResolver==null)return false;
            if(!geometryResolver.TryGetCurrentHit(ray,out var hit)){
                if(!geometryResolver.TryGetCurrentMiss(ray)||mapBase==null||!mapBase.Raycast(ray,out var diskDistance)||!mapBase.IsRim(ray.GetPoint(diskDistance))||(presenter.GetComponent<TimelinePointerInput>()?.NearestUiDistance(ray)??float.PositiveInfinity)<=diskDistance)return false;
                Spatial.AcquirePresentedPose(false);motion.AcquirePresentedWorkspacePose();
                if(!ScaleWorkspaceAround(WorkspaceGrabRegion.Edge,logarithmicDelta,ray.GetPoint(diskDistance),false,false))return false;RaiseScaleStarted();Released?.Invoke();scaleSoundPlayed=false;return true;
            }
            var spatial=Spatial;float candidate=spatial.PresentedContentScale*Mathf.Exp(Mathf.Clamp(logarithmicDelta,-.5f,.5f));
            var local=Quaternion.Inverse(Quaternion.Euler(0,spatial.PresentedPlatformYaw,0))*(hit.WorldPoint-spatial.PresentedClip.Center);
            if(!spatial.TryCaptureContentGrab(hit.WorldPoint,out var relative,out var reference)||!TryAnchoredContentOffset(local,relative,spatial.PresentedContentYaw,reference,candidate,out var offset,true)||!spatial.CanSetContentState(offset,spatial.PresentedContentYaw,candidate,false))return false;
            spatial.AcquirePresentedPose(true);motion.AcquirePresentedWorkspacePose();
            if(!ScaleWorkspaceAround(WorkspaceGrabRegion.Center,logarithmicDelta,hit.WorldPoint,true,false))return false;scaleSoundPlayed=false;RaiseScaleStarted();Released?.Invoke();scaleSoundPlayed=false;return true;
        }
        public void ScalePointerWorkspace(float logarithmicDelta)
        {
            if(pointerWorkspaceCaptured&&!CaptureCurrent){InvalidateSourceCapture();return;}
            if(!pointerWorkspaceCaptured||pointerPending||!WorkspacePointerAvailable||!Finite(logarithmicDelta)||Mathf.Abs(logarithmicDelta)<.00001f)return;
            if(!ScaleWorkspaceAround(pointerRegion,logarithmicDelta,pointerPoint+pointerDelta,pointerFull3D,true))return;bool first=!pointerWorkspaceScaled;pointerWorkspaceScaled=true;pointerContentOffset=Spatial.ContentOffset-Quaternion.Inverse(Quaternion.Euler(0,Spatial.PlatformYaw,0))*Vector3.ProjectOnPlane(pointerDelta,Vector3.up);pointerRoot=Spatial.PlatformCenter-pointerDelta;
            pointerWorkspaceMoved=true;motion.manipulating=true;if(first)RaiseScaleStarted();
        }
        public void SettleScaleTo(float size){if(motion==null||size<=0)return;Spatial.SetContentScale(size);Spatial.ApplyRequested(motion);}
        bool ScaleWorkspaceAround(WorkspaceGrabRegion region,float logarithmicDelta,Vector3 worldPivot,bool full3D,bool captured)
        {
            if(!Finite(logarithmicDelta))return false;
            var spatial=Spatial;float factor=Mathf.Exp(Mathf.Clamp(logarithmicDelta,-.5f,.5f));bool changed;
            if(region==WorkspaceGrabRegion.Edge){
                float before=spatial.RadiusMultiplier,radius=spatial.ConstrainRadiusMultiplier(before*factor);
                var oldCenter=captured?pointerRoot:spatial.PresentedClip.Center;float angle=captured?pointerPlatformYaw:spatial.PresentedPlatformYaw;
                var relative=captured?pointerPlatformRelative:Quaternion.Inverse(Quaternion.Euler(0,angle,0))*Vector3.ProjectOnPlane(worldPivot-oldCenter,Vector3.up);
                float referenceRadius=captured?pointerRadiusStart:spatial.PresentedClip.Radius;
                if(!WorkspaceSpatialPresentation.TryGrabPlatformCenter(worldPivot,relative,angle,referenceRadius,spatial.DefaultRadius*radius,spatial.PlatformCenter.y,out var center)||!spatial.TrySetPlatformState(center,angle,radius,true))return false;
                spatial.SetPlatformGrabAnchor(relative,referenceRadius,worldPivot);changed=before!=spatial.RadiusMultiplier;
            }
            else{
                var local=Quaternion.Inverse(Quaternion.Euler(0,spatial.PlatformYaw,0))*(worldPivot-spatial.PlatformCenter);
                var relative=captured?pointerGrabRelative:Vector3.zero;float reference=captured?pointerGrabReferenceScale:0;
                if(!captured&&!spatial.TryCaptureContentGrab(worldPivot,out relative,out reference))return false;
                float before=spatial.ContentScale,candidate=before*factor;
                if(!TryAnchoredContentOffset(local,relative,spatial.ContentYaw,reference,candidate,out var offset,full3D)||!spatial.TrySetContentState(offset,spatial.ContentYaw,candidate,false,true))return false;
                spatial.SetContentGrabAnchor(relative,reference,worldPivot,full3D);
                changed=before!=spatial.ContentScale;
            }
            if(!changed)return false;spatial.AcceptInteraction();spatial.ApplyRequested(motion);return true;
        }
        // A second, newly pinched hand can join a laser-owned workspace grab.
        // Transfer the existing material point into the normal two-hand gesture
        // without emitting a release or a second grab event.
        bool TryJoinPointerHandGrab()
        {
            if (pointerWorkspaceSource != 3) return false;
            SubsystemManager.GetSubsystems(hands);
            var subsystem = hands.Find(system => system.running);
            if (subsystem == null) return false;
            var ownerHand = pointerHandLeft ? subsystem.leftHand : subsystem.rightHand;
            var otherHand = pointerHandLeft ? subsystem.rightHand : subsystem.leftHand;
            if (!ownerHand.isTracked || !IsHandPinched(ownerHand)) return false;
            if (!otherHand.isTracked || !otherHand.GetJoint(UnityEngine.XR.Hands.XRHandJointID.Wrist).TryGetPose(out var wrist))
                return false;
            bool otherPinched = IsHandPinched(otherHand);
            if (!otherPinched)
            {
                pointerSecondHandReady = true;
                return false;
            }
            if (!pointerSecondHandReady) return false;
            pointerSecondHandReady = false;

            return CommitPointerHandJoin();
        }
        // Hardware admission and deterministic production fixtures share the
        // same ownership transfer; no new grab or lifetime origin is created.
        internal bool CommitPointerHandJoin()
        {
            if(!pointerWorkspaceCaptured||pointerPending)return false;
            handCaptureUsesEye = pointerEye;
            handContentFull3D=pointerFull3D;handLaser=pointerLaser;laserGestureOrigin=pointerPoint;laserGestureAccepted=pointerAcceptedAnchor;laserGestureTime=Time.realtimeSinceStartupAsDouble;laserRawCurrent=laserRawBase=pointerRawDelta;
            pointerWorkspaceCaptured = false;
            pointerWorkspaceMoved = pointerWorkspaceScaled = false;
            one = true;
            two = false;
            primaryLeft = pointerHandLeft;
            activeLeft = pointerHandLeft;
            activeRight = !pointerHandLeft;
            capturedRegion = pointerRegion;
            leftRegion = rightRegion = pointerRegion;
            lastGrabWorld = pointerPoint + pointerDelta;
            previousHeldLeft = pointerHandLeft;
            previousHeldRight = !pointerHandLeft;
            // Pointer-owned capture suspends normal device polling. Both live
            // tracked hands have just been admitted, so synchronize its source
            // and release state before the regular two-hand poll resumes.
            sourceInitialized = true;
            handSourceL = handSourceR = true;
            blockedL = blockedR = false;
            rejectedHeldLeft = rejectedHeldRight = false;
            return true;
        }

        bool IsHandPinched(UnityEngine.XR.Hands.XRHand hand)
        {
            var input = presenter.GetComponent<TimelinePointerInput>();
            return input != null && input.IsPinching(hand, false);
        }

        bool PollPointerGrab(bool actions)
        {
            if(!pointerWorkspaceCaptured)return false;
            if(!CaptureCurrent){InvalidateSourceCapture();return false;}
            if(!WorkspacePointerAvailable){EndPointerWorkspaceGrab();return false;}
            if(!pointerPending&&TryJoinPointerHandGrab())return false;
            if(pointerPending){PumpPendingPointer();return true;}
            if(actions&&pointerWorkspaceSource==1)
            {
                var router = presenter.GetComponent<TimelinePointerInput>();
                var device = InputDevices.GetDeviceAtXRNode(router != null && router.ActivePointerIsLeft
                    ? XRNode.LeftHand : XRNode.RightHand);
                if(!device.TryGetFeatureValue(CommonUsages.isTracked,out var tracked)||!tracked){EndPointerWorkspaceGrab();return false;}
                if(device.TryGetFeatureValue(CommonUsages.primary2DAxis,out var axis)&&Mathf.Abs(axis.y)>.15f)
                {
                    ScalePointerWorkspace(axis.y*Time.unscaledDeltaTime);
                }
            }
            return true;
        }
    }
}
