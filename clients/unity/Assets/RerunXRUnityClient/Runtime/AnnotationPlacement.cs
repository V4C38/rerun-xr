using UnityEngine;
namespace RerunXR.Presentation
{
    public static class AnnotationPlacement
    {
        // Keep the outline on its subject and lift its readable label 10 cm toward the viewer.
        public static float LabelDepth(Camera camera,Vector3 highlight)
        {
            return Mathf.Clamp(camera.WorldToViewportPoint(highlight).z-.10f,camera.nearClipPlane+.08f,2.5f);
        }
        public static Vector3 InFrontOf(Camera camera,Vector3 highlight,Vector3 desired)
        {
            var viewport=camera.WorldToViewportPoint(desired);
            viewport.z=Mathf.Clamp(viewport.z,camera.nearClipPlane+.08f,LabelDepth(camera,highlight));
            return camera.ViewportToWorldPoint(viewport);
        }
        public static Quaternion Facing(Camera camera,Vector3 position){var direction=position-camera.transform.position;return direction.sqrMagnitude>.000001f?Quaternion.LookRotation(direction,Vector3.up):Quaternion.identity;}
    }
}
