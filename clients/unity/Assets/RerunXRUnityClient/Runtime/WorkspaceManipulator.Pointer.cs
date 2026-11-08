using UnityEngine;
using UnityEngine.XR;

namespace RerunXR.Presentation
{
    public sealed partial class WorkspaceManipulator
    {
        bool pointerWorkspaceCaptured,pointerWorkspaceMoved,pointerRim,pointerWorkspaceScaled;float pointerYaw,pointerLayoutYaw;
        int pointerWorkspaceSource;
        Plane pointerPlane;
        Vector3 pointerPoint,pointerRoot,pointerDelta,pointerCenter;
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
            UiSound.Play();Release();pointerWorkspaceCaptured=true;GrabStarted?.Invoke();pointerWorkspaceMoved=pointerWorkspaceScaled=false;pointerWorkspaceSource=source;
            pointerPoint=ray.GetPoint(distance);pointerRoot=motion.targetPosition;pointerDelta=Vector3.zero;
            pointerRim=false;pointerCenter=mapBase!=null?mapBase.Center:pointerRoot;pointerYaw=motion.targetYaw;pointerLayoutYaw=motion.LayoutYaw;
            pointerPlane=new Plane(pointerRim?Vector3.up:view.transform.forward,pointerPoint);
            return true;
        }
        public void UpdatePointerWorkspaceGrab(Ray ray)
        {
            if(!pointerWorkspaceCaptured)return;
            if(!WorkspacePointerAvailable){EndPointerWorkspaceGrab();return;}
            if(!pointerPlane.Raycast(ray,out var distance)||distance<0)return;
            var delta=ray.GetPoint(distance)-pointerPoint;
            if(pointerRim){var a=Vector3.ProjectOnPlane(pointerPoint-pointerCenter,Vector3.up);var b=Vector3.ProjectOnPlane(ray.GetPoint(distance)-pointerCenter,Vector3.up);if(a.sqrMagnitude>.0001f&&b.sqrMagnitude>.0001f){var angle=Vector3.SignedAngle(a,b,Vector3.up);motion.targetYaw=pointerYaw+angle;motion.LayoutYaw=pointerLayoutYaw+angle;motion.targetPosition=pointerCenter+Quaternion.Euler(0,angle,0)*(pointerRoot-pointerCenter);pointerWorkspaceMoved|=Mathf.Abs(angle)>1;motion.manipulating=true;}return;}
            // A click still picks a source entity; deliberate movement starts a grab.
            if(!pointerWorkspaceMoved&&delta.sqrMagnitude<.0001f)return;
            pointerDelta=delta;pointerWorkspaceMoved=true;motion.targetPosition=pointerRoot+delta;motion.manipulating=true;
            mapBase?.SetInteraction(true,true);
        }
        public bool EndPointerWorkspaceGrab()
        {
            if(!pointerWorkspaceCaptured)return false;
            bool moved=pointerWorkspaceMoved;pointerWorkspaceCaptured=pointerWorkspaceMoved=false;
            if(motion!=null)motion.manipulating=false;
            mapBase?.SetInteraction(false,false);
            if(moved){if(pointerWorkspaceScaled)UiSound.PlayScale();else UiSound.Play();Released?.Invoke();}
            return moved;
        }
        public bool ScaleWorkspaceAtRay(Ray ray,float logarithmicDelta)
        {
            if(Mathf.Abs(logarithmicDelta)<.00001f||!WorkspacePointerAvailable||!WorkspaceRaycast(ray,out var distance))return false;
            ScaleStarted?.Invoke();ScaleWorkspaceAround(ray.GetPoint(distance),logarithmicDelta);Released?.Invoke();return true;
        }
        public void ScalePointerWorkspace(float logarithmicDelta)
        {
            if(!pointerWorkspaceCaptured||!WorkspacePointerAvailable||Mathf.Abs(logarithmicDelta)<.00001f)return;
            if(!pointerWorkspaceScaled){pointerWorkspaceScaled=true;ScaleStarted?.Invoke();UiSound.PlayScale();}
            ScaleWorkspaceAround(pointerPoint+pointerDelta,logarithmicDelta);
            pointerRoot=motion.targetPosition-pointerDelta;pointerWorkspaceMoved=true;motion.manipulating=true;
        }
        public void SettleScaleTo(float size){if(motion==null||size<=0)return;var pivot=mapBase!=null?mapBase.Center:motion.targetPosition;float old=motion.targetScale;motion.targetScale=size;motion.targetPosition=pivot+(motion.targetPosition-pivot)*(size/Mathf.Max(.000001f,old));}
        void ScaleWorkspaceAround(Vector3 pivot,float logarithmicDelta)
        {
            pivot=mapBase!=null?mapBase.Center:motion.targetPosition;
            float old=motion.targetScale;
            float minimum=minScale>0?minScale:motion.theme.grabMinScale;
            float maximum=maxScale>0?maxScale:motion.theme.grabMaxScale;
            var reference=motion.PanelAnchorReferenceScale>0?motion.PanelAnchorReferenceScale:old;
            motion.targetScale=Mathf.Clamp(reference*ScaleCurve(old/reference,(old/reference+1)*(Mathf.Exp(Mathf.Clamp(logarithmicDelta,-.5f,.5f))-1)),minimum,maximum);
            motion.targetPosition=pivot+(motion.targetPosition-pivot)*(motion.targetScale/Mathf.Max(.000001f,old));
        }
        bool PollPointerGrab(bool actions)
        {
            if(!pointerWorkspaceCaptured)return false;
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
