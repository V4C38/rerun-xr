using System;

namespace RerunXR.Client
{
    /// <summary>Analytic critically damped spring; retargeting preserves velocity.</summary>
    public sealed class Spring
    {
        public double Value, Velocity, Target;
        public Spring(double value = 0) { Value = Target = value; }
        public void Step(double seconds, double response)
        {
            if (seconds <= 0) return;
            var omega = 6.0 / Math.Max(0.001, response);
            var offset = Value - Target;
            var c = Velocity + omega * offset;
            var decay = Math.Exp(-omega * seconds);
            Value = Target + (offset + c * seconds) * decay;
            Velocity = (Velocity - omega * c * seconds) * decay;
        }
        public bool AtRest => Math.Abs(Value - Target) < 0.001 && Math.Abs(Velocity) < 0.001;
    }
}
