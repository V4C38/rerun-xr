#nullable enable
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace RerunXR.Client.Packages
{
    public interface IPackageStore : IDisposable
    {
        PackageManifest Manifest { get; }
        Task<byte[]> ReadAsync(uint fileId, ulong offset, int length, CancellationToken cancellation);
    }

    // Only the asset reader may bypass a containing-file hash. It authenticates the
    // range against the record obtained from the authenticated blob index.
    internal interface IPackageBlobRangeStore
    {
        Task<byte[]> ReadBlobRangeAsync(uint fileId, ulong offset, int length, CancellationToken cancellation);
    }

    /// <summary>Two file workers, eight bounded reusable handles, charged read buffers. No network fallback.</summary>
    public sealed class LocalPackageStore : IPackageStore, IPackageBlobRangeStore
    {
        sealed class ReadHandle { public FileStream Stream=null!; public int Users; public long Used; public bool Verified; }
        readonly object handleGate=new object();
        readonly Dictionary<uint,ReadHandle> handles=new Dictionary<uint,ReadHandle>();
        long handleUse;
        readonly string root;
        readonly IDisposable rootLease;int rootLeaseReleased;
        readonly SemaphoreSlim workers = new SemaphoreSlim(2, 2);
        readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        readonly object admission = new object();
        TaskCompletionSource<bool> budgetChanged = NewSignal();
        long reserved;
        int disposed;
        readonly bool authenticateOnRead;
        long hashBytesRead, rangeBytesRead, hashFileCount;
        public PackageManifest Manifest { get; }
        public ExampleLoadMetrics? LoadMetrics { get; set; }
        public bool AuthenticateOnRead => authenticateOnRead;
        public long HashBytesRead => Interlocked.Read(ref hashBytesRead);
        public long RangeBytesRead => Interlocked.Read(ref rangeBytesRead);
        public long HashFileCount => Interlocked.Read(ref hashFileCount);
        public long ReservedReadBytes { get { lock (admission) return reserved; } }

        public LocalPackageStore(string root, PackageManifest manifest) : this(root, manifest, false) { }

        public static LocalPackageStore OpenBundled(string root, PackageManifest manifest, string expectedManifestIdentity)
        {
            if (manifest.Identity != expectedManifestIdentity) throw new InvalidDataException("Bundled package manifest identity mismatch");
            return new LocalPackageStore(root, manifest, true);
        }

        LocalPackageStore(string root, PackageManifest manifest, bool authenticateOnRead)
        {
            this.root = System.IO.Path.GetFullPath(root);
            Manifest = manifest;
            this.authenticateOnRead = authenticateOnRead;
            rootLease=PackageRootLeases.Acquire(this.root);
            try {
                RejectLink(this.root);
                foreach (var file in manifest.Files.Values)
                    if (new FileInfo(Resolve(file.Path)).Length != file.Length) throw new InvalidDataException("Package file length differs from manifest");
            } catch {rootLease.Dispose();throw;}
        }

        public Task<byte[]> ReadAsync(uint fileId, ulong offset, int length, CancellationToken cancellation)
            => ReadCoreAsync(fileId, offset, length, cancellation, authenticateOnRead);

        Task<byte[]> IPackageBlobRangeStore.ReadBlobRangeAsync(uint fileId, ulong offset, int length, CancellationToken cancellation)
            => ReadCoreAsync(fileId, offset, length, cancellation, false);

        async Task<byte[]> ReadCoreAsync(uint fileId, ulong offset, int length, CancellationToken cancellation, bool verify)
        {
            if (Volatile.Read(ref disposed) != 0) throw new ObjectDisposedException(nameof(LocalPackageStore));
            if (!Manifest.Files.TryGetValue(fileId, out var file) || length < 0 || length > (Manifest.AllowLargeF16Volumes&&file.Path.StartsWith("blobs/data-",StringComparison.Ordinal)&&file.Path.EndsWith(".pack",StringComparison.Ordinal)?PackageManifest.MaximumLargeVolumeFrameBytes:PackageManifest.MaximumFrameBytes) ||
                offset > (ulong)file.Length || (ulong)length > (ulong)file.Length - offset) throw new InvalidDataException("Read outside package file");
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, lifetime.Token);
            await workers.WaitAsync(linked.Token).ConfigureAwait(false);
            bool charged = false;
            try
            {
                await ReserveAsync(length, linked.Token).ConfigureAwait(false);
                charged = true;
                return await PackageWork.Run(() =>
                {
                    linked.Token.ThrowIfCancellationRequested();
                    // Already on a bounded worker: direct random reads avoid a second
                    // thread-pool hop and a fresh 64 KiB stream buffer per tiny delta.
                    var handle=AcquireHandle(fileId,file.Path);
                    try { lock(handle.Stream) {
                        linked.Token.ThrowIfCancellationRequested();
                        var stream=handle.Stream;
                        if (stream.Length != file.Length) throw new InvalidDataException("Package changed after opening");
                        bool wholeFile = offset == 0 && length == file.Length;
                        if (verify && !handle.Verified && !wholeFile) VerifyHandle(handle, file, linked.Token);
                        stream.Seek((long)offset, SeekOrigin.Begin);
                        var bytes = new byte[length];int read = 0;
                        while (read < bytes.Length) {
                            linked.Token.ThrowIfCancellationRequested();
                            int n = stream.Read(bytes, read, Math.Min(65536,bytes.Length-read));
                            if (n == 0) throw new EndOfStreamException("Truncated package file");
                            Interlocked.Add(ref rangeBytesRead, n);
                            LoadMetrics?.AddBytes("package_read", n);
                            read += n;
                        }
                        if (verify && !handle.Verified)
                        {
                            using var measurement = LoadMetrics?.Measure("file_authentication");
                            using var hash = SHA256.Create();
                            for (int position = 0; position < bytes.Length; position += 65536)
                            {
                                linked.Token.ThrowIfCancellationRequested();
                                int count = Math.Min(65536, bytes.Length-position);
                                hash.TransformBlock(bytes, position, count, bytes, position);
                                LoadMetrics?.AddBytes("file_hash", count);
                            }
                            hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                            string actual = PackageManifest.Hex(hash.Hash!);
                            linked.Token.ThrowIfCancellationRequested();
                            if (actual != file.Sha256) throw new InvalidDataException("Package checksum mismatch: " + file.Path);
                            Interlocked.Increment(ref hashFileCount);
                            handle.Verified = true;
                        }
                        linked.Token.ThrowIfCancellationRequested();return bytes;
                    }} finally {ReleaseHandle(fileId,handle);}
                }, linked.Token).ConfigureAwait(false);
            }
            finally
            {
                if (charged) lock (admission)
                {
                    reserved -= length;
                    var completed = budgetChanged;
                    budgetChanged = NewSignal();
                    completed.TrySetResult(true);
                }
                workers.Release();ReleaseRootIfIdle();
            }
        }

        void VerifyHandle(ReadHandle handle, PackageFileEntry file, CancellationToken cancellation)
        {
            using var measurement = LoadMetrics?.Measure("file_authentication");
            var stream = handle.Stream;
            stream.Position = 0;
            using var hash = SHA256.Create();
            var buffer = new byte[65536];
            long total = 0;
            int count;
            while ((count = stream.Read(buffer, 0, buffer.Length)) != 0)
            {
                cancellation.ThrowIfCancellationRequested();
                total += count;
                Interlocked.Add(ref hashBytesRead, count);
                LoadMetrics?.AddBytes("file_hash", count);
                if (total > file.Length) throw new InvalidDataException("Package grew during verification");
                hash.TransformBlock(buffer, 0, count, buffer, 0);
            }
            hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            cancellation.ThrowIfCancellationRequested();
            if (total != file.Length || PackageManifest.Hex(hash.Hash!) != file.Sha256)
                throw new InvalidDataException("Package checksum mismatch: " + file.Path);
            Interlocked.Increment(ref hashFileCount);
            handle.Verified = true;
        }

        ReadHandle AcquireHandle(uint id,string path)
        {
            lock(handleGate) {
                if(Volatile.Read(ref disposed)!=0)throw new ObjectDisposedException(nameof(LocalPackageStore));
                if(!handles.TryGetValue(id,out var handle)) {
                    if(handles.Count>=8) {
                        var victim=handles.Where(pair=>pair.Value.Users==0).OrderBy(pair=>pair.Value.Used).First();
                        victim.Value.Stream.Dispose();handles.Remove(victim.Key);
                    }
                    // Resolve and reject links before opening. Retaining this handle also
                    // prevents a later path/symlink replacement from redirecting reads.
                    handle=new ReadHandle{Stream=new FileStream(Resolve(path),FileMode.Open,FileAccess.Read,FileShare.Read,1,FileOptions.RandomAccess)};
                    handles.Add(id,handle);
                }
                handle.Users++;handle.Used=++handleUse;return handle;
            }
        }
        void ReleaseHandle(uint id,ReadHandle handle)
        {
            lock(handleGate) {handle.Users--;if(disposed!=0&&handle.Users==0){handle.Stream.Dispose();handles.Remove(id);}}
        }

        static TaskCompletionSource<bool> NewSignal() => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task ReserveAsync(int length, CancellationToken cancellation)
        {
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                Task available;
                lock (admission)
                {
                    // Oversized single frames get exclusive admission. Temporary pressure waits;
                    // it does not turn a valid package into a permanent format error.
                    if (reserved == 0 || reserved + length <= 16L * 1024 * 1024)
                    {
                        reserved += length;
                        return;
                    }
                    available = budgetChanged.Task;
                }
                var canceled = NewSignal();
                using var registration = cancellation.Register(() => canceled.TrySetResult(true));
                await Task.WhenAny(available, canceled.Task).ConfigureAwait(false);
            }
        }

        /// <summary>Installation verification streams complete files with bounded scratch memory.</summary>
        public async Task VerifyAsync(CancellationToken cancellation, Action<double>? progress = null)
        {
            if (Volatile.Read(ref disposed) != 0) throw new ObjectDisposedException(nameof(LocalPackageStore));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, lifetime.Token);
            await workers.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                await PackageWork.Run(() =>
                {
                    using var measurement = LoadMetrics?.Measure("full_verification");
                    var buffer = new byte[65536];long verified=0;long expectedBytes=Manifest.Files.Values.Sum(f=>f.Length);
                    foreach (var file in Manifest.Files.Values)
                    {
                        linked.Token.ThrowIfCancellationRequested();
                        using var stream = File.OpenRead(Resolve(file.Path));
                        using var hash = SHA256.Create();
                        long total = 0;
                        int n;
                        while ((n = stream.Read(buffer, 0, buffer.Length)) != 0)
                        {
                            linked.Token.ThrowIfCancellationRequested();
                            total += n;verified+=n;progress?.Invoke(expectedBytes==0?1:verified/(double)expectedBytes);
                            Interlocked.Add(ref hashBytesRead, n);
                            LoadMetrics?.AddBytes("file_hash", n);
                            if (total > file.Length) throw new InvalidDataException("Package grew during verification");
                            hash.TransformBlock(buffer, 0, n, buffer, 0);
                        }
                        hash.TransformFinalBlock(System.Array.Empty<byte>(), 0, 0);
                        if (total != file.Length || PackageManifest.Hex(hash.Hash!) != file.Sha256) throw new InvalidDataException("Package checksum mismatch: " + file.Path);
                    }
                }, linked.Token).ConfigureAwait(false);
            }
            finally { workers.Release();ReleaseRootIfIdle(); }
        }

        string Resolve(string relative)
        {
            PackageManifest.ValidatePath(relative);
            RejectLink(root);
            string current = root;
            foreach (string part in relative.Split('/')) { current = System.IO.Path.Combine(current, part); RejectLink(current); }
            return current;
        }
        static void RejectLink(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("Linked package entry");
        }
        void ReleaseRootIfIdle(){if(Volatile.Read(ref disposed)!=0&&workers.CurrentCount==2&&Interlocked.Exchange(ref rootLeaseReleased,1)==0)rootLease.Dispose();}
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            lifetime.Cancel();
            lock(handleGate)foreach(var id in handles.Where(pair=>pair.Value.Users==0).Select(pair=>pair.Key).ToArray()) {
                handles[id].Stream.Dispose();handles.Remove(id);
            }
            // Existing jobs retain their semaphore/token and root lease until completion.
            ReleaseRootIfIdle();
        }
    }
}
