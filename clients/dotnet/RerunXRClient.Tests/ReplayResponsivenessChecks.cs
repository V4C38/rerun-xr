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
        lane.CommandCompleted(last.Id);Check(lane.Busy,"Command completion falsely completed presentation");lane.ObserveAccepted("log_time",20,1);lane.ObservePresented("other",1);Check(lane.Requested.HasValue,"Wrong timeline completed request");
        lane.ObservePresented("log_time",1);Check(!lane.Requested.HasValue,"Presentation not acknowledged");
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
        lane.Enqueue("a",10,true);Check(lane.TryDispatch(0,out var skipped,40),"Skipped-scene target missing");
        lane.ObserveAccepted("a",10,40);lane.ObserveAccepted("other",10,41);lane.ObservePresented("a",42);lane.CommandCompleted(skipped.Id);
        Check(lane.Busy,"Old or wrong-timeline acceptance completed seek");
        lane.ObserveAccepted("a",10,43);lane.ObserveAccepted("a",11,44);lane.ObservePresented("a",44);
        Check(!lane.Busy&&!lane.Requested.HasValue,"Later coherent scene lost exact acceptance receipt");
        lane.Enqueue("a",20,true);lane.TryDispatch(1,out var early,44);lane.ObserveAccepted("a",20,45);lane.ObservePresented("a",45);
        Check(lane.Busy,"Presentation completed unfinished command");lane.CommandCompleted(early.Id);Check(!lane.Busy,"Early presentation receipt lost");
        lane.Enqueue("a",30,true);lane.TryDispatch(2,out var orphan,45);lane.Reset(true);lane.CommandCompleted(orphan.Id);Check(!lane.Busy,"Reset orphan retained presentation obligation");
        lane.Reset();lane.Enqueue("a",1,true,true);lane.TryDispatch(0,out var playSeek,0);lane.Enqueue("a",2,true,false);
        Check(lane.PlayingIntent==true,"New preview forgot pre-gesture playing intent");lane.CommandCompleted(playSeek.Id);
        Check(!lane.TryTakePlaybackIntent(out _),"Obsolete preview resumed playback");lane.TryDispatch(1,out var finalSeek,1);
        lane.SetPlayingIntent(false);Check(lane.PlayingIntent==false,"Pause during seek lost");lane.SetPlayingIntent(true);
        lane.ObserveAccepted("a",2,2);lane.ObservePresented("a",2);Check(!lane.TryTakePlaybackIntent(out _),"Play overtook pending command");
        lane.CommandCompleted(finalSeek.Id);Check(lane.TryTakePlaybackIntent(out var resume)&&resume,"Play during pending seek did not resume final coherent target");
        Check(!lane.TryTakePlaybackIntent(out _),"Playback completion consumed twice");lane.Enqueue("a",3,true,true);lane.TryDispatch(2,out var failed,2);lane.Complete(failed.Id,true);
        Check(!lane.PlayingIntent.HasValue&&!lane.TryTakePlaybackIntent(out _),"Failed seek resumed playback");
        lane.Enqueue("a",4,true,true);lane.TryDispatch(3,out var stepped,3);lane.Reset(true);lane.CommandCompleted(stepped.Id);lane.ObserveAccepted("a",4,4);lane.ObservePresented("a",4);
        Check(!lane.Requested.HasValue&&!lane.PlayingIntent.HasValue&&!lane.TryTakePlaybackIntent(out _),"Step/reset retained obsolete seek auto-resume");
        lane.Enqueue("other-clock",0,true,true);lane.SetPlayingIntent(false);lane.TryDispatch(4,out var switched,4);lane.CommandCompleted(switched.Id);lane.ObserveAccepted("other-clock",0,5);lane.ObservePresented("other-clock",5);
        Check(lane.TryTakePlaybackIntent(out var switchPlaying)&&!switchPlaying,"Explicit paused timeline switch inherited playback");
        var barrier=new SceneAcceptanceBarrier();barrier.Begin("a",10,50);barrier.Observe("a",10,51);barrier.Observe("a",11,52);
        Check(barrier.Covers("a",52)&&!barrier.Covers("other",52)&&!barrier.Covers("a",50),"Point acceptance barrier lost receipt or crossed timeline");
        var viewport=new TimelineViewport();viewport.Reset(new TimelineRange(long.MinValue,long.MaxValue));
        viewport.Zoom(true,0);Check(viewport.Visible.Start<0&&viewport.Visible.End>0,"Extreme range zoom overflow");
        viewport.Reset(new TimelineRange(100,200));viewport.Fit(120,160);viewport.Pan(1);
        Check(viewport.Visible.Start==140&&viewport.Visible.End==180,"Pan changed span");
        viewport.Zoom(false,160);Check(viewport.Visible.End-viewport.Visible.Start==80,"Zoom scale wrong");
        viewport.Pan(1);Check(viewport.Visible.End==200,"Pan escaped full bounds");
        viewport.Reset(new TimelineRange(7,7));viewport.Zoom(true,7);viewport.Pan(1);Check(viewport.Visible.Start==7&&viewport.Visible.End==7,"Static range invalid");
        var changes=new SceneChanges();
        var entity=new SceneEntity{entity_idx=7,kind="mesh",blob_ids=new ulong[]{11},resource_blob_ids=new ulong[]{12},Parameters=new Newtonsoft.Json.Linq.JObject{["row_id"]="18446744073709551614"}};
        changes.Apply(new[]{entity});var demand=changes.Resources("mesh");
        var same=Newtonsoft.Json.Linq.JObject.FromObject(entity).ToObject<SceneEntity>()!;
        changes.Apply(new[]{same});Check(!changes.Changed("mesh")&&ReferenceEquals(demand,changes.Resources("mesh")),"Unchanged entity rebuilt immutable renderer demands");
        var moved=Newtonsoft.Json.Linq.JObject.FromObject(entity).ToObject<SceneEntity>()!;moved.pos[0]=3;
        changes.Apply(new[]{moved});Check(changes.Changed("mesh")&&ReferenceEquals(demand,changes.Resources("mesh")),"Transform update lost or rebuilt unchanged geometry");
        var dependency=Newtonsoft.Json.Linq.JObject.FromObject(moved).ToObject<SceneEntity>()!;dependency.resource_blob_ids=new ulong[]{13};
        changes.Apply(new[]{dependency});Check(changes.Changed("mesh"),"Dependency change disappeared from change set");
        dependency=Newtonsoft.Json.Linq.JObject.FromObject(dependency).ToObject<SceneEntity>()!;dependency.Parameters["row_id"]="18446744073709551615";
        changes.Apply(new[]{dependency});Check(changes.Changed("mesh"),"Original unsigned row identity change disappeared");
        changes.Apply(Array.Empty<SceneEntity>());Check(changes.Changed("mesh")&&changes.Resources("mesh").Length==0,"Clear retained old renderer membership");
        changes.Apply(new[]{entity});Check(changes.Changed("mesh")&&changes.Resources("mesh").Single()==11,"Replacement after clear lost its dependencies");
        foreach(var kind in new[]{"meshes","points"})
        {
            var golden=Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText("tests/fixtures/"+kind+".json"));
            var bytes=Convert.FromHexString((string)golden["frame_hex"]!);
            object parsed=kind=="meshes"?MeshTile.ReadImmutable(bytes):PointTile.ReadImmutable(bytes);
            Check(ReferenceEquals(parsed,kind=="meshes"?(object)MeshTile.ReadImmutable(bytes):PointTile.ReadImmutable(bytes)),"Immutable geometry parsed repeatedly");
            var invalid=(byte[])bytes.Clone();invalid[0]=0;
            try{if(kind=="meshes")MeshTile.ReadImmutable(invalid);else PointTile.ReadImmutable(invalid);throw new Exception("Payload validation reused an ID across different arrays");}catch(InvalidDataException){}
        }
        ReplayTrace.Enable(false);ReplayTrace.Record(ReplayStage.Input);Check(ReplayTrace.Snapshot().Length==0,"Disabled tracing retained events");
        ReplayTrace.Enable(true);
        Parallel.For(0,10000,i=>ReplayTrace.Record(ReplayStage.Input,request:i,cursor:long.MaxValue-i));
        var events=ReplayTrace.Snapshot();Check(events.Length==8192&&ReplayTrace.Dropped==1808,"Trace unbounded or drop count wrong");
        Check(events.Zip(events.Skip(1),(a,b)=>b.Sequence==a.Sequence+1&&b.Ticks>=a.Ticks).All(v=>v),"Trace ordering torn");ReplayTrace.Enable(false);
        Console.WriteLine("PASS: bounded seek lane, exact final release, stationary dedup, failure/context reset, exact viewport and concurrent bounded trace");
    }
}
