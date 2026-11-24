using UnityEngine;
using UnityEngine.XR;

namespace RerunXR.Presentation
{
    public sealed partial class WorkspaceManipulator
    {
        bool pointerWorkspaceCaptured,pointerWorkspaceMoved,pointerWorkspaceScaled;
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

            return motion?.theme!=null&&distance<=motion.theme.grabRayDistance;
        }
        public bool BeginPointerWorkspaceGrab(Ray ray,int source)
        {
            if(!WorkspacePointerAvailable||!WorkspaceRaycast(ray,out var distance))return false;
            UiSound.Play();Release();
            var spatial=Spatial;pointerPoint=ray.GetPoint(distance);pointerRegion=RegionAt(pointerPoint,null);capturedRegion=pointerRegion;
            pointerRoot=pointerRegion==WorkspaceGrabRegion.Edge?spatial.PresentedClip.Center:spatial.PlatformCenter;pointerPlatformYaw=spatial.PresentedPlatformYaw;pointerRadiusStart=spatial.PresentedClip.Radius;pointerPlatformRelative=Quaternion.Inverse(Quaternion.Euler(0,pointerPlatformYaw,0))*Vector3.ProjectOnPlane(pointerPoint-pointerRoot,Vector3.up);pointerContentOffset=spatial.ContentOffset;pointerContentYaw=spatial.PresentedContentYaw;pointerDelta=Vector3.zero;
            if(!spatial.TryCaptureContentGrab(pointerPoint,out pointerGrabRelative,out pointerGrabReferenceScale))return false;
            pointerWorkspaceMoved=pointerWorkspaceScaled=false;pointerWorkspaceSource=source;
            // The normal hand poll pauses during pointer capture. Synchronize
            // its mode at admission so handoff does not treat a prior mode as
            // a new change and cancel the newly accepted gesture.
            previousMode = InteractionModeSettings.Mode;
            modeInitialized = true;
            var input = presenter.GetComponent<TimelinePointerInput>();
            pointerHandLeft = input != null && input.ActivePointerIsLeft;
            pointerSecondHandReady = false;
            capturedSession=presenter.Session;capturedGeneration=presenter.Session?.SourceGeneration??-1;capturedRequest=presenter.SourcePresentationRequest;
            pointerPlane=new Plane(pointerRegion==WorkspaceGrabRegion.Center?Vector3.up:view.transform.forward,pointerPoint);
            spatial.AcceptInteraction();pointerWorkspaceCaptured=true;motion.manipulating=true;spatial.ApplyRequested(motion);mapBase?.SetInteraction(true,true);
            GrabStarted?.Invoke();return true;
        }
        public void UpdatePointerWorkspaceGrab(Ray ray)
        {
            if(!pointerWorkspaceCaptured)return;
            if(!CaptureCurrent){InvalidateSourceCapture();return;}
            if(!WorkspacePointerAvailable){EndPointerWorkspaceGrab();return;}
            if(!pointerPlane.Raycast(ray,out var distance)||distance<0)return;
            var delta=ray.GetPoint(distance)-pointerPoint;
            if(!pointerWorkspaceMoved&&delta.sqrMagnitude<.0001f)return;
            var spatial=Spatial;bool accepted;
            if(pointerRegion==WorkspaceGrabRegion.Edge){
                accepted=WorkspaceSpatialPresentation.TryGrabPlatformCenter(pointerPoint+delta,pointerPlatformRelative,pointerPlatformYaw,pointerRadiusStart,spatial.DefaultRadius*spatial.RadiusMultiplier,pointerRoot.y+delta.y,out var position)&&spatial.TrySetPlatformState(position,pointerPlatformYaw,spatial.RadiusMultiplier,true);
                if(accepted)spatial.SetPlatformGrabAnchor(pointerPlatformRelative,pointerRadiusStart,pointerPoint+delta);
            }
            else{
                var local=Quaternion.Inverse(Quaternion.Euler(0,spatial.PlatformYaw,0))*(pointerPoint+Vector3.ProjectOnPlane(delta,Vector3.up)-spatial.PlatformCenter);
                accepted=TryAnchoredContentOffset(local,pointerGrabRelative,pointerContentYaw,pointerGrabReferenceScale,spatial.ContentScale,out var offset)&&spatial.TrySetContentState(offset,pointerContentYaw,spatial.ContentScale,false,true);
                if(accepted)spatial.SetContentGrabAnchor(pointerGrabRelative,pointerGrabReferenceScale,pointerPoint+Vector3.ProjectOnPlane(delta,Vector3.up));
            }
            if(!accepted)return;
            pointerDelta=delta;pointerWorkspaceMoved=true;
            spatial.ApplyRequested(motion);motion.manipulating=true;mapBase?.SetInteraction(true,true);
        }

