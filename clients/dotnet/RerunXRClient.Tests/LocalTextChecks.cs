using System.Globalization;
using System.Text;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Packages;
using RerunXR.Client;

static class LocalTextChecks
{
    sealed class UnadmittedSources:IReadOnlyList<uint>
    {
        public int Count=>257;public uint this[int index]=>throw new Exception("Unadmitted source selection indexed");
        public IEnumerator<uint> GetEnumerator()=>throw new Exception("Unadmitted source selection enumerated");
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator();
    }
    sealed class OverlayStore:IPackageStore
    {
        readonly IPackageStore inner;readonly uint file;readonly byte[] data;
        public PackageManifest Manifest{get;}
        public OverlayStore(IPackageStore inner,string path,JObject replacement)
        {
            this.inner=inner;var entry=inner.Manifest.Files.Values.Single(f=>f.Path==path);file=entry.Id;
            data=Encoding.UTF8.GetBytes(replacement.ToString(Newtonsoft.Json.Formatting.None));
            var metadata=(JObject)inner.Manifest.Metadata.DeepClone();var changed=((JArray)metadata["files"]!).Single(f=>(uint)f["id"]! == file);
            changed["length"]=data.Length;changed["sha256"]=Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
            Manifest=new PackageManifest(Encoding.UTF8.GetBytes(metadata.ToString(Newtonsoft.Json.Formatting.None)),new HashSet<string>(metadata["required_features"]!.Values<string>()!));
        }
        public Task<byte[]> ReadAsync(uint id,ulong offset,int length,CancellationToken cancellation)
        {cancellation.ThrowIfCancellationRequested();return id==file?Task.FromResult(data.AsSpan(checked((int)offset),length).ToArray()):inner.ReadAsync(id,offset,length,cancellation);}
        public void Dispose(){}
    }
    static void Check(bool value,string message){if(!value)throw new Exception(message);}
    static long Time(JToken token)=>long.Parse(token.ToString(),CultureInfo.InvariantCulture);
    public static async Task RunStatic(string root)
    {
        string package=Path.Combine(root,"package");byte[] bytes=File.ReadAllBytes(Path.Combine(package,"manifest.json"));
        var metadata=PackageManifest.ParseObject(bytes);var manifest=new PackageManifest(bytes,new HashSet<string>(metadata["required_features"]!.Values<string>()!));
        using var store=new LocalPackageStore(package,manifest);await store.VerifyAsync(default);await PackageVerifier.VerifyAsync(store,default);
        var fixture=PackageManifest.ParseObject(File.ReadAllBytes(Path.Combine(root,"static-reference.json")));string timeline=(string)fixture["timeline"]!;
        var provider=await LocalTextQueryProvider.OpenAsync(store,default);
        var documents=await provider.QueryDocumentsAsync(timeline,fixture["documents"]!.Values<uint>().ToArray(),0,default);
        Check(JToken.DeepEquals(documents,fixture["expected_documents"]),"Static documents differ from native source");
        var logs=await provider.QueryLogsAsync(timeline,fixture["logs"]!.Values<uint>().ToArray(),0,0,0,128,Array.Empty<string>(),"",Array.Empty<string>(),null,null,1,1,default);
        Check(JToken.DeepEquals(logs.Data,fixture["expected_logs"]),"Untimed logs acquired a fake source timestamp");
        using var session=new RerunXRSession();await session.OpenLocalAsync(store,default,allowDiagnostics:true);session.MarkPresented(session.SceneRevision);
        Check(session.ActiveTimeline!.IsNavigation&&session.Timeline.Current.t==0&&session.LocalPresentationCoversCursor&&session.Scene.Representations.Any(e=>e.kind=="text_document"),"Static document/navigation presentation missing");
        long revision=session.SceneRevision,generation=session.QueryGeneration;
        try{await session.SetPlayingAsync(true,default);throw new Exception("Static navigation played");}catch(InvalidOperationException){}
        try{await session.SetSpeedAsync(2,default);throw new Exception("Static navigation changed speed");}catch(InvalidOperationException){}
        await session.StepAsync(1,default);
        Check(session.SceneRevision==revision&&session.QueryGeneration==generation&&session.Timeline.Current.t==0&&session.Timeline.Current.speed==1&&!session.LocalPlayingIntent,"Static controls changed source/clock facts");
        var view=session.Scene.Representations.Single(e=>e.kind=="text_log").view_id;RerunXR.Client.RecordedLogPage? page=null;session.TextLogReceived+=value=>page=value;
        await session.RequestTextLogsAsync(view,1,"ALL","",null,null,default);Check(page!=null&&page.Rows.Length==0,"Static facade fabricated a timed log row");
        Check(session.Hello==null&&TransportTestAccess.Get(session)==null,"Static local source created a network transport");
        await session.StopLocalQueriesAsync();Check(store.ReservedReadBytes==0,"Static query shutdown retained file reads");
        Console.WriteLine("PASS: actual static SDK RRD -> package -> local documents, derived navigation, original untimed rows and rejected playback without invented timestamps or sockets");
    }
    public static async Task Run(string root)
    {
        string package=Path.Combine(root,"package");byte[] bytes=File.ReadAllBytes(Path.Combine(package,"manifest.json"));
        var metadata=PackageManifest.ParseObject(bytes);var supported=new HashSet<string>(metadata["required_features"]!.Values<string>()!);
        var manifest=new PackageManifest(bytes,supported);using var store=new LocalPackageStore(package,manifest);await store.VerifyAsync(default);
        await PackageVerifier.VerifyAsync(store,default);
        var provider=await LocalTextQueryProvider.OpenAsync(store,default);
        await provider.VerifyCatalogueAsync(default);
        var catalogue=PackageManifest.ParseObject(File.ReadAllBytes(Path.Combine(package,"queries/texts.json")));
        var wrongPath=(JObject)catalogue.DeepClone();wrongPath["sources"]![0]!["entity_path"]="/wrong-original-source";
        using(var malformed=new OverlayStore(store,"queries/texts.json",wrongPath))
        {try{await PackageVerifier.VerifyAsync(malformed,default);throw new Exception("Checksum-valid wrong text source path installed");}catch(InvalidDataException){}}
        var missing=(JObject)catalogue.DeepClone();((JArray)missing["streams"]!).RemoveAt(0);
        using(var malformed=new OverlayStore(store,"queries/texts.json",missing))
        {try{await PackageVerifier.VerifyAsync(malformed,default);throw new Exception("Checksum-valid missing text stream installed");}catch(InvalidDataException){}}

        var fixture=PackageManifest.ParseObject(File.ReadAllBytes(Path.Combine(root,"text-reference.json")));
        uint[] logs=fixture["logs"]!.Values<uint>().ToArray(),documents=fixture["documents"]!.Values<uint>().ToArray();
        foreach(var row in (JArray)fixture["log_cases"]!)
        {
            var window=(JArray)row["window"]!;
            var result=await provider.QueryLogsAsync("recording",logs,Time(window[0]),Time(window[1]),Time(row["cursor"]!), (int)row["limit"]!,(row["input_levels"]??row["levels"])!.Values<string>().Select(s=>s!.ToLowerInvariant()).ToArray(),(string)row["text"]!,row["paths"]!.Values<string>().ToArray()!,row["before"] as JObject,row["after"] as JObject,9,1,default);
            Check(JToken.DeepEquals(result.Data,row["expected"]),"Local log page differs from native:\n"+result.Data+"\nexpected:\n"+row["expected"]);
            Check(result.Page.Rows.Length==((JArray)row["expected"]!["rows"]!).Count,"Typed log frame changed row count");
        }
        Check(((JArray)fixture["log_cases"]!).Any(row=>(string?)row["text"]=="İΣ SOURCE_AFTER_TRUNCATION"&&((JArray)row["expected"]!["rows"]!).Count==1&&(bool)row["expected"]!["rows"]![0]!["truncated"]!),"Missing native post-truncation Unicode search reference");
        foreach(var row in (JArray)fixture["document_cases"]!)
        {
            var result=await provider.QueryDocumentsAsync("recording",documents,Time(row["cursor"]!),default);
            Check(JToken.DeepEquals(result,row["expected"]),"Local clear-aware documents differ from native:\n"+result+"\nexpected:\n"+row["expected"]);
        }
        var initial=fixture["log_cases"]![0]!;var range=(JArray)initial["window"]!;
        try{_=provider.QueryLogsAsync("recording",new UnadmittedSources(),Time(range[0]),Time(range[1]),Time(initial["cursor"]!),14,Array.Empty<string>(),"",Array.Empty<string>(),null,null,9,2,default);throw new Exception("Oversized sources admitted");}catch(ArgumentException){}
        try{_=provider.QueryDocumentsAsync("recording",new UnadmittedSources(),Time(initial["cursor"]!),default);throw new Exception("Oversized document sources admitted");}catch(ArgumentException){}

        using var cancel=new CancellationTokenSource();cancel.Cancel();
        try{await provider.QueryLogsAsync("recording",logs,Time(range[0]),Time(range[1]),Time(initial["cursor"]!),14,Array.Empty<string>(),"",Array.Empty<string>(),null,null,9,2,cancel.Token);throw new Exception("Canceled text query completed");}catch(OperationCanceledException){}
        Check(store.ReservedReadBytes==0,"Text query retained file read reservations");
        using(var session=new RerunXRSession())
        {
            await session.OpenLocalAsync(store,default,allowDiagnostics:true);session.MarkPresented(session.SceneRevision);
            var view=session.Scene.Representations.Single(e=>e.kind=="text_log").view_id;
            long cursor=session.Timeline.Current.t,scene=session.SceneRevision,presented=session.PresentedRevision,query=session.QueryGeneration;
            RerunXR.Client.RecordedLogPage? last=null;int events=0;
            session.TextLogReceived+=page=>{last=page;Interlocked.Increment(ref events);};
            var requests=new List<Task>();
            for(ulong id=1;id<=100;id++)requests.Add(session.RequestTextLogsAsync(view,id,"ALL",id==100?"SECOND REAL":"",null,null,default));
            await Task.WhenAll(requests.Select(async task=>{try{await task;}catch(OperationCanceledException){}})).WaitAsync(TimeSpan.FromSeconds(30));
            Check(last?.RequestId==100&&last.Rows.Length>0&&last.Rows.All(r=>r.Text.StartsWith("Second real",StringComparison.Ordinal)),"Latest local log filter did not win the request burst");
            Check(session.Timeline.Current.t==cursor&&session.SceneRevision==scene&&session.PresentedRevision==presented&&session.QueryGeneration==query,"Log query changed geometry/cursor revisions");
            Check(session.Hello==null&&TransportTestAccess.Get(session)==null,"Local log request constructed a WebSocket");
            var obsolete=session.RequestTextLogsAsync(view,101,"ALL","",null,null,default);
            await session.SeekAsync("recording",session.ActiveTimeline!.Bounds.End,default,false);session.MarkPresented(session.SceneRevision);
            int afterSeek=Volatile.Read(ref events);try{await obsolete;}catch(OperationCanceledException){}
            Check(Volatile.Read(ref events)==afterSeek,"Old navigation query published after seek completion");
            session.SetLocalSuspended(true);
            try{await session.RequestTextLogsAsync(view,102,"ALL","",null,null,default);throw new Exception("Suspended source admitted a text query");}catch(InvalidOperationException){}
            session.SetLocalSuspended(false);await session.RequestTextLogsAsync(view,103,"ALL","SECOND REAL",null,null,default);
            Check(last!.RequestId==103,"Text provider did not resume after suspension");
            await session.StopLocalQueriesAsync();Check(store.ReservedReadBytes==0,"Text shutdown retained file reads");
            try{await session.RequestTextLogsAsync(view,104,"ALL","",null,null,default);throw new Exception("Closing source admitted a text query");}catch(InvalidOperationException){}
        }
        using(var closing=new RerunXRSession())
        {
            await closing.OpenLocalAsync(store,default,allowDiagnostics:true);closing.MarkPresented(closing.SceneRevision);
            uint view=closing.Scene.Representations.Single(e=>e.kind=="text_log").view_id;int events=0;closing.TextLogReceived+=_=>events++;
            var pending=closing.RequestTextLogsAsync(view,1,"ALL","",null,null,default);closing.Dispose();await closing.StopLocalQueriesAsync();
            try{await pending;}catch(OperationCanceledException){}
            Check(events==0&&store.ReservedReadBytes==0,"Disposed source published logs or retained query I/O");
        }
        Console.WriteLine("PASS: SDK RRD -> normalized package -> local keyset logs and clear-aware documents exactly match native pages, filters, RowIds, styles and source counts");
    }
}
