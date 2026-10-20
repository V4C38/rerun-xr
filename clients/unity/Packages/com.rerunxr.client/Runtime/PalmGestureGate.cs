using System;
namespace RerunXR.Client
{
    /// <summary>Continuous facing debounce, independent of XR sampling or frame rate.</summary>
    public sealed class PalmGestureGate
    {
        public bool Visible {get;private set;}
        bool candidate;
        double since,last=double.NegativeInfinity;
        public void Reset(){Visible=false;candidate=false;since=0;last=double.NegativeInfinity;}
        public bool Update(bool facing,bool tracked,double now,double openDelay=.28,double closeDelay=.08)
        {
            if(double.IsNaN(now)||double.IsInfinity(now))throw new ArgumentOutOfRangeException(nameof(now));
            if(now<last)Reset();last=now;
            if(!tracked){Reset();last=now;return false;}
            if(facing!=candidate){candidate=facing;since=now;}
            if(candidate!=Visible && now-since>=(candidate?Math.Max(0,openDelay):Math.Max(0,closeDelay)))Visible=candidate;
            return Visible;
        }
    }
}
