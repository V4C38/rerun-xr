using System;

namespace RerunXR.Client
{
    /// <summary>Local rendering budget; never changes source clocks or delivery rates.</summary>
    public sealed class RenderBudgetPolicy
    {
        readonly int ceiling, floor;
        double last = double.NaN, over = double.NaN, under = double.NaN;
        public int Points { get; private set; }
        public bool Reduced => Points < ceiling;
        public float ResolutionScale => ceiling==0?.9f:Math.Max(.7f,.9f*(float)Math.Sqrt((double)Points/ceiling));
        public bool HasTiming { get; private set; }
        public RenderBudgetPolicy(int configuredPoints)
        {
            if (configuredPoints < 0) throw new ArgumentOutOfRangeException(nameof(configuredPoints));
            ceiling = Math.Min(configuredPoints, 750000);
            floor = Math.Min(ceiling, 250000);
            Points = ceiling;
        }
        public void Reset() { Points = ceiling; last = over = under = double.NaN; HasTiming = false; }
        public void Observe(double now, double cpuMs, double gpuMs, double refreshHz, bool active, double frameIntervalMs=0)
        {
            if (!Finite(now) || now < 0) throw new ArgumentOutOfRangeException(nameof(now));
            bool fresh = double.IsNaN(last) || now - last <= 2;
            if (!active || !Finite(refreshHz) || refreshHz <= 0 || (!Finite(gpuMs) || gpuMs <= 0) && (!Finite(cpuMs) || cpuMs <= 0) && (!Finite(frameIntervalMs) || frameIntervalMs <= 0))
            { HasTiming = false; over = under = double.NaN; last = now; return; }
            // CPU timing can be unavailable on a driver that still supplies XR GPU time.
            bool hasGpu=Finite(gpuMs)&&gpuMs>0;
            double work = Math.Max(Finite(cpuMs) && cpuMs > 0 ? cpuMs : 0, hasGpu?gpuMs:0);
            // Some PICO Vulkan runtimes expose no Unity GPU counter. Actual frame
            // cadence can still reveal missed display deadlines; keep pacing headroom
            // out of the overload band and never infer GPU headroom from this fallback.
            if(!hasGpu&&Finite(frameIntervalMs)&&frameIntervalMs>0)work=Math.Max(work,frameIntervalMs*.8);
            if (!fresh || (!double.IsNaN(last) && now < last)) over = under = double.NaN;
            last = now; HasTiming = true;
            double pressure = work * refreshHz / 1000;
            if (pressure > .9)
            {
                under = double.NaN; if (double.IsNaN(over)) over = now;
                if (now - over >= 2) { Points = Math.Max(floor, (int)(Points * .8)); over = now; }
            }
            else if (hasGpu && pressure < .65)
            {
                over = double.NaN; if (double.IsNaN(under)) under = now;
                if (now - under >= 10) { Points = Math.Min(ceiling, Points + 50000); under = now; }
            }
            else over = under = double.NaN;
        }
        static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
