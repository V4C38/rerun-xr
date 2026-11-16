#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Packages;

namespace RerunXR.Client.Replay
{
    /// <summary>Explicit lease on a complete validated candidate. Keep it alive until all presentation
    /// users release its Scene/Blobs. Disposing returns its resources to the shared byte admission.</summary>
    public sealed class PreparedLocalFrame : IDisposable
    {
        Action? release;
        Func<ulong,CancellationToken,Task<byte[]>>? acquireResource;
        Action<byte[]>? attachDerivedResource;
        public long Generation { get; }
        public string Timeline { get; }
        public long Cursor { get; }
        public long? NextCursor {get;internal set;}
        SceneSnapshot? snapshot;
        SceneEntity[]? originalEntities;
        SceneState? scene;
        BlobCache? blobs;
        JObject? blueprint;
        JToken? provenance;
        internal IReadOnlyList<SceneEntity> OriginalEntities=>originalEntities??throw new ObjectDisposedException(nameof(PreparedLocalFrame));
        public SceneSnapshot Snapshot => snapshot ?? throw new ObjectDisposedException(nameof(PreparedLocalFrame));
        public SceneState Scene => scene ?? throw new ObjectDisposedException(nameof(PreparedLocalFrame));
        public BlobCache Blobs => blobs ?? throw new ObjectDisposedException(nameof(PreparedLocalFrame));
        public JObject Blueprint => blueprint ?? throw new ObjectDisposedException(nameof(PreparedLocalFrame));
        public JToken Provenance => provenance ?? throw new ObjectDisposedException(nameof(PreparedLocalFrame));
        public long FramedBytes => Blobs.Bytes;
        public bool Disposed => release == null;
        internal PreparedLocalFrame(long generation, string timeline, long cursor, SceneSnapshot snapshot,
            SceneState scene, BlobCache blobs, JObject blueprint, JToken provenance,SceneEntity[] originalEntities, Action release,Func<ulong,CancellationToken,Task<byte[]>> acquireResource,Action<byte[]> attachDerivedResource)
        {
            Generation = generation; Timeline = timeline; Cursor = cursor; this.snapshot = snapshot;
            this.scene = scene; this.blobs = blobs; this.blueprint = blueprint; this.provenance = provenance;this.originalEntities=originalEntities; this.release = release;this.acquireResource=acquireResource;this.attachDerivedResource=attachDerivedResource;
        }
        internal Task<byte[]> AcquireResourceAsync(ulong id,CancellationToken cancellation)
            => (acquireResource??throw new ObjectDisposedException(nameof(PreparedLocalFrame)))(id,cancellation);
        internal void AttachDerivedResource(byte[] bytes)
            => (attachDerivedResource??throw new ObjectDisposedException(nameof(PreparedLocalFrame)))(bytes);
        public void Dispose()
        {
            var action = Interlocked.Exchange(ref release, null);
            if (action == null) return;
            snapshot = null;originalEntities=null; scene = null; blobs = null; blueprint = null; provenance = null;acquireResource=null;attachDerivedResource=null;
            action();
        }
    }

    /// <summary>Socket-free, latest-request-wins package reconstruction. Admission counts shared
    /// framed byte arrays once across every outstanding candidate/presentation lease. Renderer
    /// staging/native/GPU accounting belongs to the presentation coordinator.</summary>
    public sealed class LocalReplayBackend : IDisposable
    {
        sealed class Resource { public byte[] Bytes = Array.Empty<byte>(); public int References; public bool Validated; }
        readonly IPackageStore store;
        readonly PackageAssetReader assets;
        readonly ExampleLoadMetrics? loadMetrics;
        readonly long byteLimit;
        readonly HashSet<string> extensions;
        readonly object stateGate = new object();
        readonly SemaphoreSlim worker = new SemaphoreSlim(1, 1);
        readonly Dictionary<ulong, Resource> resources = new Dictionary<ulong, Resource>();
        readonly Dictionary<string, HashSet<ulong>> loans = new Dictionary<string, HashSet<ulong>>();
        CancellationTokenSource? pending;
        long generation, bytes, peakBytes;
        int outstandingFrames;
        bool disposed;
        string? currentTimeline;
        PackageTimelineReader? timeline;
        public int CachedStateBytes => timeline?.CachedStateBytes??0;
        public int CachedIndexBytes => assets.CachedIndexBytes+(timeline?.CachedRecordBytes??0);
        public long RetainedFramedBytes { get { lock (stateGate) return bytes; } }
        public long PeakFramedBytes { get { lock (stateGate) return peakBytes; } }

