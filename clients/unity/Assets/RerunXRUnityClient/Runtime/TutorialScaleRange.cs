using System;
using UnityEngine;
namespace RerunXR.Presentation
{
    public static class TutorialScaleRange
    {
        public static float Clamp(float requested,float reference)
        {
            if(!(reference>0)||float.IsInfinity(reference))throw new ArgumentOutOfRangeException(nameof(reference));
            if(!(requested>0)||float.IsInfinity(requested))throw new ArgumentOutOfRangeException(nameof(requested));
            // Tutorial completion observes the gesture; it never changes its result.
            return requested;
        }
    }
}
