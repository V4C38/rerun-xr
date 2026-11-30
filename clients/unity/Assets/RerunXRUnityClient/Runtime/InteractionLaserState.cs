using UnityEngine;
namespace RerunXR.Presentation
{
    // Visual-only intent gate. The chest is estimated 10cm behind the HMD, so
    // 25/20cm ahead of the HMD represents 35/30cm of forward reach.
    // The eye-relative vertical band rejects lap poses without assuming floor height.
    public sealed class HandLaserExtensionState
    {
        public const float EnterForwardMeters = .25f;
        public const float ExitForwardMeters = .20f;
        public const float EnterMaxBelowEyesMeters = .50f;
        public const float ExitMaxBelowEyesMeters = .56f;
        public bool Extended { get; private set; }
        public void Reset() => Extended = false;
        public bool Advance(bool tracked, float forwardMeters, float belowEyesMeters, bool handRayCaptured)
        {
            if (!tracked) { Reset(); return false; }
            if (handRayCaptured) return true;
            Extended = forwardMeters >= (Extended ? ExitForwardMeters : EnterForwardMeters) &&
                belowEyesMeters <= (Extended ? ExitMaxBelowEyesMeters : EnterMaxBelowEyesMeters);
            return Extended;
        }
    }

    // The current hit (or a live capture anchor) owns visibility. Empty space
    // never inherits a previous hit. Retain only the authored appearance animation.
    public sealed class InteractionLaserState
    {
        public const float AnimationSeconds = .125f;
        public float Visibility { get; private set; }
        public float Distance { get; private set; }
        double previous = double.NaN;
        public void Reset() { Visibility = 0; Distance = 0; previous = double.NaN; }
        public void Advance(double now, bool tracked, bool hit, float distance)
        {
            if (!tracked || !hit || !float.IsFinite(distance) || distance < 0) { Reset(); return; }
            double before = double.IsNaN(previous) || now < previous ? now : previous;
            previous = now; Distance = distance;
            Visibility = Mathf.MoveTowards(Visibility, 1, (float)(now - before) / AnimationSeconds);
        }
    }
}
