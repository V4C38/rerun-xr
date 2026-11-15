using UnityEngine;
using UnityEngine.XR;

namespace RerunXR.Presentation
{
    public sealed partial class WorkspaceManipulator
    {
        bool pointerWorkspaceCaptured,pointerWorkspaceMoved,pointerWorkspaceScaled;
        WorkspaceGrabRegion pointerRegion;Vector3 pointerContentOffset;float pointerContentYaw;
        int pointerWorkspaceSource;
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
            pointerRoot=spatial.PlatformCenter;pointerContentOffset=spatial.ContentOffset;pointerContentYaw=spatial.ContentYaw;pointerDelta=Vector3.zero;
            pointerWorkspaceMoved=pointerWorkspaceScaled=false;pointerWorkspaceSource=source;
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
            if(pointerRegion==WorkspaceGrabRegion.Edge){var position=pointerRoot+delta;spatial.SetPlatformPose(position,spatial.PlatformYaw);accepted=spatial.PlatformCenter==position;}
            else accepted=spatial.TrySetContentPoseAndPin(pointerContentOffset+Quaternion.Inverse(Quaternion.Euler(0,spatial.PlatformYaw,0))*Vector3.ProjectOnPlane(delta,Vector3.up),pointerContentYaw,false);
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
            if(!ScaleWorkspaceAround(pointerRegion,logarithmicDelta,pointerPoint+pointerDelta))return;bool first=!pointerWorkspaceScaled;pointerWorkspaceScaled=true;pointerContentOffset=Spatial.ContentOffset-Quaternion.Inverse(Quaternion.Euler(0,Spatial.PlatformYaw,0))*Vector3.ProjectOnPlane(pointerDelta,Vector3.up);
            pointerWorkspaceMoved=true;motion.manipulating=true;if(first)RaiseScaleStarted();
        }
        public void SettleScaleTo(float size){if(motion==null||size<=0)return;Spatial.SetContentScale(size);Spatial.ApplyRequested(motion);}
        bool ScaleWorkspaceAround(WorkspaceGrabRegion region,float logarithmicDelta,Vector3 worldPivot)
        {
            if(!Finite(logarithmicDelta))return false;
            var spatial=Spatial;float factor=Mathf.Exp(Mathf.Clamp(logarithmicDelta,-.5f,.5f));bool changed;
            if(region==WorkspaceGrabRegion.Edge){float before=spatial.RadiusMultiplier;spatial.SetRadiusMultiplier(before*factor);changed=before!=spatial.RadiusMultiplier;}
            else{
                var local=Quaternion.Inverse(Quaternion.Euler(0,spatial.PlatformYaw,0))*(worldPivot-spatial.PlatformCenter);
                var relative=local-spatial.ContentOffset;float candidate=spatial.ContentScale*factor,before=spatial.ContentScale;
                if(!TryAnchoredContentOffset(local,relative,0,before,candidate,out var offset)||!spatial.TrySetContentState(offset,spatial.ContentYaw,candidate,spatial.SubjectPinned))return false;
                changed=before!=spatial.ContentScale;
            }
            if(!changed)return false;spatial.AcceptInteraction();spatial.ApplyRequested(motion);return true;
        }
        bool PollPointerGrab(bool actions)
        {
            if(!pointerWorkspaceCaptured)return false;
            if(!CaptureCurrent){InvalidateSourceCapture();return false;}
            if(!WorkspacePointerAvailable){EndPointerWorkspaceGrab();return false;}
            if(actions&&pointerWorkspaceSource==1)
            {
                var device=InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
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