        LocalReplayBackend(IPackageStore store, PackageAssetReader assets, long byteLimit)
        {
            if (byteLimit < 1 || byteLimit > 512L * 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(byteLimit));
            this.store = store; this.assets = assets; this.byteLimit = byteLimit;
            loadMetrics = (store as LocalPackageStore)?.LoadMetrics;
            extensions = new HashSet<string>(PackageManifest.Array(store.Manifest.Metadata["extensions"]).Select(v => PackageManifest.Text(v, 256)));
        }
        public static async Task<LocalReplayBackend> OpenAsync(IPackageStore store, long framedByteLimit, CancellationToken cancellation)
        {
            var directory = store.Manifest.Files.Values.SingleOrDefault(f => f.Path == "blobs/directory.json")
                ?? throw new InvalidDataException("Missing blob directory");
            var assets = await PackageAssetReader.OpenAsync(store, directory.Id, cancellation).ConfigureAwait(false);
            return new LocalReplayBackend(store, assets, framedByteLimit);
        }
        internal static bool IsAdmissionFailure(Exception error) => error is InvalidDataException && error.Data.Contains("LocalResourceBudget");
        static InvalidDataException AdmissionFailure(string message)
        {
            var error=new InvalidDataException(message);error.Data["LocalResourceBudget"]=true;return error;
        }
        public bool IsCurrent(PreparedLocalFrame frame)
        {
            lock (stateGate) return !disposed && !frame.Disposed && frame.Generation == generation;
        }

        public async Task<PreparedLocalFrame> PrepareAsync(string timelineId, long cursor, CancellationToken cancellation, IReadOnlyCollection<uint>? views = null, bool continuation = false)
        {
            CancellationTokenSource lifetime;
            CancellationTokenSource? previous;
            long request;
            lock (stateGate)
            {
                if (disposed) throw new ObjectDisposedException(nameof(LocalReplayBackend));
                if (!store.Manifest.Timelines.Contains(timelineId)) throw new ArgumentException("Timeline was not exported", nameof(timelineId));
                lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                previous = pending; pending = lifetime; request = continuation ? generation : checked(++generation);
            }
            Cancel(previous);
            // Cached reads can complete synchronously. Keep reconstruction, typed
            // materialization and validation off the presentation context as well.
            return await Task.Run(() => PrepareCoreAsync(timelineId, cursor, views, lifetime, request)).ConfigureAwait(false);
        }

