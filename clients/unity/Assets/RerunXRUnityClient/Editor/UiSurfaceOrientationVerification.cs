#if UNITY_EDITOR
using System;
using RerunXR.Presentation;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    public static class UiSurfaceOrientationVerification
    {
        public static void Check()
        {
            foreach(float yaw in new[]{-140f,0,85f})foreach(float pitch in new[]{-75f,0,65f})foreach(float roll in new[]{-80f,0,70f}){
                var input=Quaternion.Euler(pitch,yaw,roll);var upright=UiSurfaceOrientation.Upright(input);
                if(Vector3.Dot(upright*Vector3.up,Vector3.up)<.99999f)throw new InvalidOperationException("UI inherited head or saved-pose roll/pitch");
                var flat=Vector3.ProjectOnPlane(input*Vector3.forward,Vector3.up).normalized;
                if(Vector3.Dot(upright*Vector3.forward,flat)<.99999f)throw new InvalidOperationException("Upright UI changed its world heading");
            }
            var fallback=Quaternion.Euler(25,72,35);
            foreach(var direction in new[]{Vector3.zero,Vector3.up,Vector3.down}){
                var result=UiSurfaceOrientation.Facing(direction,fallback);
                if(Vector3.Dot(result*Vector3.up,Vector3.up)<.99999f||Quaternion.Angle(result,UiSurfaceOrientation.Upright(fallback))>.001f)throw new InvalidOperationException("Vertical UI direction lost its stable upright fallback");
            }
            Debug.Log("RERUN_XR_UI_UPRIGHT_PASS gravity-up headings, roll/pitch and vertical fallback");
        }
    }
}
#endif
