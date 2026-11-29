using UnityEngine;
namespace RerunXR.Presentation
{
    // Visual follower only. Semantic targeting always uses the filtered hand ray.
    public sealed class HandRayEndpoint
    {
        public const float SmoothSeconds = .16f;
        public Vector3 Position { get; private set; }
        Vector3 velocity;
        double time;
        float depth = 2;
        bool ready;
        public void Reset() { ready = false; depth = 2; velocity = Vector3.zero; }
        public void Advance(Ray ray, float hitDistance, double now)
        {
            if (!float.IsNaN(hitDistance) && !float.IsInfinity(hitDistance) && hitDistance >= 0)
                depth = Mathf.Max(.01f, hitDistance);
            var target = ray.GetPoint(depth);
            double elapsed = now - time;
            if (!ready || elapsed < 0 || elapsed > .25)
            {
                Position = target;
                velocity = Vector3.zero;
                ready = true;
            }
            else if (elapsed > 0)
                Position = Vector3.SmoothDamp(Position, target, ref velocity, SmoothSeconds,
                    Mathf.Infinity, (float)elapsed);
            time = now;
        }
    }
}
