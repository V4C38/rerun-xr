using RerunXR.Client;

static class ReplayResponsivenessChecks
{
    static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    public static void Run()
    {
        var lane=new TimelineSeekRequests();
        Check(lane.Enqueue("log_time",long.MaxValue-8,true),"Click missing");
        Check(lane.TryDispatch(0,out var first),"Click was throttled");
        for(int i=0;i<60;i++)Check(!lane.Enqueue("log_time",long.MaxValue-8),"Stationary hold duplicated seek");
        lane.Enqueue("log_time",10);lane.Enqueue("log_time",20);lane.FinishGesture();
        Check(!lane.TryDispatch(.01,out _),"Concurrent preparation admitted");
        lane.Complete(first.Id);
        Check(lane.TryDispatch(.01,out var last)&&last.Cursor==20,"Release delayed or obsolete target queued");
        lane.CommandCompleted(last.Id);Check(lane.Busy,"Command completion falsely completed presentation");lane.ObservePresented("other",20);Check(lane.Requested.HasValue,"Wrong timeline completed request");
        lane.ObservePresented("log_time",20);Check(!lane.Requested.HasValue,"Presentation not acknowledged");
        Check(!lane.Enqueue("log_time",20),"Held target repeated after presentation");
        Check(lane.Enqueue("log_time",20,true),"New click could not repeat target");
        lane.Reset();Check(!lane.Pending&&!lane.Busy&&!lane.Requested.HasValue,"Context reset retained work");
        lane.Enqueue("a",1);Check(lane.TryDispatch(0,out var error),"Request missing");lane.Complete(error.Id,true);
        Check(lane.Enqueue("a",1),"Failure prevented retry");
        Check(lane.TryDispatch(1,out var prior),"Retry missing");lane.Reset(true);lane.Enqueue("b",2,true);
        Check(!lane.TryDispatch(2,out _),"Context change queued concurrent host sends");lane.Complete(prior.Id);
        Check(lane.TryDispatch(2,out var current)&&current.Cursor==2,"Context change lost latest target");lane.Reset();
        lane.Enqueue("a",1,true);Check(lane.TryDispatch(0,out var staging),"Staging request missing");lane.Enqueue("a",2);lane.CommandCompleted(staging.Id);
        Check(!lane.TryDispatch(1,out _),"Preview superseded useful in-progress presentation");lane.FinishGesture();
        Check(lane.TryDispatch(1,out var released)&&released.Cursor==2,"Final release waited on obsolete staging");lane.Reset();
        var viewport=new TimelineViewport();viewport.Reset(new TimelineRange(long.MinValue,long.MaxValue));
        viewport.Zoom(true,0);Check(viewport.Visible.Start<0&&viewport.Visible.End>0,"Extreme range zoom overflow");
        viewport.Reset(new TimelineRange(100,200));viewport.Fit(120,160);viewport.Pan(1);
        Check(viewport.Visible.Start==140&&viewport.Visible.End==180,"Pan changed span");
        viewport.Zoom(false,160);Check(viewport.Visible.End-viewport.Visible.Start==80,"Zoom scale wrong");
        viewport.Pan(1);Check(viewport.Visible.End==200,"Pan escaped full bounds");
        viewport.Reset(new TimelineRange(7,7));viewport.Zoom(true,7);viewport.Pan(1);Check(viewport.Visible.Start==7&&viewport.Visible.End==7,"Static range invalid");
        ReplayTrace.Enable(false);ReplayTrace.Record(ReplayStage.Input);Check(ReplayTrace.Snapshot().Length==0,"Disabled tracing retained events");
        ReplayTrace.Enable(true);
        Parallel.For(0,10000,i=>ReplayTrace.Record(ReplayStage.Input,request:i,cursor:long.MaxValue-i));
        var events=ReplayTrace.Snapshot();Check(events.Length==8192&&ReplayTrace.Dropped==1808,"Trace unbounded or drop count wrong");
        Check(events.Zip(events.Skip(1),(a,b)=>b.Sequence==a.Sequence+1&&b.Ticks>=a.Ticks).All(v=>v),"Trace ordering torn");ReplayTrace.Enable(false);
        Console.WriteLine("PASS: bounded seek lane, exact final release, stationary dedup, failure/context reset, exact viewport and concurrent bounded trace");
    }
}
