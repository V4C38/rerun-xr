using UnityEngine;
using UnityEngine.XR;

namespace RerunXR.Presentation
{
    public sealed partial class WorkspaceManipulator
    {
        bool pointerWorkspaceCaptured,pointerWorkspaceMoved;
        int pointerWorkspaceSource;
        Plane pointerPlane;
        Vector3 pointerPoint,pointerRoot,pointerDelta;
        public bool PointerWorkspaceCaptured=>pointerWorkspaceCaptured;
        bool WorkspacePointerAvailable=>presenter!=null&&presenter.Ready&&view!=null&&motion!=null&&motion.ContentReady&&motion.requested&&!Captured;
        public bool WorkspaceRaycast(Ray ray,out float distance)
        {
            distance=float.PositiveInfinity;
            if(mapBase!=null&&mapBase.Raycast(ray,out var baseHit))distance=baseHit;
            if(hasBounds&&grabBounds.IntersectRay(ray,out var boundsHit)&&boundsHit>=0)distance=Mathf.Min(distance,boundsHit);
            return motion?.theme!=null&&distance<=motion.theme.grabRayDistance;
        }
        public bool BeginPointerWorkspaceGrab(Ray ray,int source)
        {
            if(!WorkspacePointerAvailable||!WorkspaceRaycast(ray,out var distance))return false;
            Release();pointerWorkspaceCaptured=true;pointerWorkspaceMoved=false;pointerWorkspaceSource=source;
            pointerPoint=ray.GetPoint(distance);pointerRoot=motion.targetPosition;pointerDelta=Vector3.zero;
            pointerPlane=new Plane(view.transform.forward,pointerPoint);
            return true;
        }
        public void UpdatePointerWorkspaceGrab(Ray ray)
        {
            if(!pointerWorkspaceCaptured)return;
            if(!WorkspacePointerAvailable){EndPointerWorkspaceGrab();return;}
            if(!pointerPlane.Raycast(ray,out var distance)||distance<0)return;
            var delta=ray.GetPoint(distance)-pointerPoint;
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
            if(moved)Released?.Invoke();
            return moved;
        }
        public bool ScaleWorkspaceAtRay(Ray ray,float logarithmicDelta)
        {
            if(Mathf.Abs(logarithmicDelta)<.00001f||!WorkspacePointerAvailable||!WorkspaceRaycast(ray,out var distance))return false;
            ScaleWorkspaceAround(ray.GetPoint(distance),logarithmicDelta);Released?.Invoke();return true;
        }
        public void ScalePointerWorkspace(float logarithmicDelta)
        {
            if(!pointerWorkspaceCaptured||!WorkspacePointerAvailable||Mathf.Abs(logarithmicDelta)<.00001f)return;
            ScaleWorkspaceAround(pointerPoint+pointerDelta,logarithmicDelta);
            pointerRoot=motion.targetPosition-pointerDelta;pointerWorkspaceMoved=true;motion.manipulating=true;
        }
        void ScaleWorkspaceAround(Vector3 pivot,float logarithmicDelta)
        {
            pivot=motion.targetPosition;
            float old=motion.targetScale;
            float minimum=minScale>0?minScale:motion.theme.grabMinScale;
            float maximum=maxScale>0?maxScale:motion.theme.grabMaxScale;
            motion.targetScale=Mathf.Clamp(old*Mathf.Exp(Mathf.Clamp(logarithmicDelta,-.5f,.5f)),minimum,maximum);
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
