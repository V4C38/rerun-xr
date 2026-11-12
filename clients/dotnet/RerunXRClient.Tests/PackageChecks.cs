using System.Buffers.Binary;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Client.Packages;
using RerunXR.Client.Replay;

static class PackageChecks
{
    sealed class CountingStore : IPackageStore
    {
        readonly IPackageStore inner;
        readonly uint directory;
        readonly byte[]? replacement;
        public int Reads;
        public SynchronizationContext? ForbiddenContext;
        public PackageManifest Manifest=>inner.Manifest;
        public CountingStore(IPackageStore inner,uint directory=uint.MaxValue,byte[]? replacement=null){this.inner=inner;this.directory=directory;this.replacement=replacement;}
        public Task<byte[]> ReadAsync(uint file,ulong offset,int length,CancellationToken ct){ct.ThrowIfCancellationRequested();if(ForbiddenContext!=null&&ReferenceEquals(SynchronizationContext.Current,ForbiddenContext))throw new Exception("Preparation read on the presentation context");Reads++;return file==directory&&replacement!=null?Task.FromResult(replacement):inner.ReadAsync(file,offset,length,ct);}
        public void Dispose(){}
    }
    sealed class FakeTime : IReplayTimeSource { public long Ticks { get; set; } public long Frequency { get; set; } = 1000000000; }
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    static void Reject(Action action)
    {
        try { action(); } catch (InvalidDataException) { return; } catch (ArgumentOutOfRangeException) { return; }
        throw new Exception("Invalid package operation was accepted");
    }
    static byte[] Utf8(JToken value) => Encoding.UTF8.GetBytes((string)value!);

