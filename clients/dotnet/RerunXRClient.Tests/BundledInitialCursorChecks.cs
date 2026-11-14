using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Client.Packages;

static class BundledInitialCursorChecks
{
    static void Need(bool value,string message){if(!value)throw new Exception(message);}
    sealed class DelayedMetadataStore:IPackageStore
    {
        readonly IPackageStore inner;readonly uint metadata;
        internal readonly TaskCompletionSource<bool> Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<bool> Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public PackageManifest Manifest=>inner.Manifest;
        internal DelayedMetadataStore(IPackageStore store){inner=store;metadata=store.Manifest.Files.Values.Single(f=>f.Path=="metadata/recording.json").Id;}
        public async Task<byte[]> ReadAsync(uint id,ulong offset,int length,CancellationToken cancellation){if(id==metadata){Entered.TrySetResult(true);await Release.Task.WaitAsync(cancellation);}return await inner.ReadAsync(id,offset,length,cancellation);}
        public void Dispose(){} // Borrowed actual fixture store remains owned by the test.
    }
    public static async Task RunPrepared(string path)
    {
        var raw=File.ReadAllBytes(Path.Combine(path,"manifest.json"));var source=JObject.Parse(System.Text.Encoding.UTF8.GetString(raw));
        var supported=new HashSet<string>(source["required_features"]!.Values<string>()!);var manifest=new PackageManifest(raw,supported);
        using var store=new LocalPackageStore(path,manifest);await store.VerifyAsync(default);
        string sourceSha=(string)manifest.Metadata["source_sha256"]!;bool go2=sourceSha=="bbdf60b7ccdd1ba9b4062c49b59e45b9c05910835d3350808158230f09713760";
        Need(go2||sourceSha=="a517330420d9923a863bd1862531c35c653fb8e737bf0f9a4fafcabe29ffed7f","Initial-cursor proof requires the pinned Go2 or Panda source");
        long offset=go2?40000000:200000000,initial;
        using(var session=new RerunXRSession()){
            // Before any renderer commit the active timeline is intentionally unset.
            // Validate against the default package timeline inside OpenLocalAsync instead.
            long expectedInitial=0;int ready=0;session.LocalCandidateReady+=_=>{ready++;Need(session.PendingLocalFrame?.Cursor==expectedInitial,"A prefix candidate was offered before the requested start");};
            var directoryFile=manifest.Files.Values.Single(f=>f.Path=="timelines/0000/directory.json");var directory=JObject.Parse(System.Text.Encoding.UTF8.GetString(await store.ReadAsync(directoryFile.Id,0,(int)directoryFile.Length,default)));
            long start=long.Parse((string)directory["range"]![0]!),end=long.Parse((string)directory["range"]![1]!);initial=checked(start+offset);Need(initial<end,"Prepared source fixture is too short");expectedInitial=initial;
            await session.OpenLocalAsync(store,default,allowDiagnostics:true,initialCursor:initial);
            Need(session.ActiveTimeline==null&&session.PresentedRevision==0&&session.Scene.Entities.Count==0,"Opening fabricated a committed active timeline or published prefix content");
            Need(ready==1&&session.PendingLocalFrame?.Cursor==initial&&session.LocalCandidateDue,"Requested initial candidate was not due before first presentation");
            Need((long)session.LocalReplayDiagnostics["clock_cursor"]! ==initial,"Paused initial clock remained at source bounds start");
            var definition=session.Timelines.Single(t=>t.name==manifest.DefaultTimeline);Need(definition.Bounds.Start==start&&definition.Bounds.End==end,"Initial offset rewrote source bounds");
            Need(session.PendingLocalFrame!.Scene.Representations.Any(e=>e.kind=="points"),"Panda initial offset still offered the camera-only prefix");
            Need(session.PendingLocalFrame.Scene.Representations.Any(e=>e.kind.Contains("image",StringComparison.Ordinal)&&e.blob_ids.Length>0),"Initial offset has no real recorded camera image");
            JArray? recordedBody=null;
            if(go2){
                var body=session.PendingLocalFrame.Scene.Representations.Single(e=>(string?)e.Parameters["entity_path"]=="/world/go2/body_axes");
                var matrix=(JArray)body.Parameters["root_from_geometry"]!;var expected=new[]{-7.241527080535889,10.552164077758789,.3001129925251007};
                Need(matrix.Count==12&&expected.Select((value,index)=>Math.Abs(matrix[9+index].Value<double>()-value)<1e-6).All(ok=>ok),"Initial Go2 body is not at the pinned first real recorded pose");
                recordedBody=new JArray(matrix.Skip(9).Select(value=>value.DeepClone()));
            }
            Console.WriteLine("INITIAL_CURSOR_SOURCE "+new JObject{["source_sha256"]=sourceSha,["manifest_sha256"]=manifest.Identity,["default_timeline"]=manifest.DefaultTimeline,["source_range"]=new JArray(start.ToString(),end.ToString()),["initial_cursor"]=initial.ToString(),["active_timeline_before_commit"]=session.ActiveTimeline?.name,["clock_cursor_before_commit"]=session.LocalReplayDiagnostics["clock_cursor"]!.ToString(),["candidate_due"]=session.LocalCandidateDue,["image_entities"]=session.PendingLocalFrame.Scene.Representations.Count(e=>e.kind.Contains("image",StringComparison.Ordinal)&&e.blob_ids.Length>0),["recorded_body_translation"]=recordedBody}.ToString(Newtonsoft.Json.Formatting.None));
            session.MarkPresented(session.SceneRevision);
            Need(session.ActiveTimeline?.name==manifest.DefaultTimeline&&session.Timeline.Current.t==initial&&(long)session.LocalReplayDiagnostics["clock_cursor"]! ==initial,"First commit did not preserve the exact requested cursor");
        }
        // Bounds remain enforced before any candidate can be offered.
        var defaultDefinition=JObject.Parse(System.Text.Encoding.UTF8.GetString(await store.ReadAsync(manifest.Files.Values.Single(f=>f.Path=="timelines/0000/directory.json").Id,0,(int)manifest.Files.Values.Single(f=>f.Path=="timelines/0000/directory.json").Length,default)));
        long lower=long.Parse((string)defaultDefinition["range"]![0]!),upper=long.Parse((string)defaultDefinition["range"]![1]!);
        foreach(long invalid in new[]{checked(lower-1),checked(upper+1)}){
            using var rejected=new RerunXRSession();try{await rejected.OpenLocalAsync(store,default,allowDiagnostics:true,initialCursor:invalid);throw new Exception("Out-of-range initial cursor accepted");}catch(ArgumentOutOfRangeException){}
            Need(rejected.PendingLocalFrame==null&&rejected.PresentedRevision==0,"Rejected initial cursor offered a candidate");
        }
        using(var canceled=new CancellationTokenSource())using(var rejected=new RerunXRSession()){
            canceled.Cancel();try{await rejected.OpenLocalAsync(store,canceled.Token,allowDiagnostics:true,initialCursor:initial);throw new Exception("Canceled initial opening succeeded");}catch(OperationCanceledException){}
            Need(rejected.PendingLocalFrame==null&&rejected.PresentedRevision==0,"Canceled opening published initial content");
        }
        using(var canceled=new CancellationTokenSource())using(var previous=new RerunXRSession())using(var current=new RerunXRSession()){
            var delayed=new DelayedMetadataStore(store);int staleReady=0;previous.LocalCandidateReady+=_=>staleReady++;
            var oldOpening=previous.OpenLocalAsync(delayed,canceled.Token,allowDiagnostics:true,initialCursor:initial);
            await delayed.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));canceled.Cancel();previous.Dispose();
            await current.OpenLocalAsync(store,default,allowDiagnostics:true,initialCursor:initial);
            delayed.Release.TrySetResult(true);try{await oldOpening;throw new Exception("Superseded opening succeeded");}catch(OperationCanceledException){}
            Need(staleReady==0&&previous.PendingLocalFrame==null&&current.PendingLocalFrame?.Cursor==initial&&current.LocalCandidateDue,"Canceled source completion changed the replacement's initial candidate");
            current.MarkPresented(current.SceneRevision);Need(current.Timeline.Current.t==initial,"Cancellation changed the replacement's committed cursor");
            current.Dispose();using var replacement=new RerunXRSession();long alternate=initial+100000000;
            await replacement.OpenLocalAsync(store,default,allowDiagnostics:true,initialCursor:alternate);
            Need(replacement.ActiveTimeline==null&&replacement.PendingLocalFrame?.Cursor==alternate&&replacement.LocalCandidateDue,"Source replacement retained an old initial target");
            replacement.MarkPresented(replacement.SceneRevision);Need(replacement.Timeline.Current.t==alternate,"Replacement committed the previous source's initial cursor");
        }
        Console.WriteLine("PASS: actual prepared source authoritative initial cursor before first commit, due/clock, unchanged full bounds, invalid bounds, cancellation and source replacement");
    }
}
