using System;
using UnityEngine;

namespace RerunXR.Presentation
{
    /// <summary>Per-hand anatomical aim. Finger articulation and SDK pinch aim never enter this filter.</summary>
    public sealed class HandRayFilter
    {
        public const float OriginMinCutoff = 3, OriginBeta = 15;
        public const float AngularMinCutoff = 2.5f, AngularBeta = 6, DerivativeCutoff = 8;
        readonly OneEuroVector3 origin = new OneEuroVector3();
        Quaternion previous, filtered;
        double time;
        float angularSpeed;
        bool ready;
        public float BeamStart { get; private set; }

        public void Reset() { ready = false; angularSpeed = 0; BeamStart = 0; origin.Reset(); }
        static bool Finite(Vector3 p) => !float.IsNaN(p.sqrMagnitude) && !float.IsInfinity(p.sqrMagnitude);
        static float Alpha(double dt, float cutoff) => (float)(1 / (1 + 1 / (2 * Math.PI * cutoff * dt)));

        public static bool TryPalmFrame(Vector3 wrist, Vector3 indexMcp, Vector3 littleMcp, bool left,
            out Quaternion rotation)
        {
            rotation = Quaternion.identity;
            if (!Finite(wrist) || !Finite(indexMcp) || !Finite(littleMcp)) return false;
            var forward = (indexMcp + littleMcp) * .5f - wrist;
            var across = littleMcp - indexMcp;
            if (forward.sqrMagnitude < .0004f || across.sqrMagnitude < .0004f) return false;
            var dorsal = Vector3.Cross(forward.normalized, across.normalized) * (left ? -1 : 1);
            if (dorsal.sqrMagnitude < .04f) return false;
            rotation = Quaternion.LookRotation(forward.normalized, dorsal.normalized);
            return true;
        }

        public Ray Filter(Vector3 wrist, Quaternion palmRotation, double now, float pitchDegrees, float palmReach = .09f)
        {
            if (!ready || now < time || now - time > .1)
            {
                Reset(); ready = true; time = now; previous = filtered = palmRotation;
                // Calibrate once per tracking acquisition. Pinching never changes
                // the visible origin, and the beam starts 1cm beyond the palm.
                BeamStart = palmReach + .01f;
            }
            else if (now > time)
            {
                var dt = now - time;
                var speed = Quaternion.Angle(previous, palmRotation) * (float)(Math.PI / 180) / (float)dt;
                angularSpeed = Mathf.Lerp(angularSpeed, speed, Alpha(dt, DerivativeCutoff));
                filtered = Quaternion.Slerp(filtered, palmRotation, Alpha(dt, AngularMinCutoff + AngularBeta * angularSpeed));
                previous = palmRotation; time = now;
            }
            var position = origin.Filter(wrist, now, OriginMinCutoff, OriginBeta, DerivativeCutoff);
            var direction = filtered * (Quaternion.AngleAxis(pitchDegrees, Vector3.right) * Vector3.forward);
            return new Ray(position, direction);
        }
    }
}
