#nullable enable
using System;

namespace RerunXR.Client
{
    /// <summary>Latches an ordered acceptance receipt even when a later scene is rendered.</summary>
    public sealed class SceneAcceptanceBarrier
    {
        string? timeline;
        long? cursor, accepted;
        long baseline;
        public void Begin(string? name,long? target,long revision){timeline=name;cursor=target;baseline=revision;accepted=null;}
        public void Observe(string? name,long? time,long revision)
        {
            if(!accepted.HasValue&&revision>baseline&&(timeline==null||name==timeline)&&(!cursor.HasValue||time==cursor))accepted=revision;
        }
        public bool Covers(string? name,long revision)=>accepted.HasValue&&revision>=accepted.Value&&(timeline==null||name==timeline);
    }
    /// <summary>Owner-thread, latest-target seek lane. A command completion is not presentation.</summary>
    public sealed class TimelineSeekRequests
    {
        public readonly struct Target
        {
            public readonly long Id, Cursor;
            public readonly string Timeline;
            public Target(long id,string timeline,long cursor){Id=id;Timeline=timeline;Cursor=cursor;}
        }
        long sequence;
        Target? pending, active, requested, lastTarget;
        bool urgent,commandReady;
        readonly SceneAcceptanceBarrier acceptance=new SceneAcceptanceBarrier();
        string? presentedTimeline;
        long presentedRevision=-1;
        double nextPreview;
        bool? playingIntent, completedIntent;
        public bool? PlayingIntent=>playingIntent;
        public void SetPlayingIntent(bool playing){if(requested.HasValue||completedIntent.HasValue){playingIntent=playing;if(completedIntent.HasValue)completedIntent=playing;}}
        public bool TryTakePlaybackIntent(out bool playing){playing=completedIntent??false;if(!completedIntent.HasValue)return false;completedIntent=playingIntent=null;return true;}
        public Target? Requested => requested;
        public bool Busy => active.HasValue;
        public bool Pending => pending.HasValue;
        public bool Enqueue(string timeline,long cursor,bool immediate=false,bool playing=false)
        {
            if(string.IsNullOrEmpty(timeline))throw new ArgumentException("Timeline required",nameof(timeline));
            if(!immediate && lastTarget.HasValue && lastTarget.Value.Timeline==timeline && lastTarget.Value.Cursor==cursor)return false;
            if(!requested.HasValue)playingIntent=playingIntent??playing;completedIntent=null;
            lastTarget=requested=pending=new Target(++sequence,timeline,cursor);urgent|=immediate;
            if(immediate&&commandReady){active=null;commandReady=false;}return true;
        }
        public void FinishGesture(){if(pending.HasValue){urgent=true;if(commandReady){active=null;commandReady=false;}}}
        public void CommandCompleted(long id)
        {
            if(active?.Id!=id)return;
            if(urgent&&pending.HasValue){active=null;commandReady=false;}else {commandReady=true;FinishPresented();}
        }
        public bool TryDispatch(double now,out Target target,long afterRevision=-1)
        {
            target=default;
            if(active.HasValue||!pending.HasValue||(!urgent&&now<nextPreview))return false;
            target=pending.Value;acceptance.Begin(target.Timeline,target.Cursor,afterRevision);presentedRevision=-1;active=target;commandReady=false;pending=null;urgent=false;nextPreview=now+.1;return true;
        }
        public void Complete(long id,bool failed=false)
        {
            if(active?.Id!=id)return;active=null;commandReady=false;
            if(failed&&requested?.Id==id){requested=null;lastTarget=null;playingIntent=completedIntent=null;}
        }
        public void ObserveAccepted(string? timeline,long? cursor,long revision)=>acceptance.Observe(timeline,cursor,revision);
        public void ObservePresented(string? timeline,long revision)
        {
            presentedTimeline=timeline;presentedRevision=revision;FinishPresented();
        }
        void FinishPresented()
        {
            if(commandReady&&active.HasValue&&acceptance.Covers(presentedTimeline,presentedRevision)){
                long id=active.Value.Id;active=null;commandReady=false;
                if(requested?.Id==id&&!pending.HasValue){requested=null;completedIntent=playingIntent;}
            }
            // A context reset can preserve an in-flight send, but not its presentation obligation.
            else if(commandReady&&!requested.HasValue&&!pending.HasValue){active=null;commandReady=false;}
        }
        public void Reset(bool keepActive=false){playingIntent=completedIntent=null;pending=requested=lastTarget=null;if(!keepActive||commandReady){active=null;commandReady=false;}urgent=false;nextPreview=0;}
    }
    /// <summary>Exact i64 timeline navigation; viewport changes never issue replay commands.</summary>
    public sealed class TimelineViewport
    {
        public TimelineRange Full {get;private set;}
        public TimelineRange Visible {get;private set;}
        public void Reset(TimelineRange range){Full=Visible=range;}
        public void Fit(long start,long end){Set(start,end);}
        public void Zoom(bool inward,long center)
        {
            decimal width=(decimal)Visible.End-Visible.Start;
            width=inward?decimal.Floor(width/2):Math.Max(1,width*2);
            width=Math.Min((decimal)Full.End-Full.Start,width);
            center=Math.Max(Visible.Start,Math.Min(Visible.End,center));
            decimal fraction=Visible.End==Visible.Start?.5m:((decimal)center-Visible.Start)/((decimal)Visible.End-Visible.Start);
            Set((decimal)center-width*fraction,(decimal)center+width*(1-fraction));
        }
        public void Pan(int direction)
        {
            decimal delta=Math.Sign(direction)*Math.Max(1,decimal.Floor(((decimal)Visible.End-Visible.Start)/2));
            Set((decimal)Visible.Start+delta,(decimal)Visible.End+delta);
        }
        void Set(decimal start,decimal end)
        {
            decimal width=Math.Min((decimal)Full.End-Full.Start,Math.Max(0,end-start));
            start=Math.Max(Full.Start,Math.Min((decimal)Full.End-width,start));
            long lo=(long)decimal.Floor(start),hi=(long)decimal.Ceiling(start+width);
            Visible=new TimelineRange(lo,hi);
        }
    }
}