    public static async Task Run()
    {
        var fixture = JObject.Parse(File.ReadAllText("tests/fixtures/package-v1.json"));
        var manifestBytes = Utf8(fixture["manifest_json"]!);
        string identity = (string)fixture["manifest_sha256"]!;
        var supported = new HashSet<string> { "scene_v1" };
        var manifest = new PackageManifest(manifestBytes, supported, identity);
        Reject(() => new PackageManifest(manifestBytes, new HashSet<string>()));
        Reject(() => new PackageManifest(manifestBytes, supported, new string('f', 64)));
        Reject(() => PackageManifest.ParseObject(Encoding.UTF8.GetBytes("{\"x\":1,\"x\":2}")));
        Reject(() => PackageManifest.ParseObject(Encoding.UTF8.GetBytes("{}{}")));
        foreach (string path in new[] { "/tmp/x", "../x", "a/../x", "a//x", "C:/x", "a\\x", "./x", "a/", "" }) Reject(() => PackageManifest.ValidatePath(path));

        var bytes = Convert.FromHexString((string)fixture["checkpoint_index_hex"]!);
        Check(PackageIndex.Validate(bytes, PackageIndexKind.Checkpoints) == 1, "Independent index count");
        var record = new PackageStateRecord(bytes.AsSpan(32));
        Check(record.Time == long.MinValue && record.Ordinal == 0, "Exact signed index clock");
        for (int n = 0; n < bytes.Length; n++) { var truncated = bytes[..n]; Reject(() => PackageIndex.Validate(truncated, PackageIndexKind.Checkpoints)); }
        var invalid = (byte[])bytes.Clone();
        BinaryPrimitives.WriteUInt64LittleEndian(invalid.AsSpan(16), ulong.MaxValue);
        Reject(() => PackageIndex.Validate(invalid, PackageIndexKind.Checkpoints));

        var state = new PackageState(Utf8(fixture["checkpoint_json"]!));
        Check(state.Time == long.MinValue && state.Snapshot.entities[0].attachments.Length == 1, "Initial checkpoint");
        var originalCheckpoint=JObject.Parse((string)fixture["checkpoint_json"]!);
        var referenceScene=PackageProvenance.Materialize((JObject)originalCheckpoint["scene"]!,originalCheckpoint["provenance"]!,long.MinValue+5);
        var referenceTyped=JsonConvert.DeserializeObject<SceneSnapshot>(referenceScene.ToString())!;
        var materialized=state.SceneAt(long.MinValue+5);
        Check(JToken.DeepEquals(JToken.FromObject(referenceTyped),JToken.FromObject(materialized)),"Typed materialization differs from independent JSON/provenance reference");
        var detachedBefore=JToken.FromObject(state.Snapshot);
        materialized.entities[0].Parameters["caller_mutation"]=true;
        materialized.entities[0].pos[0]=123;
        materialized.entities[0].rate.delivered_hz=0;
        materialized.entities[0].attachments[0].Parameters["caller_mutation"]=true;
        materialized.pinholes.Add(new JObject{["caller_mutation"]=true});
        var publicCopy=state.Snapshot;publicCopy.entities[0].scale[0]=17;publicCopy.entities[0].density.unit="changed";
        Check(JToken.DeepEquals(detachedBefore,JToken.FromObject(state.Snapshot)),"Caller mutation escaped detached typed snapshot into validated templates");
        state.Apply(Utf8(fixture["delta_json"]!));
        Check(state.Time == long.MinValue + 1 && state.NextOrdinal == 1 && state.Snapshot.entities[0].attachments.Length == 0, "Whole replacement retained old attachments");
        var delta = JObject.Parse((string)fixture["delta_json"]!);
        delta["ordinal"] = 1; delta["t"] = long.MinValue + 2;
        delta["remove_keys"] = new JArray(new JObject { ["view_id"] = 1, ["entity_idx"] = 2 });
        Reject(() => state.Apply(Encoding.UTF8.GetBytes(delta.ToString(Formatting.None))));
        Check(state.Time == long.MinValue + 1 && state.Snapshot.entities.Length == 1, "Failed delta changed candidate");

        string buildRoot = Environment.GetEnvironmentVariable("RERUN_XR_BUILDS") ?? throw new Exception("Run through scripts/dev");
        string root = Path.Combine(buildRoot, "standalone", "portable-checks", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var entry in (JArray)fixture["files"]!)
            {
                string path = Path.Combine(root, (string)entry["path"]!);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, Convert.FromHexString((string)entry["hex"]!));
            }
            using var store = new LocalPackageStore(root, manifest);
            await store.VerifyAsync(default);
            var content = await store.ReadAsync(record.FileId, record.Offset, record.Length, default);
            Check(new PackageState(content).Time == long.MinValue && store.ReservedReadBytes == 0, "Local exact read/reservation");
            var offsets=Enumerable.Range(0,64).Select(i=>i%Math.Max(1,content.Length-16)).ToArray();
            var slices=await Task.WhenAll(offsets.Select(offset=>store.ReadAsync(record.FileId,record.Offset+(ulong)offset,Math.Min(16,content.Length-offset),default)));
            for(int i=0;i<slices.Length;i++)Check(slices[i].SequenceEqual(content.Skip(offsets[i]).Take(slices[i].Length)),"Concurrent cached file offsets crossed reads");
            Check(store.ReservedReadBytes==0,"Concurrent cached reads leaked admission");
            var timeline = await PackageTimelineReader.OpenAsync(store, (uint)fixture["timeline_directory_file"]!, default);
            foreach (long target in new[] { long.MinValue + 10, long.MinValue, long.MinValue + 1, long.MinValue + 5, long.MinValue })
            {
                var snapshot = await timeline.ReconstructAsync(target, default);
                Check(snapshot.Time == (target == long.MinValue ? long.MinValue : long.MinValue + 1), "Sparse/reverse reconstruction");
                Check(snapshot.Snapshot.entities[0].attachments.Length == (target == long.MinValue ? 1 : 0), "Reverse seek attachments");
            }
            using(var counted=new CountingStore(store)){
                var warm=await PackageTimelineReader.OpenAsync(counted,(uint)fixture["timeline_directory_file"]!,default);
                await warm.NextTransitionAsync(long.MinValue,default);int reads=counted.Reads;
                await warm.NextTransitionAsync(long.MinValue,default);Check(counted.Reads==reads,"Warm boundary reread validated index pages");
                var borrowed=await warm.ReconstructAsync(long.MinValue,default);reads=counted.Reads;
                borrowed.Apply(Utf8(fixture["delta_json"]!));
                var detached=await warm.ReconstructAsync(long.MinValue,default);
                Check(detached.Time==long.MinValue&&counted.Reads==reads,"Caller mutation escaped forward cache or warm reconstruction reread disk");
                await warm.ReconstructAsync(long.MinValue+1,default);reads=counted.Reads;
                await warm.ReconstructAsync(long.MinValue+5,default);Check(counted.Reads==reads,"Sparse forward interval reread checkpoint/deltas");
                uint directory=(uint)fixture["timeline_directory_file"]!;
                var directoryFile=manifest.Files[directory];var raw=await store.ReadAsync(directory,0,(int)directoryFile.Length,default);
                var alias=JObject.Parse(Encoding.UTF8.GetString(raw));alias["transitions"]![0]!["file_id"]=alias["checkpoints"]![0]!["file_id"]!.DeepClone();
                using var corrupted=new CountingStore(store,directory,Encoding.UTF8.GetBytes(alias.ToString(Formatting.None)));
                var reader=await PackageTimelineReader.OpenAsync(corrupted,directory,default);await reader.ReconstructAsync(long.MinValue,default);
                try{await reader.ReconstructAsync(long.MinValue+1,default);throw new Exception("Cached checkpoint bypassed transition kind validation");}catch(InvalidDataException){}
            }
            Check(await timeline.NextTransitionAsync(long.MinValue,default)==long.MinValue+1&&await timeline.NextTransitionAsync(long.MinValue+1,default)==null,"Prepared transitions confused with original steps");
            Check(timeline.CachedRecordPageCount<=2,"Unbounded index pages");
            Check(await timeline.NeighborAsync(long.MinValue, 1, default) == long.MinValue + 7, "Strict original source step");
            Check(await timeline.NeighborAsync(long.MinValue + 7, -1, default) == long.MinValue, "Strict reverse source step");
            Check(await timeline.NeighborAsync(long.MinValue, -1, default) == null && await timeline.NeighborAsync(long.MinValue + 7, 1, default) == null, "Step endpoint");
            try { await store.ReadAsync(0, ulong.MaxValue, 2, default); throw new Exception("Offset overflow accepted"); } catch (InvalidDataException) { }
            using var canceled = new CancellationTokenSource(); canceled.Cancel();
            try { await store.ReadAsync(0, 0, 1, canceled.Token); throw new Exception("Canceled read accepted"); } catch (OperationCanceledException) { }
            Check(store.ReservedReadBytes == 0, "Canceled read leaked reservation");
            await RecordingLibraryChecks.Run(root, root, manifestBytes, supported);
            string first = Path.Combine(root, manifest.Files[0].Path);
            var corrupt = File.ReadAllBytes(first); corrupt[0] ^= 1; File.WriteAllBytes(first, corrupt);
            try { await store.VerifyAsync(default); throw new Exception("Corruption accepted"); } catch (InvalidDataException) { }
        }
        finally { Directory.Delete(root, true); }

        await ComponentRowChecks.Run();
        LocalPlotChecks.ReducerChecks();
        ClockChecks();
        ProvenanceChecks();
        ImageDemandChecks();
        Console.WriteLine("PASS: independent Rust/C# package contract, exact clocks, atomic deltas, bounded file reads, integrity and cancellation");
    }

    static void ProvenanceChecks()
    {
        var scene = JObject.Parse("{\"t\":333333333,\"entities\":[{\"view_id\":1,\"entity_idx\":2,\"kind\":\"points\",\"params\":{\"sample_time\":0,\"color_sample_time\":123}}]}");
        var metadata = JObject.Parse("{\"query_anchors\":[{\"view_id\":1,\"entity_idx\":2,\"kind\":\"points\",\"pointer\":\"/params/sample_time\",\"anchor\":{\"clock\":{\"mode\":\"temporal\",\"hz\":3},\"floor\":333333333}}]}");
        Check((long)PackageProvenance.Materialize(scene, metadata, 500000000)["entities"]![0]!["params"]!["sample_time"]! == 333333333, "Exact nested-floor temporal anchor");
        var restored = PackageProvenance.Materialize(scene, metadata, 666666667);
        Check((long)restored["entities"]![0]!["params"]!["sample_time"]! == 666666666 && (long)restored["entities"]![0]!["params"]!["color_sample_time"]! == 123, "Query provenance changed RGB-D source association");
        Check((long)scene["entities"]![0]!["params"]!["sample_time"]! == 0, "Materialization mutated canonical scene");
        Reject(() => PackageProvenance.Materialize(scene, metadata, 0));
        var labelScene = JObject.Parse("{\"entities\":[{\"view_id\":1,\"entity_idx\":2,\"kind\":\"mesh\",\"params\":{},\"attachments\":[{\"kind\":\"labels\",\"params\":{\"content_sample_time\":0,\"source_row_time\":17}}]}]}");
        var labelMetadata = JObject.Parse("{\"query_anchors\":[{\"view_id\":1,\"entity_idx\":2,\"kind\":\"labels\",\"pointer\":\"/params/content_sample_time\",\"anchor\":{\"clock\":{\"mode\":\"cursor\"}}}]}");
        var labelLater = PackageProvenance.Materialize(labelScene, labelMetadata, 8312877000001);
        Check((long)labelLater["entities"]![0]!["attachments"]![0]!["params"]!["content_sample_time"]! == 8312877000001, "Nested label content query clock was frozen");
        Check((long)labelLater["entities"]![0]!["attachments"]![0]!["params"]!["source_row_time"]! == 17, "Literal label source row changed");
        var meshScene = JObject.Parse("{\"entities\":[{\"view_id\":0,\"entity_idx\":6,\"kind\":\"mesh\",\"params\":{\"sample_time\":0,\"mesh_draws\":[{\"pose_delivery\":{\"sample_time\":0},\"source_row_time\":17}]}}]}");
        var meshMetadata = JObject.Parse("{\"query_anchors\":[{\"view_id\":0,\"entity_idx\":6,\"kind\":\"mesh\",\"pointer\":\"/params/sample_time\",\"anchor\":{\"clock\":{\"mode\":\"cursor\"}}},{\"view_id\":0,\"entity_idx\":6,\"kind\":\"mesh\",\"pointer\":\"/params/mesh_draws/0/pose_delivery/sample_time\",\"anchor\":{\"clock\":{\"mode\":\"cursor\"}}}]}");
        var meshLater = PackageProvenance.Materialize(meshScene, meshMetadata, 1)["entities"]![0]!["params"]!;
        Check((long)meshLater["sample_time"]! == 1 && (long)meshLater["mesh_draws"]![0]!["pose_delivery"]!["sample_time"]! == 1 && (long)meshLater["mesh_draws"]![0]!["source_row_time"]! == 17, "Asset geometry/nested draw query clocks frozen or source row changed");
        meshMetadata["query_anchors"]![1]!["pointer"] = "/params/mesh_draws/00/pose_delivery/sample_time";
        Reject(() => PackageProvenance.Materialize(meshScene, meshMetadata, 1));
        var anchor = (JObject)metadata["query_anchors"]![0]!["anchor"]!;
        anchor["floor"] = null;
        Reject(() => PackageProvenance.Materialize(scene, metadata, long.MinValue));
        anchor["clock"] = new JObject { ["mode"] = "cursor" };
        Check((long)PackageProvenance.Materialize(scene, metadata, long.MaxValue)["entities"]![0]!["params"]!["sample_time"]! == long.MaxValue, "Anchor cursor passed through floating point");
        anchor["clock"] = new JObject { ["mode"] = "sequence", ["stride"] = 3 };
        Check((long)PackageProvenance.Materialize(scene, metadata, -1)["entities"]![0]!["params"]!["sample_time"]! == -3, "Negative Euclidean sequence anchor");
        ((JArray)metadata["query_anchors"]!).Add(metadata["query_anchors"]![0]!.DeepClone());
        Reject(() => PackageProvenance.Materialize(scene, metadata, 0));
    }

    static void ImageDemandChecks()
    {
        SceneEntity Image(uint source, uint view, ulong id) => new SceneEntity { entity_idx = source, view_id = view, kind = "image", blob_ids = new[] { id }, Parameters = new JObject { ["source_resolution"] = new JArray(2, 2) } };
        var demands = new ImageSourceDemands();
        demands.Replace(new[] { Image(7, 1, 88), Image(9, 2, 88), Image(7, 3, 88), new SceneEntity { entity_idx = 42, kind = "mesh", resource_blob_ids = new ulong[] { 88 } } });
        Check(demands.Sources.OrderBy(v => v).SequenceEqual(new uint[] { 7, 9 }) && demands.SourcesFor(88).SequenceEqual(new uint[] { 7, 9 }), "Shared image consumers lost source ownership or gained a mesh camera source");
        var exported = demands.SourcesFor(88); exported[0] = 123;
        Check(demands.SourcesFor(88)[0] == 7, "Image demand ownership escaped by mutable array");
        var malformed = Image(12, 4, 99); malformed.blob_ids = new ulong[] { 1, 2 };
        Reject(() => demands.Replace(new[] { Image(12, 4, 99), malformed }));
        Check(demands.SourcesFor(88).Length == 2, "Invalid image demand partially replaced ownership");
        demands.Replace(new[] { Image(9, 2, 100) });
        Check(demands.SourcesFor(88).Length == 0 && demands.SourcesFor(100).SequenceEqual(new uint[] { 9 }), "Replaced image demand retained obsolete consumer");
        demands.Clear(); Check(!demands.Sources.Any(), "Source reset retained image consumers");
    }

    static void ClockChecks()
    {
        double[] rates = { .5, 1, 2, 3, 5, 10 };
        for (int index = 0; index < rates.Length; index++)
        {
            double speed = rates[index];
            Check(PlaybackRates.Next(speed) == rates[(index + 1) % rates.Length], "Speed selector order");
            foreach (bool temporal in new[] { false, true })
            {
                const long epoch = 1_800_000_000_000_000_001;
                var source = new FakeTime();
                var exact = new LocalReplayClock(new TimelineDefinition { name = "source", time_type = temporal ? "temporal" : "sequence", range = new[] { epoch, epoch + 100_000_000_000 } }, source);
                exact.SetSpeed(speed); exact.SetPlaying(true); source.Ticks += source.Frequency;
                long expected = epoch + (long)(speed * (temporal ? 1_000_000_000 : 30));
                Check(exact.Cursor == expected && exact.Speed == speed, "Selectable speed changed exact source-time progression");
                exact.SetSpeed(10); Check(exact.Cursor == expected, "Playing speed change jumped source time");
                source.Ticks += source.Frequency;
                Check(exact.Cursor == expected + (temporal ? 10_000_000_000 : 300), "Playing speed change did not reanchor");
                exact.SetPlaying(false); long paused = exact.Cursor; source.Ticks += source.Frequency;
                Check(exact.Cursor == paused, "Pause advanced high-rate playback");
                exact.Seek(epoch); Check(exact.Cursor == epoch && exact.Speed == 10, "Reverse seek changed retained speed");
            }
        }
        foreach (double invalid in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, -1, 0, .75, 1.25, 4, 16 })
        {
            Check(!PlaybackRates.IsSupported(invalid), "Unsupported speed advertised");
            Reject(() => PlaybackRates.Next(invalid));
        }
        var time = new FakeTime();
        var clock = new LocalReplayClock(new TimelineDefinition { name = "log_time", time_type = "temporal", range = new[] { long.MinValue, long.MaxValue } }, time);
        clock.SetPlaying(true); time.Ticks = 3;
        Check(clock.Cursor == long.MinValue + 3, "Exact temporal clock");
        clock.SetSpeed(.5); time.Ticks = 7;
        Check(clock.Cursor == long.MinValue + 5, "Rational speed");
        long before = clock.Cursor;
        Reject(() => clock.SetSpeed(double.NaN));
        Check(clock.Cursor == before && clock.Speed == .5, "Invalid speed changed clock");
        clock.Seek(long.MaxValue - 3); clock.SetSpeed(2); time.Ticks += 2;
        Check(clock.Cursor == long.MaxValue && !clock.Playing, "End must clamp and pause");
        var sequence = new LocalReplayClock(new TimelineDefinition { name = "frame", time_type = "sequence", range = new long[] { 0, 1000 } }, time);
        sequence.SetSpeed(2); sequence.SetPlaying(true); time.Ticks += time.Frequency;
        Check(sequence.Cursor == 60, "Sequence 30Hz reference behavior");
        sequence.Suspend(); long saved = sequence.Cursor; time.Ticks += 100 * time.Frequency;
        Check(sequence.Cursor == saved && !sequence.Playing, "Background time advanced playback");
        Reject(() => sequence.Seek(1001));
        Check(sequence.Cursor == saved, "Invalid seek changed cursor");
        var navigation = new LocalReplayClock(new TimelineDefinition { name = "@static_navigation", time_type = "sequence", range = new long[] { 0, 0 },
            navigation = new TimelineDefinition.NavigationClock { kind = "static", source = "derived_ui", label = "Static navigation" } }, time);
        try { navigation.SetPlaying(true); throw new Exception("Static playback accepted"); } catch (InvalidOperationException) { }
        try { navigation.SetSpeed(2); throw new Exception("Static speed accepted"); } catch (InvalidOperationException) { }
        Check(navigation.Cursor == 0 && navigation.Speed == 1 && !navigation.Playing, "Static clock mutated");
        var extremeTime = new FakeTime { Ticks = long.MinValue, Frequency = 1 };
        var extreme = new LocalReplayClock(new TimelineDefinition { name = "log_time", time_type = "temporal", range = new[] { long.MinValue, long.MaxValue } }, extremeTime);
        extreme.SetSpeed(10); extreme.SetPlaying(true); extremeTime.Ticks = long.MaxValue;
        Check(extreme.Cursor == long.MaxValue && !extreme.Playing, "Full-range monotonic delta overflowed");
    }

    public static async Task RunPrepared(string root)
    {
        var supported = new HashSet<string>(new[] { "component_rows_v1", "query_anchors_v1", "entity_attachments", "multi_view", "recorded_blueprint", "retained_placements", "instance_poses", "typed_depth", "rich_series", "capsule_dimensions", "line_radii", "transform_axes", "arrow_radii", "tensor_slices", "graph_panels", "geo_maps", "state_timelines", "bar_charts", "component_mappings", "table_panels", "splats", "volumes", "volume_f16" });
        var manifest = new PackageManifest(File.ReadAllBytes(Path.Combine(root, "manifest.json")), supported);
        using var store = new LocalPackageStore(root, manifest);
        await store.VerifyAsync(default);
        await PackageVerifier.VerifyAsync(store, default);
        using var backend = await LocalReplayBackend.OpenAsync(store, 256L * 1024 * 1024, default);
        foreach (string name in manifest.Timelines)
        {
            int number = manifest.Timelines.ToList().IndexOf(name);
            uint file = manifest.Files.Values.Single(f => f.Path == $"timelines/{number:D4}/directory.json").Id;
            var timeline = await PackageTimelineReader.OpenAsync(store, file, default);
            using(var counted=new CountingStore(store))
            using(var workerBackend=await LocalReplayBackend.OpenAsync(counted,256L*1024*1024,default))
            {
                var prior=SynchronizationContext.Current;var owner=new SynchronizationContext();
                counted.ForbiddenContext=owner;Task<PreparedLocalFrame> preparation;
                try{SynchronizationContext.SetSynchronizationContext(owner);preparation=workerBackend.PrepareAsync(name,timeline.Bounds.Start,default);}
                finally{SynchronizationContext.SetSynchronizationContext(prior);}
                using var frame=await preparation;
                Check(frame.Cursor==timeline.Bounds.Start,"Background preparation changed exact target");
            }
            JObject? firstScene = null;
            foreach (long target in new[] { timeline.Bounds.Start, timeline.Bounds.End, timeline.Bounds.Start })
            {
                using var frame = await backend.PrepareAsync(name, target, default);
                Check(backend.IsCurrent(frame) && frame.Scene.Cursor == target && frame.Scene.Representations.Count > 0, "Prepared package did not produce a complete source candidate");
                var scene = JObject.FromObject(frame.Snapshot);
                if (target == timeline.Bounds.Start)
                {
                    if (firstScene == null) firstScene = scene;
                    else Check(JToken.DeepEquals(firstScene, scene), "Prepared source A→B→A changed semantic state");
                }
                Console.WriteLine($"Prepared {name}@{target}: {frame.Scene.Representations.Count} representations; {frame.FramedBytes} framed bytes");
            }
        }
        Check(backend.RetainedFramedBytes == 0, "Prepared source leaked resources after presentation release");
        using (var session = new RerunXRSession())
        {
            var clock = new FakeTime();
            await session.OpenLocalAsync(store, default, clock, allowDiagnostics: true);
            Check(session.IsLocal && session.Hello == null && TransportTestAccess.Get(session) == null, "Local facade created a WebSocket or fabricated a host hello");
            Check(session.Scene.Entities.Count == 0 && session.PendingLocalFrame != null && session.PresentedRevision == 0, "Loading published an unstaged local scene");
            session.CommitLocalPresentation(session.SceneRevision);
            var initial = JObject.FromObject(session.Scene.Entities.Values.First());
            var active = session.ActiveTimeline!;
            long query = session.QueryGeneration, revision = session.SceneRevision;
            Check(!session.SupportsDynamicQuality,"Local source advertised dynamic quality");
            var fixedProfile=session.FixedReplayProfile?.DeepClone();
            try{await session.SetClassRatesAsync(new Dictionary<string,int>{{"points",1}},default);throw new Exception("Local class rate changed");}catch(NotSupportedException){}
            try{await session.SetSplatQualityAsync(1234,null,default);throw new Exception("Local splat quality changed");}catch(NotSupportedException){}
            await session.SelectRecordingAsync(store.Manifest.StoreId,default);
            try{await session.SelectRecordingAsync("other-package",default);throw new Exception("Local recording identity changed");}catch(ArgumentException){}
            Check(query==session.QueryGeneration&&revision==session.SceneRevision&&JToken.DeepEquals(fixedProfile,session.FixedReplayProfile)&&TransportTestAccess.Get(session)==null,"Rejected typed local command changed source/quality or created transport");
            long invalid = active.Bounds.End < long.MaxValue ? active.Bounds.End + 1 : active.Bounds.Start - 1;
            try { await session.SeekAsync(active.name, invalid, default); throw new Exception("Out-of-range local seek succeeded"); }
            catch (ArgumentOutOfRangeException) { }
            Check(session.QueryGeneration == query && session.SceneRevision == revision, "Rejected seek changed local generations");
            await session.SeekAsync(active.name, active.Bounds.End, default);
            Check(session.Scene.Cursor == active.Bounds.Start && session.PendingLocalFrame!.Cursor == active.Bounds.End, "Candidate replaced the presented cursor before commit");
            session.MarkPresented(session.SceneRevision);
            await session.SeekAsync(active.name, active.Bounds.Start, default);
            session.MarkPresented(session.SceneRevision);
            Check(JToken.DeepEquals(initial, JObject.FromObject(session.Scene.Entities.Values.First())), "Facade A→B→A changed source state");
            var views = session.SubscribedViews.ToArray();
            await session.SetViewsAsync(Array.Empty<uint>(), default);
            Check(session.PendingLocalFrame!.FramedBytes == 0, "Hidden local views demanded asset bytes");
            session.MarkPresented(session.SceneRevision);
            Check(session.Scene.Entities.Count == 0, "Empty local subscription retained visible entities");
            await session.SetViewsAsync(views, default); session.MarkPresented(session.SceneRevision);
            if(!active.IsNavigation)
            {
                await session.SeekAsync(active.name,active.Bounds.Start,default,false);session.MarkPresented(session.SceneRevision);
                await session.SetPlayingAsync(true,default);
                // Advance the clock across the next data boundary without pumping
                // a new published time snapshot; pause must inspect the sampled clock.
                clock.Ticks+=clock.Frequency*100;
                await session.SetPlayingAsync(false,default);
                Check(session.LocalPresentationCoversCursor&&session.Timeline.Current.mode=="paused","Pause froze an uncovered cursor after a between-frame clock boundary");
                Console.WriteLine("PASS: pause samples the actual clock before checking presented-frame coverage");
                await session.SetSpeedAsync(2,default);await session.SetPlayingAsync(true,default);
                session.SetLocalSuspended(true);
                long frozen=session.Timeline.Current.t, suspendedQuery=session.QueryGeneration;
                Check(session.LocalSuspended&&session.LocalPlayingIntent&&session.Timeline.Current.mode=="paused","Suspension lost play intent or kept running");
                clock.Ticks+=60000000000;session.PumpLocalClock();await session.AdvanceLocalAsync(default);
                Check(session.Timeline.Current.t==frozen&&session.QueryGeneration==suspendedQuery,"Background elapsed time advanced local playback or prepared another frame");
                session.SetLocalSuspended(false);
                Check(!session.LocalSuspended&&session.Timeline.Current.t==frozen&&session.Timeline.Current.speed==2,"Resume included background elapsed time or lost speed");
                session.SetLocalSuspended(true);
                await session.SetPlayingAsync(false,default);
                session.SetLocalSuspended(false);
                Check(!session.LocalPlayingIntent&&session.Timeline.Current.mode=="paused","Paused intent resumed unexpectedly");
                session.SetLocalSuspended(true);
                await session.SeekAsync(active.name,active.Bounds.Start,default,true);session.MarkPresented(session.SceneRevision);
                clock.Ticks+=60000000000;session.PumpLocalClock();
                Check(session.Timeline.Current.t==active.Bounds.Start&&session.LocalPlayingIntent,"Commit during suspension started the clock or discarded intent");
                session.SetLocalSuspended(false);await session.SetPlayingAsync(false,default);
                Console.WriteLine("PASS: local suspension freezes background elapsed time, admissions and committed candidates while preserving speed/play intent");
            }
            if(!active.IsNavigation)
            {
                uint file=manifest.Files.Values.Single(f=>f.Path=="timelines/"+manifest.Timelines.ToList().IndexOf(active.name).ToString("D4")+"/directory.json").Id;
                var reader=await PackageTimelineReader.OpenAsync(store,file,default);
                long? boundary=await reader.NextTransitionAsync(active.Bounds.Start,default);
                if(boundary.HasValue&&boundary.Value<active.Bounds.End)
                {
                    await session.SeekAsync(active.name,active.Bounds.Start,default,false);session.MarkPresented(session.SceneRevision);
                    await session.SetSpeedAsync(1,default);await session.SetPlayingAsync(true,default);
                    clock.Ticks+=checked((long)((decimal)boundary.Value-active.Bounds.Start))+1;session.PumpLocalClock();
                    Check(session.LocalBuffering&&session.PendingLocalFrame==null,"Pause underrun regression did not exercise an unprepared boundary");
                    await session.SetPlayingAsync(false,default);long paused=session.Timeline.Current.t;
                    clock.Ticks+=1000000000;session.PumpLocalClock();
                    Check(session.Timeline.Current.mode=="paused"&&session.Timeline.Current.t==paused&&!session.LocalPlayingIntent,"Pause during an unprepared underrun left the monotonic clock running");
                    Console.WriteLine("PASS: Pause stops the clock immediately at an unprepared overdue boundary");
                }
            }
            if(!active.IsNavigation){
                session.LocalPredictiveLookahead=true;
                uint predictiveDirectory=manifest.Files.Values.Single(f=>f.Path=="timelines/"+manifest.Timelines.ToList().IndexOf(active.name).ToString("D4")+"/directory.json").Id;
                var predictiveReader=await PackageTimelineReader.OpenAsync(store,predictiveDirectory,default);
                long? firstChange=await predictiveReader.NextTransitionAsync(active.Bounds.Start,default);
                foreach(double multiplier in new[]{3d,5d,10d}){
                    await session.SeekAsync(active.name,active.Bounds.Start,default,false);session.MarkPresented(session.SceneRevision);
                    await session.SetSpeedAsync(multiplier,default);await session.SetPlayingAsync(true,default);await session.AdvanceLocalAsync(default);
                    var predicted=session.PendingLocalFrame!;
                    Check(predicted.Cursor>session.Timeline.Current.t,"High-speed preparation did not lead the clock");
                    session.MarkLocalCandidateStaged(session.SceneRevision);
                    if(firstChange.HasValue&&firstChange.Value<predicted.Cursor){
                        clock.Ticks+=(long)decimal.Ceiling(((decimal)firstChange.Value-active.Bounds.Start+1)*clock.Frequency/(active.time_type=="temporal"?1000000000m:30m)/(decimal)multiplier);
                        session.PumpLocalClock();
                        Check(session.LocalBuffering,"Predictive due-time test did not cross the old front boundary");
                    }
                    Check(!session.LocalCandidateDue,"Predicted frame became due before its timestamp");
                    bool premature=false;try{session.CommitLocalPresentation(session.SceneRevision);}catch(InvalidOperationException){premature=true;}
                    Check(premature,"Future scene was committed before its exact clock");
                    await session.AdvanceLocalAsync(default);
                    long exactBefore=session.Timeline.Current.t;long? frontBefore=session.Scene.Cursor;
                    await session.SetSpeedAsync(1,default);
                    Check(session.Timeline.Current.t==exactBefore&&session.Scene.Cursor==frontBefore&&session.PendingLocalFrame==null&&session.FutureLocalFrame==null,"Slowing playback retained a distant future frame or changed the clock/front");
                    await session.SetPlayingAsync(false,default);
                }
                session.LocalPredictiveLookahead=false;
                Console.WriteLine("PASS: 3/5/10x predictive preparation never presents early; slowdown preserves exact clock/front and cancels futures");
            }
            int lookaheadRuns=0;
            foreach(double speed in new[]{.5,1.0,2.0,3.0,5.0,10.0}){
                await session.SeekAsync(active.name,active.Bounds.Start,default,false);session.MarkPresented(session.SceneRevision);
                await session.SetSpeedAsync(speed,default);await session.SetPlayingAsync(true,default);
                await session.AdvanceLocalAsync(default);
                var next=session.PendingLocalFrame;
                if(next==null)continue;
                lookaheadRuns++;
                Check(next.Cursor>active.Bounds.Start&&!session.LocalBuffering,"Lookahead buffered before its deadline");
                Check(session.LocalPresentationCoversCursor,"Initial presented epoch does not cover the clock");
                long future=next.Cursor;
                session.MarkLocalCandidateStaged(session.SceneRevision);
                clock.Ticks+=checked((long)decimal.Ceiling(((decimal)future-active.Bounds.Start)/((decimal)speed)))+1;
                session.PumpLocalClock();long expected=session.Timeline.Current.t;
                Check(session.LocalCandidateDue&&!session.LocalBuffering,"Ready lookahead entered buffering");
                Check(!session.LocalPresentationCoversCursor,"Expired front epoch still claims the next state boundary");
                session.MarkPresented(session.SceneRevision);
                Check(session.Scene.Cursor==future&&session.Timeline.Current.t==expected,"Commit reanchored a healthy playback clock");
                long generation=session.QueryGeneration;
                session.PumpLocalClock();Check(session.QueryGeneration==generation,"Clock-only tick reconstructed a scene");
                await session.SetPlayingAsync(false,default);
            }
            await session.SeekAsync(active.name,active.Bounds.Start,default,false);session.MarkPresented(session.SceneRevision);
            await session.SetSpeedAsync(1,default);await session.SetPlayingAsync(true,default);await session.AdvanceLocalAsync(default);
            if(session.PendingLocalFrame!=null)
            {
                var due=session.PendingLocalFrame;
                long queryBefore=session.QueryGeneration;
                await session.AdvanceLocalAsync(default);
                Check(session.PendingLocalFrame==due&&session.LocalReplayDiagnostics.Value<int>("future_states")<=2,"Preparation replaced active candidate or exceeded front plus two");
                Check(session.QueryGeneration==queryBefore,"Playback lookahead invalidated a useful candidate generation");
                clock.Ticks+=checked((long)((decimal)active.Bounds.End-active.Bounds.Start))+1;
                session.PumpLocalClock();
                Check(session.LocalBuffering&&session.Timeline.Current.t==active.Bounds.End&&session.Scene.Cursor==active.Bounds.Start,"Renderer stall froze playback time or changed coherent front");
                long suspendedAt=session.Timeline.Current.t;
                session.SetLocalSuspended(true);clock.Ticks+=60000000000;session.SetLocalSuspended(false);
                Check(session.Timeline.Current.t==suspendedAt&&session.LocalPlayingIntent,"Suspending an overdue frame rewound time or lost resume intent");
                session.MarkLocalCandidateStaged(session.SceneRevision);session.MarkPresented(session.SceneRevision);
                Check(session.Scene.Cursor==due.Cursor&&session.Timeline.Current.t==active.Bounds.End,"Late commit reanchored the monotonic clock");
                // Drain the one prepared state and catch up directly. Reconstruction still applies
                // all intervening transactions; the paused exact reverse target remains unchanged.
                for(int attempts=0;attempts<4&&!session.LocalPresentationCoversCursor;attempts++)
                {
                    await session.AdvanceLocalAsync(default);
                    if(session.PendingLocalFrame!=null){session.MarkLocalCandidateStaged(session.SceneRevision);session.MarkPresented(session.SceneRevision);}
                }
                Check(session.Scene.Cursor==active.Bounds.End&&session.LocalPresentationCoversCursor&&!session.LocalPlayingIntent,"Overdue replay did not converge coherently to finite end");
                Check(session.LocalReplayDiagnostics.Value<long>("coalesced_presentations")>0||due.Cursor==active.Bounds.End,"Overdue presentations were not counted");
                await session.SeekAsync(active.name,active.Bounds.Start,default,false);session.MarkPresented(session.SceneRevision);
                Check(JToken.DeepEquals(initial,JObject.FromObject(session.Scene.Entities.Values.First())),"Coalescing changed original source state or exact reverse seek");
                await session.SetPlayingAsync(true,default);await session.AdvanceLocalAsync(default);await session.AdvanceLocalAsync(default);
                await session.SetPlayingAsync(false,default);
                Check(session.PendingLocalFrame==null&&session.LocalReplayDiagnostics.Value<int>("future_states")==0&&!session.LocalPlayingIntent,"Pause retained obsolete playback candidates");
            }
            if(!active.IsNavigation)
            {
                await session.SeekAsync(active.name,active.Bounds.Start,default,false);session.MarkPresented(session.SceneRevision);
                await session.SetPlayingAsync(true,default);await session.AdvanceLocalAsync(default);await session.AdvanceLocalAsync(default);
                if(session.PendingLocalFrame!=null&&session.FutureLocalFrame!=null)
                {
                    var newest=session.FutureLocalFrame;
                    clock.Ticks+=checked((long)((decimal)active.Bounds.End-active.Bounds.Start))+1;session.PumpLocalClock();
                    session.MarkLocalCandidateStaged(session.SceneRevision);
                    var pending=session.PendingLocalFrame;
                    bool camerasUnchanged=pending.Scene.Representations.Where(e=>e.kind=="image"||e.kind=="image_overlay_panel").SelectMany(e=>e.blob_ids).SequenceEqual(newest.Scene.Representations.Where(e=>e.kind=="image"||e.kind=="image_overlay_panel").SelectMany(e=>e.blob_ids));
                    Check(session.CoalesceOverdueLocalPresentation()==camerasUnchanged&&session.PendingLocalFrame==(camerasUnchanged?newest:pending)&&session.Scene.Cursor==active.Bounds.Start,"Coalescing discarded useful camera presentation or changed coherent front");
                    long selectedCursor=session.PendingLocalFrame!.Cursor;
                    session.MarkLocalCandidateStaged(session.SceneRevision);session.MarkPresented(session.SceneRevision);
                    Check(session.Scene.Cursor==selectedCursor,"Coalescing lost selected complete state");
                }
                await session.SetPlayingAsync(false,default);
                foreach(double multiplier in new[]{3d,5d,10d})
                {
                    await session.SeekAsync(active.name,active.Bounds.Start,default,false);session.MarkPresented(session.SceneRevision);
                    await session.SetSpeedAsync(multiplier,default);await session.SetPlayingAsync(true,default);
                    await session.AdvanceLocalAsync(default);await session.AdvanceLocalAsync(default);
                    if(session.PendingLocalFrame!=null&&session.FutureLocalFrame!=null){
                        var replacement=session.FutureLocalFrame;
                        clock.Ticks+=checked((long)((decimal)active.Bounds.End-active.Bounds.Start))+1;session.PumpLocalClock();
                        Check(session.CoalesceOverdueLocalPresentation(beforeStaging:true)&&session.PendingLocalFrame==replacement,"High-speed replay uploaded an obsolete candidate");
                        Check(session.Scene.Cursor==active.Bounds.Start&&session.LocalReplayDiagnostics.Value<int>("future_states")<=2,"High-speed coalescing changed front or grew queue");
                        session.MarkLocalCandidateStaged(session.SceneRevision);session.MarkPresented(session.SceneRevision);
                        Check(session.Scene.Cursor==replacement.Cursor,"High-speed replacement lost coherent state");
                    }
                    await session.SetPlayingAsync(false,default);
                }
                await session.SeekAsync(active.name,active.Bounds.End,default,false);session.MarkPresented(session.SceneRevision);
                await session.SetSpeedAsync(2,default);
                await session.SetPlayingAsync(true,default);
                Check(session.PendingLocalFrame?.Cursor==active.Bounds.Start&&session.Scene.Cursor==active.Bounds.End,"End Play did not stage start while retaining coherent end front");
                session.MarkPresented(session.SceneRevision);
                Check(session.Scene.Cursor==active.Bounds.Start&&session.LocalPlayingIntent&&session.Timeline.Current.mode=="playing"&&session.Timeline.Current.speed==2,"End Play did not restart at exact start with retained speed");
                await session.SetPlayingAsync(false,default);
            }
            if(!active.IsNavigation&&active.Bounds.End>active.Bounds.Start){
                await session.SeekAsync(active.name,active.Bounds.End-1,default,false);
                bool finalInterval=!session.PendingLocalFrame!.NextCursor.HasValue;
                session.MarkPresented(session.SceneRevision);
                if(finalInterval){
                    await session.SetPlayingAsync(true,default);
                    Check(session.LocalPlayingIntent,"Final source interval failed to start");
                    clock.Ticks+=60000000000;
                    session.PumpLocalClock();
                    Check(session.Timeline.Current.t==active.Bounds.End&&session.Timeline.Current.mode=="paused"&&!session.LocalPlayingIntent,"Clock published finite end before reconciling exhausted play intent");
                    Console.WriteLine("PASS: finite end clock snapshot clears exhausted play intent before owner advance/toggle");
                }
            }
            Console.WriteLine($"Local lookahead speed cases exercised: {lookaheadRuns}; clock continuity and underrun checks passed");
        }
        var admissionTimeline=manifest.DefaultTimeline;
        uint admissionDirectory=manifest.Files.Values.Single(f=>f.Path=="timelines/"+manifest.Timelines.ToList().IndexOf(admissionTimeline).ToString("D4")+"/directory.json").Id;
        var admissionReader=await PackageTimelineReader.OpenAsync(store,admissionDirectory,default);
        using(var first=await backend.PrepareAsync(admissionTimeline,admissionReader.Bounds.Start,default))
        using(var last=await backend.PrepareAsync(admissionTimeline,admissionReader.Bounds.End,default))
        if(last.FramedBytes>first.FramedBytes&&first.FramedBytes>0)
        {
            using var constrained=new RerunXRSession(first.FramedBytes);var clock=new FakeTime();
            await constrained.OpenLocalAsync(store,default,clock,true);constrained.CommitLocalPresentation(constrained.SceneRevision);
            if(!constrained.ActiveTimeline!.IsNavigation)
            {
                await constrained.SetPlayingAsync(true,default);clock.Ticks=long.MaxValue;constrained.PumpLocalClock();
                await constrained.AdvanceLocalAsync(default);
                Check(constrained.LocalReplayDiagnostics.Value<bool>("resource_admission_deferred")&&constrained.Scene.Cursor==admissionReader.Bounds.Start,"Memory pressure published a partial front or failed optional preparation");
                Check(constrained.LocalReplayDiagnostics.Value<long>("retained_framed_bytes")<=first.FramedBytes,"Deferred preparation leaked resource reservations");
                await constrained.SetPlayingAsync(false,default);
                Check(!constrained.LocalPlayingIntent&&constrained.PendingLocalFrame==null,"Pause blocked under preparation memory pressure");
            }
        }
        Console.WriteLine("PASS: actual prepared RRD -> socket-free portable candidate loading, shared typed validation and A→B→A");
    }

    public static async Task RunGenerated(string root)
    {
        var manifest = new PackageManifest(File.ReadAllBytes(Path.Combine(root, "manifest.json")), new HashSet<string> { "scene_v1" });
        using var store = new LocalPackageStore(root, manifest);
        await store.VerifyAsync(default);
        await PackageVerifier.VerifyAsync(store, default);
        uint directory = manifest.Files.Values.Single(f => f.Path == "timelines/0000/directory.json").Id;
        var timeline = await PackageTimelineReader.OpenAsync(store, directory, default);
        var assets = await PackageAssetReader.OpenAsync(store, manifest.Files.Values.Single(f => f.Path == "blobs/directory.json").Id, default);
        foreach (long i in new long[] { 599, 0, 257, 256, 258, 1, 598, 257, 0, 599 })
        {
            var state = await timeline.ReconstructAsync(long.MinValue + i * 10 + 3, default);
            var scene = state.Snapshot;
            Check(state.Time == long.MinValue + i * 10 && (long)scene.entities[0].Parameters["value"]! == i, "Rust-writer/C# reverse reconstruction");
            Check(scene.entities.Length == 2 && scene.entities[0].blob_ids[0] == scene.entities[1].blob_ids[0], "Shared package resource");
            byte[] bytes = await assets.ReadBlobAsync(scene.entities[0].blob_ids[0], default);
            var header = BinaryHeader.Read(bytes);
            Check(header.EntityIndex == 0 && new PointTile(bytes).Count == 2, "Canonical real typed blob");
            var validated = new SceneState(); validated.Apply(scene);
            BlobValidator.Validate(header, bytes, 1, _ => false, validated, new BlobCache(1024 * 1024));
        }
        Check(await timeline.NeighborAsync(long.MinValue + 2560, 1, default) == long.MinValue + 2570, "Generated strict source step");
        using (var backend = await LocalReplayBackend.OpenAsync(store, 1024 * 1024, default))
        {
            using var first = await backend.PrepareAsync("log_time", long.MinValue, default);
            using var last = await backend.PrepareAsync("log_time", long.MinValue + 5990, default);
            ulong shared = first.Snapshot.entities[0].blob_ids[0];
            Check(ReferenceEquals(first.Blobs.Get(shared), last.Blobs.Get(shared)), "Local candidates copied shared framed bytes");
            Check(backend.RetainedFramedBytes == first.FramedBytes && !backend.IsCurrent(first) && backend.IsCurrent(last), "Shared admission or latest candidate generation");
            first.Dispose();
            Check(backend.RetainedFramedBytes == last.FramedBytes, "Releasing old frame removed shared candidate data");
            last.Dispose();
            Check(backend.RetainedFramedBytes == 0, "Local candidate leases leaked framed bytes");
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            try { using var ignored = await backend.PrepareAsync("log_time", long.MinValue, cancellation.Token); throw new Exception("Cancelled local preparation succeeded"); }
            catch (OperationCanceledException) { }
            Check(backend.RetainedFramedBytes == 0, "Cancelled candidate leaked resource admission");
            using var reverse = await backend.PrepareAsync("log_time", long.MinValue, default);
            Check(reverse.Scene.Cursor == long.MinValue && backend.IsCurrent(reverse), "Reverse local preparation after cancellation");
        }
        using (var insufficient = await LocalReplayBackend.OpenAsync(store, 1, default))
        {
            try { using var ignored = await insufficient.PrepareAsync("log_time", long.MinValue, default); throw new Exception("Resource admission accepted an oversized frame"); }
            catch (InvalidDataException) { }
            Check(insufficient.RetainedFramedBytes == 0, "Rejected candidate leaked read reservation");
        }
        Check(store.ReservedReadBytes == 0, "Generated reads leaked reservation");
        // Two individually admissible10MiB reads must queue behind the16MiB ordinary budget.
        // This exercises transport admission only; the synthetic scratch file is not published.
        var pressureBytes = new byte[10 * 1024 * 1024];
        string pressurePath = Path.Combine(root, "blobs", "read-pressure.pack");
        await File.WriteAllBytesAsync(pressurePath, pressureBytes);
        try
        {
            var pressureMetadata = manifest.Metadata;
            uint fileId = manifest.Files.Keys.Max() + 1;
            ((JArray)pressureMetadata["files"]!).Add(new JObject { ["id"] = fileId, ["path"] = "blobs/read-pressure.pack", ["length"] = pressureBytes.Length, ["sha256"] = PackageManifest.ComputeHash(pressureBytes) });
            var pressureManifest = new PackageManifest(Encoding.UTF8.GetBytes(pressureMetadata.ToString(Formatting.None)), new HashSet<string> { "scene_v1" });
            using var pressureStore = new LocalPackageStore(root, pressureManifest);
            var reads = await Task.WhenAll(pressureStore.ReadAsync(fileId, 0, pressureBytes.Length, default), pressureStore.ReadAsync(fileId, 0, pressureBytes.Length, default));
            Check(reads.All(b => b.Length == pressureBytes.Length && b[0] == 0 && b[b.Length - 1] == 0) && pressureStore.ReservedReadBytes == 0, "Concurrent read pressure failed or leaked admission");
        }
        finally { File.Delete(pressurePath); }
        Console.WriteLine("PASS: Rust-written packs -> C# paged reconstruction, checkpoint boundaries, canonical shared PNTS and source stepping");
    }
}
