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

    /// <summary>Two file workers, eight bounded reusable handles, charged read buffers. No network fallback.</summary>
    public sealed class LocalPackageStore : IPackageStore
    {
        sealed class ReadHandle { public FileStream Stream=null!; public int Users; public long Used; }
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
        public PackageManifest Manifest { get; }
        public long ReservedReadBytes { get { lock (admission) return reserved; } }

        public LocalPackageStore(string root, PackageManifest manifest)
        {
            this.root = System.IO.Path.GetFullPath(root);
            Manifest = manifest;
            rootLease=PackageRootLeases.Acquire(this.root);
            try {
                RejectLink(this.root);
                foreach (var file in manifest.Files.Values)
                    if (new FileInfo(Resolve(file.Path)).Length != file.Length) throw new InvalidDataException("Package file length differs from manifest");
            } catch {rootLease.Dispose();throw;}
        }

        public async Task<byte[]> ReadAsync(uint fileId, ulong offset, int length, CancellationToken cancellation)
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
                        stream.Seek((long)offset, SeekOrigin.Begin);
                        var bytes = new byte[length];int read = 0;
                        while (read < bytes.Length) {
                            linked.Token.ThrowIfCancellationRequested();
                            int n = stream.Read(bytes, read, Math.Min(65536,bytes.Length-read));
                            if (n == 0) throw new EndOfStreamException("Truncated package file");
                            read += n;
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
