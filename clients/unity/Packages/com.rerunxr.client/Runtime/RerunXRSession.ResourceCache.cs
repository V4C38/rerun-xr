#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client
{
    public sealed partial class RerunXRSession
    {
        /// <summary>Borrowed service; its composition owner disposes it after all sessions.</summary>
        public DiskResourceCache? ResourceCache { get; set; }
        public long ResourceCacheHits { get; private set; }
        public long ResourceCacheMisses { get; private set; }
        public long ResourceNetworkRequests { get; private set; }
        readonly Queue<ulong> recentResourceHits = new Queue<ulong>();
        public bool WasResourceLoadedFromDisk(ulong id) => recentResourceHits.Contains(id);
        string cacheOrigin = "";
        Task<ResourceCacheScope?>? resourceScope;
        CancellationTokenSource resourceLookupsLifetime = new CancellationTokenSource();
        readonly Dictionary<ulong, Task<CachedResource?>> resourceLookups = new Dictionary<ulong, Task<CachedResource?>>();
        Task<ReplayTransportFrame>? resourceTransportRead;
        ReplayTransportFrame resourceTransport;
        bool HasResourceScope => ResourceCache?.Enabled == true && resourceScope?.Status == TaskStatus.RanToCompletion && resourceScope.Result != null;
        bool ReusableResource(ulong id) => Scene.Representations.Any(entity =>
            (entity.kind == "mesh" || entity.kind == "grid_map" || entity.kind == "voxel_grid" || entity.kind == "volume") &&
            (entity.blob_ids.Contains(id) || entity.resource_blob_ids.Contains(id)));
        bool RequiredResource(ulong id) => Scene.Representations.Any(entity => entity.blob_ids.Contains(id) || entity.resource_blob_ids.Contains(id)) || presentationResources.Contains(id) || Maps.RequiredBlobIds.Contains(id);
        void ResetResourceLookups(JObject? recording)
        {
            Interlocked.Increment(ref resourceRequestEpoch);queuedResourceRequests.Clear();
            resourceLookupsLifetime.Cancel(); resourceLookupsLifetime.Dispose(); resourceLookupsLifetime = new CancellationTokenSource();
            foreach (var pair in resourceLookups) {
                outstandingBlobs.Remove(pair.Key);
                _ = pair.Value.ContinueWith(task => { if (task.Status == TaskStatus.RanToCompletion) task.Result?.Dispose(); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            resourceLookups.Clear(); recentResourceHits.Clear(); resourceScope = null;
            if (Volatile.Read(ref disposed) != 0) resourceLookupsLifetime.Dispose();
            if (recording == null || ResourceCache == null || ((int?)Hello?["minor"] ?? 0) < 1) return;
            // Original catalog binds header entity indices; no token, selected view or cursor enters disk identity.
            var catalog = recording["entities"]?.ToString(Formatting.None) ?? "";
            var store = (string?)recording["store_id"] ?? "";
            var serverIdentity = verifiedConnection?.ServerId ?? "";
            var sourceIdentity = verifiedConnection?.SourceId ?? "";
            var certificateIdentity = verifiedConnection?.CertificateSha256 ?? "";
            var wire = Protocol + "/content-v1/typed-readers-1/" + ((int?)Hello?["minor"] ?? 0) + "/" + new JArray(((Hello?["extensions"] as JArray)?.Values<string>() ?? Enumerable.Empty<string>()).OrderBy(value => value, StringComparer.Ordinal)).ToString(Formatting.None);
            var origin = cacheOrigin;
            resourceScope = ResourceCache.CreateScopeAsync(new[] { origin, serverIdentity, sourceIdentity, certificateIdentity, store, catalog, wire }, resourceLookupsLifetime.Token);
        }
        ulong[] QueueResourceLookups(ulong[] missing)
        {
            var network = new List<ulong>();
            foreach (var id in missing) {
                if (HasResourceScope && ReusableResource(id)) {
                    // Leave excess eligible resources pending admission rather than bypassing disk on reconnect.
                    if (resourceLookups.Count >= 8) continue;
                    if (ResourceCache!.TryRead(resourceScope!.Result!, id, out var read, resourceLookupsLifetime.Token)) {
                        resourceLookups.Add(id, read); outstandingBlobs.Add(id); continue;
                    }
                }
                network.Add(id);
            }
            ResourceNetworkRequests += network.Count(id => ReusableResource(id));
            return network.ToArray();
        }
        void RememberResource(BinaryHeader header, byte[] bytes)
        {
            if (HasResourceScope && DiskResourceCache.Supported(header.FourCC) && ReusableResource(header.BlobId) && Blobs.Get(header.BlobId) != null)
                ResourceCache!.TryStore(resourceScope!.Result!, bytes);
        }
        Task<string?> CompleteResourceLookupsAsync(CancellationToken cancellation)
        {
            CheckReceiveLifetime(cancellation);
            var misses = new List<ulong>(); string? published = null;
            foreach (var pair in resourceLookups.Where(pair => pair.Value.IsCompleted).ToArray()) {
                resourceLookups.Remove(pair.Key);
                CachedResource? lease = null;
                try {
                    if (pair.Value.Status == TaskStatus.RanToCompletion) lease = pair.Value.Result;
                    if (!RequiredResource(pair.Key) || Blobs.Get(pair.Key) != null) { outstandingBlobs.Remove(pair.Key); continue; }
                    if (lease != null && ResourceCache?.Enabled == true) {
                        try {
                            var header = BinaryHeader.Read(lease.Frame);
                            if (header.BlobId != pair.Key) throw new InvalidDataException("Cached requested identity mismatch");
                            ValidateResourceFrame(header, lease.Frame);
                            CheckReceiveLifetime(cancellation);
                            PublishResourceFrame(header, lease.Frame);
                            if (Blobs.Get(pair.Key) != null) { ResourceCacheHits++; if (recentResourceHits.Count == 256) recentResourceHits.Dequeue(); recentResourceHits.Enqueue(pair.Key); published = header.FourCC; continue; }
                        } catch (Exception exception) when (exception is InvalidDataException || exception is ArgumentException || exception is OverflowException) {
                            // Untrusted disk contents never bypass the normal protocol validators.
                            if (HasResourceScope) ResourceCache!.Invalidate(resourceScope!.Result!, pair.Key);
                        }
                    }
                    ResourceCacheMisses++; misses.Add(pair.Key);
                } finally { lease?.Dispose(); }
            }
            if (misses.Count != 0) {
                outstandingBlobs.UnionWith(misses); ResourceNetworkRequests += misses.Count;
                QueueResourceRequests(misses);
            }
            if (published != null) _=RequestMissingAsync(cancellation);
            return Task.FromResult(published);
        }
        // At most one active send and one coalesced pending batch, bounded by the
        // existing 256 outstanding-resource admission. Only owner mutates these sets.
        readonly HashSet<ulong> queuedResourceRequests=new HashSet<ulong>();
        Task? resourceRequestSend;
        long resourceRequestEpoch,resourceRequestSendEpoch;
        void QueueResourceRequests(IEnumerable<ulong> ids)
        {
            foreach(var id in ids){
                if(!queuedResourceRequests.Contains(id)&&queuedResourceRequests.Count>=256)throw new InvalidDataException("Pending resource request batch exceeded admission");
                queuedResourceRequests.Add(id);
            }
            PumpResourceRequestSends();
        }
        void PumpResourceRequestSends()
        {
            if(resourceRequestSend!=null){
                if(!resourceRequestSend.IsCompleted)return;
                var completed=resourceRequestSend;resourceRequestSend=null;
                try{completed.GetAwaiter().GetResult();}
                catch(OperationCanceledException)when(resourceRequestSendEpoch!=Volatile.Read(ref resourceRequestEpoch)||Volatile.Read(ref disposed)!=0){}
            }
            if(Volatile.Read(ref disposed)!=0||queuedResourceRequests.Count==0)return;
            foreach(var id in queuedResourceRequests.Where(id=>!RequiredResource(id)&&!boundedPrefetch.IsSpeculative(id)).ToArray()){
                queuedResourceRequests.Remove(id);outstandingBlobs.Remove(id);
            }
            if(queuedResourceRequests.Count==0)return;
            var batch=queuedResourceRequests.ToArray();queuedResourceRequests.Clear();resourceRequestSendEpoch=Volatile.Read(ref resourceRequestEpoch);
            resourceRequestSend=SendResourceRequestBatchAsync(batch,resourceRequestSendEpoch,resourceLookupsLifetime.Token);
            // Observe promptly on a worker without swallowing the later owner exception.
            ObserveTransportFault(resourceRequestSend);
        }
        async Task SendResourceRequestBatchAsync(ulong[] batch,long epoch,CancellationToken cancellation)
        {
            var bytes=Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new{type="blob_request",blob_ids=batch})+"\n");
            await hostTransport.SendAsync(bytes,()=>{
                if(Volatile.Read(ref disposed)!=0||epoch!=Volatile.Read(ref resourceRequestEpoch))throw new OperationCanceledException("Resource source changed before request delivery",cancellation);
            },cancellation).ConfigureAwait(false);
        }
        ReplayTransportFrame TakeResourceTransport()
        {
            var value=resourceTransport;resourceTransport=default;
            Interlocked.Exchange(ref currentFrameTransferFence,unchecked((long)value.TransferFence));return value;
        }
    }
}
