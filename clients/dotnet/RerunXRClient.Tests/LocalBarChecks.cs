using System.Globalization;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Client.Packages;

static class LocalBarChecks
{
    static void Check(bool ok,string why){if(!ok)throw new Exception(why);}
    static long Time(JToken value)=>long.Parse(value.Value<string>()!,CultureInfo.InvariantCulture);
    sealed class Overlay:IPackageStore
    {
        readonly IPackageStore inner;readonly uint file;readonly byte[] bytes;
        public PackageManifest Manifest{get;}
        public Overlay(IPackageStore inner,string path,JObject value){this.inner=inner;var metadata=inner.Manifest.Metadata;file=inner.Manifest.Files.Values.Single(f=>f.Path==path).Id;bytes=System.Text.Encoding.UTF8.GetBytes(value.ToString(Newtonsoft.Json.Formatting.None));var entry=((JArray)metadata["files"]!).Single(f=>f.Value<uint>("id")==file);entry["length"]=bytes.Length;entry["sha256"]=PackageManifest.ComputeHash(bytes);Manifest=new PackageManifest(System.Text.Encoding.UTF8.GetBytes(metadata.ToString()),inner.Manifest.RequiredFeatures.ToHashSet());}
        public Task<byte[]> ReadAsync(uint id,ulong offset,int length,CancellationToken ct){ct.ThrowIfCancellationRequested();return id==file?Task.FromResult(bytes.AsSpan(checked((int)offset),length).ToArray()):inner.ReadAsync(id,offset,length,ct);}
        public void Dispose(){}
    }
    public static async Task Run(string root)
    {
        var million=LocalBarReducer.Reduce(Enumerable.Range(0,1000000).Select(i=>new LocalBarReducer.Bar((uint)i,-1,4,i-500000)),1000000,0,1,1024);
        Check(((JArray)million["bars"]!).Count==2&&((JArray)million["buckets"]!).Count==1024&&million["buckets"]!.All(b=>b.Value<uint>("minimum")==0&&b.Value<uint>("maximum")==999999&&b.Value<uint>("source_bars")==1000000),"Million overlapping bars lost extrema or per-pixel source coverage");
        var bytes=await File.ReadAllBytesAsync(Path.Combine(root,"package/manifest.json"));var metadata=JObject.Parse(System.Text.Encoding.UTF8.GetString(bytes));var manifest=new PackageManifest(bytes,metadata["required_features"]!.Select(v=>v.Value<string>()!).ToHashSet());
        using var store=new LocalPackageStore(Path.Combine(root,"package"),manifest);await store.VerifyAsync(default);await PackageVerifier.VerifyAsync(store,default);
        var provider=await LocalBarQueryProvider.OpenAsync(store,default);var reference=JObject.Parse(await File.ReadAllTextAsync(Path.Combine(root,"bar-reference.json")));
        foreach(var item in (JArray)reference["cases"]!){
            var actual=await provider.QueryAsync("recording",Time(item["cursor"]!),(uint)item["view_id"]!,(uint)item["owner"]!,(JObject)item["seed"]!,(JObject)item["controls"]!,default);
            Check(JToken.DeepEquals(actual,item["expected"]),"Original bar window differs at "+item["cursor"]+" view "+item["view_id"]+"\nactual: "+actual+"\nexpected: "+item["expected"]);
        }
        var catalogue=JObject.Parse(await File.ReadAllTextAsync(Path.Combine(root,"package/queries/bars.json")));
        var changed=(JObject)catalogue.DeepClone();changed["sources"]![0]!["entity_path"]="/changed-original";
        using(var bad=new Overlay(store,"queries/bars.json",changed))try{await PackageVerifier.VerifyAsync(bad,default);throw new Exception("Checksum-valid relabelled bar source accepted");}catch(InvalidDataException){}
        changed=(JObject)catalogue.DeepClone();((JArray)changed["streams"]!).RemoveAt(0);
        using(var bad=new Overlay(store,"queries/bars.json",changed))try{await PackageVerifier.VerifyAsync(bad,default);throw new Exception("Checksum-valid missing bar stream accepted");}catch(InvalidDataException){}
        using var session=new RerunXRSession();await session.OpenLocalAsync(store,default,allowDiagnostics:true);session.MarkPresented(session.SceneRevision);
        var entity=session.Scene.Representations.First(e=>e.kind=="bars"&&((JArray)e.Parameters["categorical"]!["charts"]!).Any(c=>c.Value<int>("source_value_count")>1024));uint view=entity.view_id;string epoch=entity.Parameters["categorical"]!.Value<string>("epoch")!;
        long query=session.QueryGeneration,scene=session.SceneRevision,presented=session.PresentedRevision,cursor=session.Timeline.Current.t;int notifications=0;session.LocalBarChanged+=_=>notifications++;
        var controls=new JObject{["x_range"]=new JArray(1024.0,2049.0),["legend"]=false,["fit"]=true};await session.RequestCategoricalViewAsync(view,epoch,controls,default);
        Check(notifications==1&&session.GetLocalBarFrame(view)!=null,"Local bar facade did not publish a typed result");
        Check(query==session.QueryGeneration&&scene==session.SceneRevision&&presented==session.PresentedRevision&&cursor==session.Timeline.Current.t,"Bar query changed geometry/cursor revisions");
        Check(session.Hello==null&&TransportTestAccess.Get(session)==null,"Local bar query fabricated a handshake/socket");
        var valid=session.GetLocalBarFrame(view);
        try{await session.RequestCategoricalViewAsync(view,epoch,new JObject{["x_range"]=new JArray(2,1)},default);throw new Exception("Invalid bar range accepted");}catch(ArgumentException){}
        Check(JToken.DeepEquals(valid,session.GetLocalBarFrame(view))&&session.GetLocalBarQueryStatus(view).Error!=null,"Rejected query changed the committed panel or hid its failure");
        var burst=new List<Task>();for(int i=0;i<100;i++)burst.Add(session.RequestCategoricalViewAsync(view,epoch,new JObject{["x_range"]=new JArray(i,i+20),["fit"]=true},default));
        foreach(var task in burst)try{await task;}catch(OperationCanceledException){}
        Check(JToken.DeepEquals(session.GetLocalBarFrame(view)!["x_range"],new JArray(99.0,119.0)),"Latest bar window did not win");
        var active=session.ActiveTimeline!;await session.SeekAsync(active.name,active.Bounds.End,default,false);session.MarkPresented(session.SceneRevision);
        var deadline=DateTime.UtcNow.AddSeconds(10);while((long?)session.GetLocalBarFrame(view)?["charts"]?[0]?["source_value_count"]!=3){Check(DateTime.UtcNow<deadline,"Bar seek refresh deadline");await Task.Delay(1);}
        var after=session.GetLocalBarFrame(view);Check(after!=null&&JToken.DeepEquals(after["x_range"],new JArray(99.0,119.0)),"Bar viewport did not survive a source seek");
        Check(after!["charts"]![0]!.Value<long>("source_value_count")==3,"Bar seek did not refresh complete source vectors");
        Check(session.GetLocalBarQueryStatus(view).Error==null,"Successful bar query retained an earlier failure");
        var views=session.SubscribedViews.ToArray();await session.SetViewsAsync(Array.Empty<uint>(),default);session.MarkPresented(session.SceneRevision);
        Check(session.GetLocalBarFrame(view)==null,"Hidden bar view retained visible query data");
        await session.SetViewsAsync(views,default);session.MarkPresented(session.SceneRevision);session.SetLocalSuspended(true);
        try{await session.RequestCategoricalViewAsync(view,epoch,controls,default);throw new Exception("Suspended bar query was admitted");}catch(OperationCanceledException){}
        session.SetLocalSuspended(false);await session.StopLocalQueriesAsync();
        Check(!session.GetLocalBarQueryStatus(view).Pending,"Stopped bar jobs did not drain");
        Console.WriteLine("PASS: all native bar windows/provenance, exact empty-vs-absent tensors, independent facade publication, latest-window supersession and seek refresh");
    }
}
