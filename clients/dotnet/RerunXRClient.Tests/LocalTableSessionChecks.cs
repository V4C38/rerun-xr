using System.Text;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Client.Packages;

static class LocalTableSessionChecks
{
    sealed class DelayedStore : IPackageStore
    {
        readonly IPackageStore inner;
        internal bool Block;
        internal TaskCompletionSource<bool> Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public PackageManifest Manifest=>inner.Manifest;
        internal DelayedStore(IPackageStore inner){this.inner=inner;}
        public async Task<byte[]> ReadAsync(uint id,ulong offset,int length,CancellationToken ct)
        {
            if(Block&&Manifest.Files[id].Path.StartsWith("components/",StringComparison.Ordinal))
            {
                Entered.TrySetResult(true);
                await Task.Delay(Timeout.Infinite,ct);
            }
            return await inner.ReadAsync(id,offset,length,ct);
        }
        public void Dispose(){}
    }
    static void Check(bool value,string reason){if(!value)throw new Exception(reason);}
    static JObject Controls(string? timeline=null,bool latest=false)=>new(){["timeline"]=timeline,["range"]=null,["not_null"]=null,["latest_at"]=latest,["auto_scroll"]=false,["select"]=null,["entity_order"]=new JArray()};
    static JObject Window()=>new(){["anchor"]=null,["direction"]="after",["rows"]=12,["column_offset"]=0,["columns"]=5};
    static async Task Canceled(Task work){try{await work;throw new Exception("Obsolete table query succeeded");}catch(OperationCanceledException){}}
    public static async Task Run(string path)
    {
        var bytes=File.ReadAllBytes(Path.Combine(path,"manifest.json"));
        var metadata=PackageManifest.ParseObject(bytes);
        var manifest=new PackageManifest(bytes,new HashSet<string>(metadata["required_features"]!.Values<string>()!));
        using var disk=new LocalPackageStore(path,manifest);using var store=new DelayedStore(disk);
        using var session=new RerunXRSession();
        await session.OpenLocalAsync(store,default,allowDiagnostics:true);session.MarkPresented(session.SceneRevision);
        var entity=session.Scene.Representations.First(e=>e.kind=="table");
        var descriptor=TablePanel.Read(entity.view_id,entity.entity_idx,(JObject)entity.Parameters["table"]!);
        TablePage? page=null;int published=0,failed=0;session.TableReceived+=p=>{page=p;published++;};session.TableFailed+=(_,_,_)=>failed++;
        ulong id=1;await session.RequestTableAsync(entity.view_id,id,descriptor.Epoch,Window(),Controls(),default);
        Check(page!=null&&page.RequestId==id,"Local table request did not publish its typed page");
        long scene=session.SceneRevision,presented=session.PresentedRevision,cursor=session.Timeline.Current.t;
        await session.RequestTableAsync(entity.view_id,++id,descriptor.Epoch,Window(),Controls(latest:true),default);
        await session.RequestTableAsync(entity.view_id,++id,descriptor.Epoch,Window(),null,default);
        Check((bool)page!.Query["latest_at"]!,"Successful local controls were not reused");
        // Production TableReceived handlers may synchronously dispatch their queued successor.
        Task? reentrant=null;ulong trigger=++id,successor=++id;
        void QueueSuccessor(TablePage value){if(value.RequestId==trigger)reentrant=session.RequestTableAsync(entity.view_id,successor,descriptor.Epoch,Window(),null,default);}
        session.TableReceived+=QueueSuccessor;
        await session.RequestTableAsync(entity.view_id,trigger,descriptor.Epoch,Window(),Controls(latest:false),default);
        Check(reentrant!=null,"Table publication did not enter the queued callback");await reentrant!;
        session.TableReceived-=QueueSuccessor;
        Check(page!.RequestId==successor&&!(bool)page.Query["latest_at"]!,"Reentrant successor inherited stale controls");
        await session.RequestTableAsync(entity.view_id,++id,descriptor.Epoch,Window(),Controls(latest:true),default);
        var previous=page;
        try{await session.RequestTableAsync(entity.view_id,++id,descriptor.Epoch,Window(),Controls("missing-prepared-timeline"),default);throw new Exception("Unknown table timeline succeeded");}catch(ArgumentException){}
        Check(ReferenceEquals(page,previous)&&failed==1,"Failed query replaced its previous valid page");
        await session.RequestTableAsync(entity.view_id,++id,descriptor.Epoch,Window(),null,default);
        Check((bool)page!.Query["latest_at"]!,"Failed controls replaced committed controls");
        var burst=new List<Task>();for(int i=0;i<100;i++)burst.Add(session.RequestTableAsync(entity.view_id,++id,descriptor.Epoch,Window(),Controls(latest:i==99),default));
        foreach(var task in burst){try{await task;}catch(OperationCanceledException){}}
        Check(page!.RequestId==id&&(bool)page.Query["latest_at"]!,"Final superseding local table request was lost");
        Check(session.SceneRevision==scene&&session.PresentedRevision==presented&&session.Timeline.Current.t==cursor,"Table navigation changed playback scene/cursor");
        Check(session.Hello==null&&TransportTestAccess.Get(session)==null,"Local tables created network transport");

        store.Block=true;store.Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending=session.RequestTableAsync(entity.view_id,++id,descriptor.Epoch,Window(),Controls(),default);
        await store.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        int before=published;session.SetLocalSuspended(true);await Canceled(pending);
        Check(published==before,"Suspended table query published late");
        await Canceled(session.RequestTableAsync(entity.view_id,++id,descriptor.Epoch,Window(),Controls(),default));
        store.Block=false;session.SetLocalSuspended(false);

        var all=session.SubscribedViews.ToArray();await session.SetViewsAsync(all.Where(v=>v!=entity.view_id),default);session.MarkPresented(session.SceneRevision);
        try{await session.RequestTableAsync(entity.view_id,++id,descriptor.Epoch,Window(),Controls(),default);throw new Exception("Hidden table request succeeded");}catch(ArgumentException){}
        await session.SetViewsAsync(all,default);session.MarkPresented(session.SceneRevision);
        await session.RequestTableAsync(entity.view_id,++id,descriptor.Epoch,Window(),Controls(),default);
        Check(page!.RequestId==id,"Reopened table lost its request sequence");

        store.Block=true;store.Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);
        pending=session.RequestTableAsync(entity.view_id,++id,descriptor.Epoch,Window(),Controls(),default);
        await store.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));before=published;
        await session.SeekAsync(session.ActiveTimeline!.name,cursor,default,false);session.MarkPresented(session.SceneRevision);
        await Canceled(pending);Check(published==before,"Pre-seek local query published into a new navigation context");
        store.Block=false;
        await session.StopLocalQueriesAsync();
        Check(disk.ReservedReadBytes==0,"Table shutdown retained file-read reservations");
        Console.WriteLine("PASS: local table facade controls, rollback, 100-request supersession, suspension, hide/reopen, stale navigation, no sockets and shutdown");
    }
}
