#nullable enable
using System;
using System.Globalization;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client
{
    public enum LinkedPlaybackMode { Paused, Playing, FollowLive }
    public readonly struct LinkedClock
    {
        public readonly string Group, StoreId, Timeline;
        public readonly ulong Revision;
        public readonly long Time;
        // Null means a desktop cursor observation. Playback is not observable there.
        public readonly LinkedPlaybackMode? Mode;
        public readonly double Speed;
        internal LinkedClock(string group, string store, string timeline, ulong revision, long time, LinkedPlaybackMode? mode, double speed)
        { Group=group; StoreId=store; Timeline=timeline; Revision=revision; Time=time; Mode=mode; Speed=speed; }
        public static LinkedClock Parse(JObject value)
        {
            string Text(string key,int max) { var token=value[key]; if(token?.Type!=JTokenType.String)throw new InvalidDataException("Missing link "+key);var text=(string)token!;if(text.Length==0||text.Length>max||text.IndexOf('\0')>=0)throw new InvalidDataException("Invalid link "+key);return text; }
            var group=Text("group",128);var store=Text("store_id",4096);var timeline=Text("timeline",1024);
            var revision=StrictJson.Unsigned64(value["revision"]);if(revision==0)throw new InvalidDataException("Invalid link revision");
            var timeToken=value["time"];if(timeToken?.Type!=JTokenType.Integer||!long.TryParse(timeToken.ToString(Formatting.None),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long time)||time==long.MinValue)throw new InvalidDataException("Invalid link time");
            LinkedPlaybackMode? mode=null;double speed=1;
            var playback=value["playback"];
            if(playback!=null&&playback.Type!=JTokenType.Null)
            {
                if(!(playback is JObject state)||state["mode"]?.Type!=JTokenType.String)throw new InvalidDataException("Invalid link playback");
                switch((string?)state["mode"]) { case "paused":mode=LinkedPlaybackMode.Paused;break;case "playing":mode=LinkedPlaybackMode.Playing;break;case "follow_live":mode=LinkedPlaybackMode.FollowLive;break;default:throw new InvalidDataException("Invalid linked playback mode"); }
                var rate=state["speed"];if(rate?.Type!=JTokenType.Integer&&rate?.Type!=JTokenType.Float)throw new InvalidDataException("Invalid linked speed");
                speed=(double)rate!;if(!PlaybackRates.IsSupported(speed))throw new InvalidDataException("Unsupported linked speed");
            }
            return new LinkedClock(group,store,timeline,revision,time,mode,speed);
        }
    }
    /// <summary>Authoritative source membership and globally monotonic link revisions; imports never send.</summary>
    public sealed class LinkedPlayback
    {
        string? store,timeline,group;ulong lastRevision;
        public LinkedClock? Current { get; private set; }
        public void SetSource(string storeId,string timelineName)
        {
            if(store==storeId&&timeline==timelineName)return;
            Leave();store=storeId;timeline=timelineName;
        }
        public void Leave() { group=null;Current=null; }
        public bool Join(JObject update)
        {
            var next=LinkedClock.Parse(update);
            if(next.StoreId!=store||next.Timeline!=timeline||next.Revision<lastRevision||next.Revision==lastRevision&&(!Current.HasValue||group!=next.Group))return false;
            if(next.Revision==lastRevision) { var current=Current!.Value;return current.Time==next.Time&&current.Mode==next.Mode&&current.Speed==next.Speed; }
            group=next.Group;lastRevision=next.Revision;Current=next;return true;
        }
        public bool Import(JObject update)
        {
            var next=LinkedClock.Parse(update);
            if(group==null||next.Group!=group||next.StoreId!=store||next.Timeline!=timeline||next.Revision<=lastRevision)return false;
            lastRevision=next.Revision;Current=next;return true;
        }
    }
}
