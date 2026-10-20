#nullable enable
using System;
using System.IO;

namespace RerunXR.Client
{
    public sealed class TimelineDefinition
    {
        public string name = "";
        public string time_type = "";
        public long[] range = Array.Empty<long>();
        public double playback_rate;
        public TimelineRange Bounds
        {
            get
            {
                if (range == null || range.Length != 2) throw new InvalidDataException("Timeline range needs two endpoints");
                return new TimelineRange(range[0], range[1]);
            }
        }
    }

    /// <summary>Maps a UI fraction to authoritative i64 time without rounding the epoch to a double.</summary>
    public readonly struct TimelineRange
    {
        public long Start { get; }
        public long End { get; }
        public TimelineRange(long start, long end)
        {
            if (end < start) throw new InvalidDataException("Timeline range is reversed");
            Start = start; End = end;
        }
        public long AtFraction(double fraction)
        {
            if (double.IsNaN(fraction) || double.IsInfinity(fraction)) throw new InvalidDataException("Invalid timeline fraction");
            var unit = (decimal)Math.Max(0, Math.Min(1, fraction));
            return checked((long)decimal.Round(Start + ((decimal)End - Start) * unit, 0, MidpointRounding.AwayFromZero));
        }
        public double Fraction(long time) => End == Start ? 0 :
            (double)Math.Max(0, Math.Min(1, ((decimal)time - Start) / ((decimal)End - Start)));
        public long Step(long time, int direction)
        {
            var step = Math.Max(1, decimal.Floor(((decimal)End - Start) / 20));
            return (long)Math.Max(Start, Math.Min(End, (decimal)time + Math.Sign(direction) * step));
        }
    }
}
