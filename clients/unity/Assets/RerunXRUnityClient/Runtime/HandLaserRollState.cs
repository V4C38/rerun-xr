using System;
using UnityEngine;
namespace RerunXR.Presentation
{
    // Visibility only. The raw, unpitched rigid MCP frame supplies the anatomy;
    // neither the rendered skin nor the filtered interaction ray defines wrist roll.
    public sealed class HandLaserRollState
    {
        public const float MinimumDegrees = -25, MaximumDegrees = 90, ReentryInsetDegrees = 2;
        public bool Visible { get; private set; }
        bool reenter;
        public void Reset() { Visible = false; reenter = false; }
        public static bool TryDegrees(Vector3 forward, Vector3 dorsal, bool left, out float degrees)
        {
            degrees = 0;
            if (!float.IsFinite(forward.sqrMagnitude) || !float.IsFinite(dorsal.sqrMagnitude) || forward.sqrMagnitude < .0001f || dorsal.sqrMagnitude < .0001f) return false;
            forward = forward.normalized;
            var upright = Vector3.up - forward * Vector3.Dot(Vector3.up,forward);
            var normal = dorsal - forward * Vector3.Dot(dorsal,forward);
            // At a vertical finger axis gravity cannot define a roll baseline.
            if (upright.sqrMagnitude < .01f || normal.sqrMagnitude < .01f) return false;
            upright = upright.normalized; normal = normal.normalized;
            float signed = (float)(Math.Atan2(Vector3.Dot(forward,Vector3.Cross(upright,normal)),Vector3.Dot(upright,normal))*180/Math.PI);
            degrees = signed * (left ? 1 : -1);
            return true;
        }
        public bool Advance(bool tracked, Vector3 forward, Vector3 dorsal, bool left)
        {
            if (!tracked) { Reset(); return false; }
            if (!TryDegrees(forward,dorsal,left,out var degrees)) { Visible = false; reenter = true; return false; }
            float inset = !Visible && reenter ? ReentryInsetDegrees : 0;
            Visible = degrees >= MinimumDegrees + inset - .0001f && degrees <= MaximumDegrees - inset + .0001f;
            if (!Visible) reenter = true;
            return Visible;
        }
    }
}