        public bool EndPointerWorkspaceGrab()
        {
            if(!pointerWorkspaceCaptured)return false;
            bool moved=pointerWorkspaceMoved;pointerWorkspaceCaptured=pointerWorkspaceMoved=false;motion?.SpatialPresentation?.SetPreview(pointerRegion,0);
            if(motion!=null)motion.manipulating=false;
            mapBase?.SetInteraction(false,false);
            if(moved){if(!pointerWorkspaceScaled)UiSound.Play();Released?.Invoke();}scaleSoundPlayed=false;
            return moved;
        }
        public bool ScaleWorkspaceAtRay(Ray ray,float logarithmicDelta)
        {
            if(Mathf.Abs(logarithmicDelta)<.00001f||!WorkspacePointerAvailable||!WorkspaceRaycast(ray,out var distance))return false;
            if(!ScaleWorkspaceAround(RegionAt(ray.GetPoint(distance),null),logarithmicDelta,ray.GetPoint(distance)))return false;scaleSoundPlayed=false;RaiseScaleStarted();Released?.Invoke();scaleSoundPlayed=false;return true;
        }
        public void ScalePointerWorkspace(float logarithmicDelta)
        {
            if(pointerWorkspaceCaptured&&!CaptureCurrent){InvalidateSourceCapture();return;}
            if(!pointerWorkspaceCaptured||!WorkspacePointerAvailable||Mathf.Abs(logarithmicDelta)<.00001f)return;
            if(!ScaleWorkspaceAround(pointerRegion,logarithmicDelta,pointerPoint+pointerDelta))return;bool first=!pointerWorkspaceScaled;pointerWorkspaceScaled=true;pointerContentOffset=Spatial.ContentOffset-Quaternion.Inverse(Quaternion.Euler(0,Spatial.PlatformYaw,0))*Vector3.ProjectOnPlane(pointerDelta,Vector3.up);pointerRoot=Spatial.PlatformCenter-pointerDelta;
            pointerWorkspaceMoved=true;motion.manipulating=true;if(first)RaiseScaleStarted();
        }
        public void SettleScaleTo(float size){if(motion==null||size<=0)return;Spatial.SetContentScale(size);Spatial.ApplyRequested(motion);}
        bool ScaleWorkspaceAround(WorkspaceGrabRegion region,float logarithmicDelta,Vector3 worldPivot)
        {
            if(!Finite(logarithmicDelta))return false;
            var spatial=Spatial;float factor=Mathf.Exp(Mathf.Clamp(logarithmicDelta,-.5f,.5f));bool changed;
            if(region==WorkspaceGrabRegion.Edge){
                float before=spatial.RadiusMultiplier,radius=spatial.ConstrainRadiusMultiplier(before*factor);
                var oldCenter=pointerWorkspaceCaptured?pointerRoot:spatial.PresentedClip.Center;float angle=pointerWorkspaceCaptured?pointerPlatformYaw:spatial.PresentedPlatformYaw;
                var relative=pointerWorkspaceCaptured?pointerPlatformRelative:Quaternion.Inverse(Quaternion.Euler(0,angle,0))*Vector3.ProjectOnPlane(worldPivot-oldCenter,Vector3.up);
                float referenceRadius=pointerWorkspaceCaptured?pointerRadiusStart:spatial.PresentedClip.Radius;
                if(!WorkspaceSpatialPresentation.TryGrabPlatformCenter(worldPivot,relative,angle,referenceRadius,spatial.DefaultRadius*radius,spatial.PlatformCenter.y,out var center)||!spatial.TrySetPlatformState(center,angle,radius,true))return false;
                spatial.SetPlatformGrabAnchor(relative,referenceRadius,worldPivot);changed=before!=spatial.RadiusMultiplier;
            }
            else{
                var local=Quaternion.Inverse(Quaternion.Euler(0,spatial.PlatformYaw,0))*(worldPivot-spatial.PlatformCenter);
                var relative=pointerWorkspaceCaptured?pointerGrabRelative:Vector3.zero;float reference=pointerWorkspaceCaptured?pointerGrabReferenceScale:0;
                if(!pointerWorkspaceCaptured&&!spatial.TryCaptureContentGrab(worldPivot,out relative,out reference))return false;
                float before=spatial.ContentScale,candidate=before*factor;
                if(!TryAnchoredContentOffset(local,relative,spatial.ContentYaw,reference,candidate,out var offset)||!spatial.TrySetContentState(offset,spatial.ContentYaw,candidate,false,true))return false;
                spatial.SetContentGrabAnchor(relative,reference,worldPivot);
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

            var input = presenter.GetComponent<TimelinePointerInput>();
            var direction = Direction(wrist.rotation * Vector3.forward);
            var otherRay = new Ray(ToWorld(wrist.position), direction);
            if (input != null)
            {
                float ui = input.NearestUiDistance(otherRay);
                if (!float.IsPositiveInfinity(ui) &&
                    (!WorkspaceRaycast(otherRay, out var workspace) || ui <= workspace + .0001f))
                    return false;
            }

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
            if (TryJoinPointerHandGrab()) return false;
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