        async Task<PreparedLocalFrame> PrepareCoreAsync(string timelineId, long cursor, IReadOnlyCollection<uint>? views,
            CancellationTokenSource lifetime, long request)
        {
            var token = lifetime.Token;
            var held = new List<ulong>();
            bool entered = false, transferred = false;
            try
            {
                await worker.WaitAsync(token).ConfigureAwait(false); entered = true;
                lock (stateGate) if (outstandingFrames >= 3) throw new InvalidDataException("Release the obsolete candidate before preparing another frame");
                if (currentTimeline != timelineId)
                {
                    int index = store.Manifest.Timelines.ToList().IndexOf(timelineId);
                    string path = "timelines/" + index.ToString("D4", System.Globalization.CultureInfo.InvariantCulture) + "/directory.json";
                    var file = store.Manifest.Files.Values.SingleOrDefault(f => f.Path == path) ?? throw new InvalidDataException("Missing timeline directory");
                    var candidate = await PackageTimelineReader.OpenAsync(store, file.Id, token).ConfigureAwait(false);
                    if (candidate.TimelineId != timelineId) throw new InvalidDataException("Timeline directory identity mismatch");
                    timeline = candidate; currentTimeline = timelineId;
                }
                Packages.PackageState state;
                using (loadMetrics?.Measure("reconstruction"))
                using (new ReplayTrace.Scope(ReplayStage.Reconstruction, request, request))
                    state = await timeline!.ReconstructAsync(cursor, token).ConfigureAwait(false);
                long? nextCursor=await timeline.NextTransitionAsync(cursor,token).ConfigureAwait(false);
                SceneSnapshot snapshot;
                using(loadMetrics?.Measure("materialization"))
                using(new ReplayTrace.Scope(ReplayStage.Materialization,request,request))snapshot=state.SceneAt(cursor);
                var originalEntities=snapshot.entities;
                if (views != null) snapshot.entities = snapshot.entities.Where(e => views.Contains(e.view_id)).ToArray();
                var scene = new SceneState(store.Manifest.AllowLargeF16Volumes);
                using(loadMetrics?.Measure("metadata_validation"))
                using(new ReplayTrace.Scope(ReplayStage.MetadataValidation,request,request))scene.Apply(snapshot);
                var ids = scene.Representations.SelectMany(e => e.blob_ids.Concat(e.resource_blob_ids)).Distinct().OrderBy(id => id).ToArray();
                if (ids.Length > 65536) throw new InvalidDataException("Candidate resource count exceeds admission");
                var cache = new BlobCache(byteLimit); cache.SetRequired(ids);
                using (loadMetrics?.Measure("resource_prepare"))
                {
                    var missing = new List<PackageBlobRecord>();
                    foreach (ulong id in ids)
                    {
                        token.ThrowIfCancellationRequested();
                        byte[]? content = null;
                        lock (stateGate)
                        {
                            if (resources.TryGetValue(id, out var resource))
                            { resource.References++; content = resource.Bytes; held.Add(id); }
                        }
                        if (content != null) cache.Add(id, content);
                        else missing.Add(await assets.LookupAsync(id, token).ConfigureAwait(false));
                    }
                    // Content IDs are hashes, not physical positions. Resolve in ID order
                    // for the index cache, then read neighboring pack ranges together.
                    var ordered = missing.OrderBy(record => record.FileId).ThenBy(record => record.Offset).ThenBy(record => record.Id).ToArray();
                    for (int first = 0; first < ordered.Length; first += 2)
                    {
                        token.ThrowIfCancellationRequested();
                        int count = Math.Min(2, ordered.Length - first);
                        long unowned = 0;
                        for (int i = 0; i < count; i++) unowned += ordered[first + i].Length;
                        lock (stateGate)
                        {
                            if (unowned > byteLimit - bytes) throw AdmissionFailure("Candidate and retained presentation exceed the prepared resource budget");
                            bytes += unowned; peakBytes = Math.Max(peakBytes, bytes);
                        }
                        try
                        {
                            var reads = new Task<byte[]>[count];
                            for (int i = 0; i < count; i++)
                            {
                                var record = ordered[first + i];
                                // Explicit scheduling also overlaps authentication when a
                                // worker can otherwise complete cached reads synchronously.
                                reads[i] = Task.Run(async () =>
                                {
                                    using (new ReplayTrace.Scope(ReplayStage.ResourceRead, request, request, unchecked((long)record.Id)))
                                        return await assets.ReadBlobAsync(record, token).ConfigureAwait(false);
                                }, token);
                            }
                            // WhenAll drains every admitted job on failure/cancellation;
                            // the store and its root lease cannot be retired beneath it.
                            var contents = await Task.WhenAll(reads).ConfigureAwait(false);
                            token.ThrowIfCancellationRequested();
                            for (int i = 0; i < count; i++)
                            {
                                var record = ordered[first + i];
                                lock (stateGate)
                                {
                                    if (disposed || request != generation) throw new OperationCanceledException(token);
                                    if (resources.Count >= 65536) throw new InvalidDataException("Retained resource count exceeds admission");
                                    resources.Add(record.Id, new Resource { Bytes = contents[i], References = 1 });
                                    held.Add(record.Id); unowned -= record.Length;
                                }
                                cache.Add(record.Id, contents[i]);
                            }
                        }
                        finally { lock (stateGate) bytes -= unowned; }
                    }
                }
                await PackageWork.Run(() =>
                {
                    using var loadValidation = loadMetrics?.Measure("typed_validation");
                    using var validation = new ReplayTrace.Scope(ReplayStage.Validation, request, request);
                    foreach (ulong id in ids)
                    {
                        token.ThrowIfCancellationRequested(); var content = cache.Get(id)!;
                        bool validated;
                        lock (stateGate) validated = resources[id].Validated;
                        BlobValidator.Validate(BinaryHeader.Read(content), content, store.Manifest.PayloadMinor, extensions.Contains, scene, cache, validated);
                        lock (stateGate) resources[id].Validated = true;
                        if (BinaryHeader.Read(content).FourCC == "MESH")
                        {
                            ulong texture = MeshTile.ReadImmutable(content).TextureBlobId;
                            if (texture != 0)
                            {
                                var image = cache.Get(texture) ?? throw new InvalidDataException("Missing embedded mesh texture dependency");
                                _ = new ImageTile(image);
                                foreach (var owner in scene.Representations.Where(e => e.blob_ids.Contains(id)))
                                    if (!owner.resource_blob_ids.Contains(texture)) throw new InvalidDataException("Mesh texture was not declared by its scene owner");
                            }
                        }
                    }
                    scene.Apply(snapshot, cache);
                }, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                lock (stateGate)
                {
                    if (disposed || request != generation) throw new OperationCanceledException(token);
                    var frame = new PreparedLocalFrame(request, timelineId, cursor, snapshot, scene, cache, state.Blueprint, state.Provenance,originalEntities, () =>
                    {
                        Release(held);
                        lock (stateGate) outstandingFrames--;
                    },(id,ct)=>AcquireResourceAsync(request,cache,held,id,ct),content=>AttachDerivedResource(request,cache,held,content));
                    frame.NextCursor=nextCursor;
                    outstandingFrames++;
                    transferred = true;
                    return frame;
                }
            }
            finally
            {
                if (!transferred) Release(held);
                if (entered) worker.Release();
                lock (stateGate) { if (ReferenceEquals(pending, lifetime)) pending = null; }
                lifetime.Dispose();
            }
        }
        async Task<byte[]> AcquireResourceAsync(long request,BlobCache cache,List<ulong> held,ulong id,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            lock(stateGate)
            {
                if(disposed||request!=generation)throw new OperationCanceledException(cancellation);
                if(cache.Get(id) is byte[] existing)return existing;
                if(resources.TryGetValue(id,out var shared)){AttachResource(request,cache,held,id,shared.Bytes);return shared.Bytes;}
            }
            var record=await assets.LookupAsync(id,cancellation).ConfigureAwait(false);
            lock(stateGate)if(record.Length>byteLimit-bytes)throw AdmissionFailure("Tensor input and retained presentation exceed the prepared resource budget");
            var content=await assets.ReadBlobAsync(record,cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();AttachResource(request,cache,held,id,content);return content;
        }
        void AttachDerivedResource(long request,BlobCache cache,List<ulong> held,byte[] content)
        {
            // The only generated resource is a bounded scalar image. Original
            // volume data always comes through the manifest-pinned asset reader.
            var scalar=new ScalarImageTile(content);
            if(content.Length>ScalarImageTile.ValuesOffset+921600*4)throw new InvalidDataException("Derived tensor image exceeds admission");
            AttachResource(request,cache,held,scalar.Header.BlobId,content);
        }
        void AttachResource(long request,BlobCache cache,List<ulong> held,ulong id,byte[] content)
        {
            lock(stateGate)
            {
                if(disposed||request!=generation)throw new OperationCanceledException("Obsolete tensor candidate");
                if(cache.Get(id) is byte[] cached){if(!ReferenceEquals(cached,content)&&!cached.AsSpan().SequenceEqual(content))throw new InvalidDataException("Tensor resource identity collision");return;}
                bool shared=resources.TryGetValue(id,out var resource);
                if(shared&&!ReferenceEquals(resource!.Bytes,content)&&!resource.Bytes.AsSpan().SequenceEqual(content))throw new InvalidDataException("Derived tensor resource identity collision");
                if(!shared&&(content.LongLength>byteLimit-bytes||resources.Count>=65536))throw AdmissionFailure("Tensor candidate and retained presentation exceed the prepared resource budget");
                cache.SetRequired(held.Concat(new[]{id}));cache.Add(id,shared?resource!.Bytes:content);
                if(shared)resource!.References++;
                else{resources.Add(id,new Resource{Bytes=content,References=1});bytes+=content.LongLength;peakBytes=Math.Max(peakBytes,bytes);}
                held.Add(id);
            }
        }
        void Release(List<ulong> ids)
        {
            lock (stateGate) foreach (ulong id in ids)
                if (resources.TryGetValue(id, out var resource) && --resource.References == 0)
                { bytes -= resource.Bytes.LongLength; resources.Remove(id); }
        }
        /// <summary>Count CPU input arrays retained by renderer caches after a frame retires.</summary>
        public void RetainResources(string owner, IEnumerable<ulong> ids)
        {
            if (string.IsNullOrEmpty(owner) || owner.Length > 128) throw new ArgumentException("Invalid resource loan owner");
            var next = new HashSet<ulong>(ids);
            if (next.Count > 65536) throw new InvalidDataException("Resource loan exceeds admission");
            lock (stateGate)
            {
                if (disposed) return;
                if (!loans.TryGetValue(owner, out var previous)) previous = new HashSet<ulong>();
                next.RemoveWhere(id => !resources.ContainsKey(id));
                if (next.Count > 0 && !loans.ContainsKey(owner) && loans.Count >= 64) throw new InvalidDataException("Too many resource loan owners");
                foreach (ulong id in next) if (!previous.Contains(id)) resources[id].References++;
                Release(previous.Where(id => !next.Contains(id)).ToList());
                if (next.Count == 0) loans.Remove(owner); else loans[owner] = next;
            }
        }
        public void Dispose()
        {
            CancellationTokenSource? cancel;
            lock (stateGate) {
                if (disposed) return; disposed = true; generation++; cancel = pending; pending = null;
                foreach (var loan in loans.Values) Release(loan.ToList());
                loans.Clear();
            }
            Cancel(cancel);
        }
        static void Cancel(CancellationTokenSource? source)
        {
            // A completed request can dispose its CTS just after another request captures it.
            try { source?.Cancel(); } catch (ObjectDisposedException) { }
        }
    }
}
