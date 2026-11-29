using UnityEngine;
namespace RerunXR.Presentation
{
    /// <summary>Gravity-upright UI headings. Never inherits viewer roll or tilts a text baseline.</summary>
    public static class UiSurfaceOrientation
    {
        public static Quaternion Facing(Vector3 direction)=>Facing(direction,Quaternion.identity);
        public static Quaternion Facing(Vector3 direction,Quaternion fallback)
        {
            direction=Vector3.ProjectOnPlane(direction,Vector3.up);
            if(!float.IsFinite(direction.sqrMagnitude)||direction.sqrMagnitude<.000001f)
                direction=Vector3.ProjectOnPlane(fallback*Vector3.forward,Vector3.up);
            if(!float.IsFinite(direction.sqrMagnitude)||direction.sqrMagnitude<.000001f)direction=Vector3.forward;
            return Quaternion.LookRotation(direction.normalized,Vector3.up);
        }
        public static Quaternion Upright(Quaternion orientation)=>Facing(orientation*Vector3.forward,Quaternion.identity);
        /// <summary>Viewer-facing timelines may pitch, but their right axis never inherits head roll.</summary>
        public static Quaternion FacingViewerNoRoll(Vector3 direction,Quaternion fallback)
        {
            if(!float.IsFinite(direction.sqrMagnitude)||direction.sqrMagnitude<.000001f)direction=fallback*Vector3.forward;
            if(!float.IsFinite(direction.sqrMagnitude)||direction.sqrMagnitude<.000001f)direction=Vector3.forward;
            var forward=direction.normalized;var right=Vector3.Cross(Vector3.up,forward);
            if(right.sqrMagnitude<.00000001f){right=Vector3.ProjectOnPlane(fallback*Vector3.right,forward);if(right.sqrMagnitude<.000001f)right=Vector3.ProjectOnPlane(Vector3.right,forward);}
            return Quaternion.LookRotation(forward,Vector3.Cross(forward,right.normalized));
        }
    }
}
