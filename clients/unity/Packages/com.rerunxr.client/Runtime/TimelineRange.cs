#nullable enable
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client
{
    public sealed class TimelineDefinition
    {
        public string name = "";
        public string time_type = "";
        public long[] range = Array.Empty<long>();
        public double playback_rate;
        public NavigationClock? navigation;
        public bool IsNavigation=>navigation!=null;
        public sealed class NavigationClock {public string kind="",source="",label="";public bool playback,stepping;}
        public static void ValidateNavigationToken(JToken value){var navigation=value["navigation"];if(navigation==null||navigation.Type==JTokenType.Null)return;if(!(navigation is JObject n)||n["kind"]?.Type!=JTokenType.String||n["source"]?.Type!=JTokenType.String||n["label"]?.Type!=JTokenType.String||n["playback"]?.Type!=JTokenType.Boolean||n["stepping"]?.Type!=JTokenType.Boolean)throw new InvalidDataException("Invalid derived navigation clock metadata");if(!(value["range"]is JArray r)||r.Count!=2||r.Any(t=>t.Type!=JTokenType.Integer)||value["playback_rate"]?.Type!=JTokenType.Integer)throw new InvalidDataException("Static navigation numeric metadata must be exact integers");}

        public TimelineRange Bounds
        {
            get
            {
                if (range == null || range.Length != 2) throw new InvalidDataException("Timeline range needs two endpoints");
                if(navigation!=null&&(name!="@static_navigation"||time_type!="sequence"||range[0]!=0||range[1]!=0||playback_rate!=0||navigation.kind!="static"||navigation.source!="derived_ui"||string.IsNullOrEmpty(navigation.label)||navigation.label.Length>256||navigation.playback||navigation.stepping))throw new InvalidDataException("Navigation clock must be explicitly derived/static with no playback or stepping");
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
