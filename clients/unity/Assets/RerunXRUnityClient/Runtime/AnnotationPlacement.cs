using UnityEngine;
namespace RerunXR.Presentation
{
    public sealed class AnnotationPlacement
    {
        Vector3 position,velocity;
        float outsideSeconds;
        bool initialized;
        public void Reset(){initialized=false;outsideSeconds=0;velocity=Vector3.zero;}
        public Vector3 Resolve(Camera camera,Vector3 initial,Vector2 size,float dt)
        {
            if(!initialized){position=initial;initialized=true;}
            var viewport=camera.WorldToViewportPoint(position);
            float right=Mathf.Max(.08f,.92f-size.x),top=Mathf.Max(.1f,.9f-size.y);
            bool outside=viewport.z<=camera.nearClipPlane||viewport.x<.08f||viewport.x>right||viewport.y<.1f||viewport.y>top;
            outsideSeconds=outside?outsideSeconds+dt:0;
            if(outsideSeconds>=.35f){viewport.x=Mathf.Clamp(viewport.x,.08f,right);viewport.y=Mathf.Clamp(viewport.y,.1f,top);viewport.z=Mathf.Clamp(viewport.z,.6f,2.5f);position=Vector3.SmoothDamp(position,camera.ViewportToWorldPoint(viewport),ref velocity,1.2f,Mathf.Infinity,dt);}
            else position=Vector3.SmoothDamp(position,initial,ref velocity,.35f,Mathf.Infinity,dt);
            return position;
        }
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
