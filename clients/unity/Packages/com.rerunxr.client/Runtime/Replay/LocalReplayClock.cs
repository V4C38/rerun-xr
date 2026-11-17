#nullable enable
using System;
using System.Diagnostics;
using System.IO;

namespace RerunXR.Client.Replay
{
    public interface IReplayTimeSource
    {
        long Ticks { get; }
        long Frequency { get; }
    }

    public sealed class MonotonicReplayTimeSource : IReplayTimeSource
    {
        public long Ticks => Stopwatch.GetTimestamp();
        public long Frequency => Stopwatch.Frequency;
    }

    /// <summary>Exact source cursor anchored to injected monotonic time. No server epoch or sleeps.</summary>
    public sealed class LocalReplayClock
    {
        readonly IReplayTimeSource time;
        readonly bool temporal, navigable;
        long anchorTicks, anchorCursor;
        int speedHalves = 2;
        bool playing;
        public TimelineRange Bounds { get; }
        public double Speed => speedHalves / 2.0;
        public bool Playing { get { _ = Cursor; return playing; } }
        internal void Sample(out long cursor,out bool isPlaying){cursor=Cursor;isPlaying=playing;}

        public LocalReplayClock(TimelineDefinition timeline, IReplayTimeSource time)
        {
            this.time = time ?? throw new ArgumentNullException(nameof(time));
            if (time.Frequency <= 0) throw new ArgumentException("Invalid monotonic clock frequency");
            Bounds = timeline.Bounds;
            if (timeline.time_type != "temporal" && timeline.time_type != "sequence") throw new InvalidDataException("Unknown clock type");
            temporal = timeline.time_type == "temporal";
            navigable = !timeline.IsNavigation;
            anchorCursor = Bounds.Start;
            anchorTicks = time.Ticks;
        }

        public long Cursor
        {
            get
            {
                if (!playing) return anchorCursor;
                decimal elapsed = Math.Max(0m, (decimal)time.Ticks - anchorTicks);
                // Scale after the end check so even full-range ticks at 10x cannot overflow decimal.
                decimal advance = elapsed * (temporal ? 1000000000m : 30m) / time.Frequency;
                if (advance >= ((decimal)Bounds.End - anchorCursor) * 2 / speedHalves)
                {
                    anchorCursor = Bounds.End;
                    anchorTicks = time.Ticks;
                    playing = false;
                    return anchorCursor;
                }
                return checked((long)(anchorCursor + decimal.Floor(advance * speedHalves / 2)));
            }
        }

        /// <summary>Continuous display position; authoritative sample/query cursors remain integers.</summary>
        public decimal PresentationCursor
        {
            get
            {
                long cursor=Cursor;
                if(!playing)return cursor;
                decimal elapsed=Math.Max(0m,(decimal)time.Ticks-anchorTicks);
                decimal advance=elapsed*(temporal?1000000000m:30m)/time.Frequency;
                if(advance>=((decimal)Bounds.End-anchorCursor)*2/speedHalves)return Bounds.End;
                return anchorCursor+advance*speedHalves/2;
            }
        }

        public void Seek(long target)
        {
            if (target < Bounds.Start || target > Bounds.End) throw new ArgumentOutOfRangeException(nameof(target));
            anchorCursor = target;
            anchorTicks = time.Ticks;
            if (target == Bounds.End) playing = false;
        }

        public void SetPlaying(bool value)
        {
            if (value && !navigable) throw new InvalidOperationException("Static navigation cannot play");
            Reanchor();
            playing = value && anchorCursor < Bounds.End;
        }

        public void SetSpeed(double speed)
        {
            if (!PlaybackRates.IsSupported(speed)) throw new ArgumentOutOfRangeException(nameof(speed));
            if (!navigable && speed != 1) throw new InvalidOperationException("Static navigation has fixed speed1");
            Reanchor();
            speedHalves = (int)(speed * 2);
        }

        /// <summary>Buffering freezes source time at the last coherent presented cursor.</summary>
        public void BufferAt(long presentedCursor)
        {
            Seek(presentedCursor);
            playing = false;
        }

        public void Suspend() => SetPlaying(false);
        void Reanchor() { anchorCursor = Cursor; anchorTicks = time.Ticks; }
    }
}
