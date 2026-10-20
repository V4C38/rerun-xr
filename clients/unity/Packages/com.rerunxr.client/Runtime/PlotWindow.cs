using System;
namespace RerunXR.Client
{
    /// <summary>Exact timestamp window arithmetic; floating point is used only for normalized display.</summary>
    public sealed class PlotWindow
    {
        public long Start { get; private set; }
        public long End { get; private set; }
        public PlotWindow(long start, long end) { Set(start, end); }
        public void Set(long start, long end) { if (start > end) throw new ArgumentException("Reversed plot window"); Start = start; End = end; }
        public double Fraction(long time) => End == Start ? 0 : (double)(((decimal)time - Start) / ((decimal)End - Start));
        public void Zoom(double factor) {
            if (double.IsNaN(factor) || double.IsInfinity(factor) || factor <= 0) throw new ArgumentOutOfRangeException(nameof(factor));
            var center = ((decimal)Start + End) / 2;
            var half = Math.Max(1m, ((decimal)End - Start) * (decimal)factor / 2);
            Set(Clamp(center-half), Clamp(center+half));
        }
        public void Pan(double fraction) {
            if (double.IsNaN(fraction) || double.IsInfinity(fraction)) throw new ArgumentOutOfRangeException(nameof(fraction));
            var delta = decimal.Truncate(((decimal)End - Start) * (decimal)fraction);
            if ((decimal)End + delta > long.MaxValue) delta = (decimal)long.MaxValue-End;
            if ((decimal)Start + delta < long.MinValue) delta = (decimal)long.MinValue-Start;
            Set((long)(Start+delta), (long)(End+delta));
        }
        static long Clamp(decimal value) => (long)Math.Max(long.MinValue, Math.Min(long.MaxValue, value));
    }
}
