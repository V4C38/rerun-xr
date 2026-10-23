#nullable enable
using System;

namespace RerunXR.Client
{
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
        double nextPreview;
        public Target? Requested => requested;
        public bool Busy => active.HasValue;
        public bool Pending => pending.HasValue;
        public bool Enqueue(string timeline,long cursor,bool immediate=false)
        {
            if(string.IsNullOrEmpty(timeline))throw new ArgumentException("Timeline required",nameof(timeline));
            if(!immediate && lastTarget.HasValue && lastTarget.Value.Timeline==timeline && lastTarget.Value.Cursor==cursor)return false;
            lastTarget=requested=pending=new Target(++sequence,timeline,cursor);urgent|=immediate;
            if(immediate&&commandReady){active=null;commandReady=false;}return true;
        }
        public void FinishGesture(){if(pending.HasValue){urgent=true;if(commandReady){active=null;commandReady=false;}}}
        public void CommandCompleted(long id)
        {
            if(active?.Id!=id)return;
            if(urgent&&pending.HasValue){active=null;commandReady=false;}else commandReady=true;
        }
        public bool TryDispatch(double now,out Target target)
        {
            target=default;
            if(active.HasValue||!pending.HasValue||(!urgent&&now<nextPreview))return false;
            target=pending.Value;active=target;commandReady=false;pending=null;urgent=false;nextPreview=now+.1;return true;
        }
        public void Complete(long id,bool failed=false)
        {
            if(active?.Id!=id)return;active=null;commandReady=false;
            if(failed&&requested?.Id==id){requested=null;lastTarget=null;}
        }
        public void ObservePresented(string timeline,long cursor)
        {
            if(commandReady&&active.HasValue&&active.Value.Timeline==timeline&&active.Value.Cursor==cursor){
                long id=active.Value.Id;active=null;commandReady=false;
                if(requested?.Id==id&&!pending.HasValue)requested=null;
            }
        }
        public void Reset(bool keepActive=false){pending=requested=lastTarget=null;if(!keepActive||commandReady){active=null;commandReady=false;}urgent=false;nextPreview=0;}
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
