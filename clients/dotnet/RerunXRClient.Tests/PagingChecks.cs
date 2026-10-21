using Newtonsoft.Json.Linq;
using RerunXR.Client;

static class PagingChecks
{
    public static void Run()
    {
        void Check(bool value,string message){if(!value)throw new Exception(message);}
        void Reject(Action action){try{action();}catch(InvalidDataException){return;}throw new Exception("Malformed prefetch accepted");}
        var policy=new BoundedPrefetch();var required=new HashSet<ulong>{1};var pending=new HashSet<ulong>();var present=new HashSet<ulong>();
        policy.SetHints(new[]{new BoundedPrefetch.Hint(2,4*1024*1024),new BoundedPrefetch.Hint(3,4*1024*1024),new BoundedPrefetch.Hint(4,4*1024*1024)});
        Check(policy.Take(required,pending,present.Contains,256).Length==0,"Speculation overtook missing current data");present.Add(1);
        var batch=policy.Take(required,pending,present.Contains,256);Check(batch.SequenceEqual(new ulong[]{2,3})&&policy.OutstandingBytes==8*1024*1024,"Speculative window unbounded");
        policy.SetHints(new[]{new BoundedPrefetch.Hint(3,4*1024*1024)});Check(!policy.Complete(2,4*1024*1024,false),"Cancelled seek data published");Check(policy.Complete(3,4*1024*1024,true),"Newly required response dropped");Check(policy.OutstandingBytes==0,"Response credit leaked");Check(policy.Take(required,pending,present.Contains,256).Length==0,"Evicted speculation repeatedly requested");
        policy.SetHints(new[]{new BoundedPrefetch.Hint(5,12)});Check(policy.Take(required,pending,present.Contains,256).SequenceEqual(new ulong[]{5}),"Fresh candidate not requested");policy.Unavailable(5);Check(policy.Take(required,pending,present.Contains,256).Length==0&&policy.OutstandingBytes==0,"Unavailable speculation retried");
        var full=BoundedPrefetch.Read(JArray.Parse("[{\"blob_id\":18446744073709551615,\"bytes\":12}]"),new[]{ulong.MaxValue});Check(full.Single().BlobId==ulong.MaxValue,"u64 prefetch precision");
        foreach(var json in new[]{"{}","[{\"blob_id\":1,\"bytes\":0}]","[{\"blob_id\":1,\"bytes\":8388609}]","[{\"blob_id\":1,\"bytes\":1.5}]","[{\"blob_id\":2,\"bytes\":12}]","[{\"blob_id\":1,\"bytes\":12},{\"blob_id\":1,\"bytes\":12}]"})Reject(()=>BoundedPrefetch.Read(JToken.Parse(json),new ulong[]{1}));
        var cache=new BlobCache(32);cache.Add(1,new byte[20]);cache.SetRequired(new ulong[]{1});Check(cache.TryAddPrefetch(2,new byte[8],12),"Valid speculation rejected");Check(cache.TryAddPrefetch(3,new byte[8],12)&&cache.Get(2)==null&&cache.Get(1)!=null&&cache.SpeculativeBytes==8,"Speculative LRU displaced current data");
        Check(!cache.TryAddPrefetch(4,new byte[16],16)&&cache.Get(1)!=null&&cache.Get(3)!=null,"Rejected speculation mutated cache");cache.SetRequired(new ulong[]{1,3});Check(cache.SpeculativeBytes==0,"Required promotion retained speculative charge");Check(!cache.TryAddPrefetch(4,new byte[8],12),"Speculation evicted required source");
        Console.WriteLine("Bounded prefetch checks passed: current-first, exact credits, cancellation, retry suppression, strict u64/size goldens, dedicated cache pool and atomic promotion.");
        var epochs=new PointPresentationEpochs<string>();var a=new PresentationKey(1,7);var b=new PresentationKey(2,7);
        PointPresentationEpochs<string>.Candidate Group(PresentationKey key,string value,ulong[] ids,ulong[]? poses=null)=>new(key,value,ids,poses??Array.Empty<ulong>());
        epochs.Set(new[]{Group(a,"old",new ulong[]{10,11},new ulong[]{20}),Group(b,"other-view",new ulong[]{10,11})},false,4);
        Check(!epochs.Commit(id=>id==10,_=>true)&&!epochs.Visible.Any(),"Partial accumulation published");Check(epochs.Commit(_=>true,_=>true)&&epochs.Visible.Count()==2,"Initial complete set missing");
        epochs.Set(new[]{Group(a,"new",new ulong[]{12,13},new ulong[]{21}),Group(b,"other-view",new ulong[]{10,11})},true,4);
        Check(epochs.RequiredPoints.Order().SequenceEqual(new ulong[]{10,11,12,13})&&epochs.RequiredPoses.Order().SequenceEqual(new ulong[]{20,21}),"Old dependency loans were released early");Check(!epochs.Commit(id=>id!=13,id=>id==20)&&epochs.Visible.Any(group=>group.Value=="old"),"Incomplete candidate replaced old scan");Check(epochs.Commit(_=>true,_=>true)&&epochs.Visible.Any(group=>group.Value=="new"),"Complete candidate not swapped");
        Reject(()=>epochs.Set(new[]{Group(a,"too-large",new ulong[]{14,15,16,17})},true,4));Check(epochs.Visible.Any(group=>group.Value=="new"),"Failed overlap admission mutated presentation");
        epochs.Set(new[]{Group(a,"paused-exact",new ulong[]{30})},false,4);Check(!epochs.Visible.Any()&&epochs.RequiredPoints.SequenceEqual(new ulong[]{30}),"Paused exact seek retained stale scan");epochs.Commit(_=>true,_=>true);epochs.Set(Array.Empty<PointPresentationEpochs<string>.Candidate>(),true,4);Check(!epochs.Visible.Any()&&!epochs.RequiredPoints.Any(),"Clear/hide retained source loans");
        Console.WriteLine("Point epoch checks passed: complete accumulated groups, independent view identities, PNTS/POSE overlap loans, atomic capacity rejection, exact seek and immediate clear.");
        var loans=new PresentationResourceLoans();loans.Set("volumes",new ulong[]{1,2});loans.Set("points",new ulong[]{2,3});Check(loans.Ids.Order().SequenceEqual(new ulong[]{1,2,3}),"Renderer owners overwrote loans");loans.Set("volumes",new ulong[]{4});Check(loans.Ids.Order().SequenceEqual(new ulong[]{2,3,4}),"Independent loan replacement lost old point dependencies");loans.Set("points",Array.Empty<ulong>());Check(loans.Ids.SequenceEqual(new ulong[]{4}),"Point clear released another renderer's loans");Reject(()=>loans.Set("points",Enumerable.Range(0,65537).Select(i=>(ulong)i)));Check(loans.Ids.SequenceEqual(new ulong[]{4}),"Failed loan admission mutated owners");loans.Clear();Check(!loans.Ids.Any(),"Source reset retained resource owners");Console.WriteLine("Independent presentation-resource owner loans passed.");

        var statusJson=JObject.Parse("{\"type\":\"replay_state\",\"state\":\"loading\",\"mode\":\"discovering\",\"progress\":{\"phase\":\"indexing_source_times\",\"indexed_chunks\":25,\"total_chunks\":100,\"resident_bytes\":18446744073709551614,\"peak_bytes\":18446744073709551615,\"cache_reused\":false,\"reason\":null}}");
        var status=SourceReplayState.Read(statusJson);Check(!status.Ready&&!status.Failed&&status.Fraction==.25&&status.PeakBytes==ulong.MaxValue,"Replay readiness or full-u64 progress changed");
        foreach(var mutation in new Action<JObject>[] {v=>v["state"]="finished",v=>v["mode"]="other",v=>v["progress"]!["indexed_chunks"]=101,v=>v["progress"]!["resident_bytes"]=-1,v=>v["progress"]!["total_chunks"]=1.5,v=>v["state"]="failed",v=>v["progress"]!["peak_bytes"]=JToken.Parse("18446744073709551616")}) {var invalid=(JObject)statusJson.DeepClone();mutation(invalid);Reject(()=>SourceReplayState.Read(invalid));}
        Console.WriteLine("Replay readiness checks passed: bounded typed progress, exact u64, inconsistent states and numeric overflow rejected.");
        var noticeJson=JObject.Parse("{\"type\":\"prefetch\",\"store_id\":\"Recording:test\",\"timeline\":\"recording\",\"t\":9223372036854775807,\"resources\":[{\"blob_id\":18446744073709551615,\"bytes\":48}]}");
        var notice=ReplayPrefetchNotice.Read(noticeJson);Check(notice.Cursor==long.MaxValue&&notice.Resources.Single().BlobId==ulong.MaxValue,"Prefetch native integer anchor/identity changed");
        var anchorScene=new SceneState();anchorScene.Apply(new SceneSnapshot{timeline="recording",t=long.MaxValue,entities=Array.Empty<SceneEntity>()});Check(notice.Matches(new JObject{{"store_id","Recording:test"}},anchorScene),"Exact source anchor rejected");Check(!notice.Matches(new JObject{{"store_id","Recording:other"}},anchorScene),"Foreign source speculation accepted");
        foreach(var mutation in new Action<JObject>[] {v=>v["t"]=JToken.Parse("9223372036854775808"),v=>v["t"]=1.5,v=>v["resources"]=new JArray(1),v=>v["resources"]=JArray.Parse("[{\"blob_id\":1,\"bytes\":8388608},{\"blob_id\":2,\"bytes\":1}]"),v=>v["resources"]=JArray.Parse("[{\"blob_id\":1,\"bytes\":1},{\"blob_id\":1,\"bytes\":1}]"),v=>v["extra"]=1}){var invalid=(JObject)noticeJson.DeepClone();mutation(invalid);Reject(()=>ReplayPrefetchNotice.Read(invalid));}
        Console.WriteLine("Replay prefetch control checks passed: exact i64/u64 anchors, bounded schema, source isolation and8MiB total cap.");
    }
}
