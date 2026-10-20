using RerunXR.Client;
using UnityEngine;

namespace RerunXR.Presentation
{
    public enum WorkspaceVisibility { Hidden, Opening, Shown, Closing }
    public sealed class MotionSystem : MonoBehaviour
    {
        public RerunTheme theme;
        public Vector3 targetPosition;
        public float targetYaw, targetScale = 1;
        public bool requested, manipulating, reducedMotion;
        public float Opacity => (float)fade.Value;
        public WorkspaceVisibility Visibility => requested ? (fade.AtRest ? WorkspaceVisibility.Shown : WorkspaceVisibility.Opening) :
            (fade.AtRest ? WorkspaceVisibility.Hidden : WorkspaceVisibility.Closing);
        readonly Spring x = new Spring(), y = new Spring(), z = new Spring(), yaw = new Spring(), scale = new Spring(1), fade = new Spring();
        double last;
        public void SetInitialScale(float value) { targetScale = value; scale.Value = scale.Target = value; scale.Velocity = 0; }
        void OnEnable() { last = Time.realtimeSinceStartupAsDouble; Application.onBeforeRender += Advance; }
        void OnDisable() { Application.onBeforeRender -= Advance; }
        public void Place(Vector3 position, float angle)
        {
            targetPosition = position; targetYaw = angle;
            x.Value = x.Target = position.x; y.Value = y.Target = position.y; z.Value = z.Target = position.z;
            yaw.Value = yaw.Target = angle; x.Velocity = y.Velocity = z.Velocity = yaw.Velocity = 0;
        }
        void LateUpdate() { Advance(); }
        void Advance()
        {
            var now = Time.realtimeSinceStartupAsDouble; var dt = System.Math.Min(now - last, 0.1); last = now;
            var response = manipulating ? 0.06 : (requested ? theme.settle : theme.exit);
            x.Target = targetPosition.x; y.Target = targetPosition.y + (reducedMotion ? 0 : -0.03 * (1 - fade.Value)); z.Target = targetPosition.z;
            yaw.Target = yaw.Value + Mathf.DeltaAngle((float)yaw.Value, targetYaw);
            scale.Target = targetScale * (reducedMotion ? 1 : Mathf.Lerp(0.97f, 1, (float)fade.Value)); fade.Target = requested ? 1 : 0;
            x.Step(dt, response); y.Step(dt, response); z.Step(dt, response); yaw.Step(dt, response); scale.Step(dt, response);
            fade.Step(dt, reducedMotion ? 0.2 : response);
            transform.SetPositionAndRotation(new Vector3((float)x.Value, (float)y.Value, (float)z.Value), Quaternion.Euler(0, (float)yaw.Value, 0));
            transform.localScale = Vector3.one * (float)scale.Value;
        }
    }
}
