#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RerunXR.Client
{
    /// <summary>Public identities only. Never pass authentication tokens as a namespace field.</summary>
    public sealed class ResourceCacheScope
    {
        public string Key { get; }
        public ResourceCacheScope(params string[] identities)
        {
            using var sha = SHA256.Create();
            var buffer = new byte[3072];
            foreach (var identity in identities) {
                var value = identity ?? "";
                var prefix = BitConverter.GetBytes(Encoding.UTF8.GetByteCount(value));
                if (!BitConverter.IsLittleEndian) Array.Reverse(prefix);
                sha.TransformBlock(prefix,0,prefix.Length,prefix,0);
                for (int offset = 0; offset < value.Length;) {
                    int count = Math.Min(1024,value.Length-offset);
                    if (offset+count < value.Length && char.IsHighSurrogate(value[offset+count-1])) count--;
                    int encoded = Encoding.UTF8.GetBytes(value,offset,count,buffer,0);
                    sha.TransformBlock(buffer,0,encoded,buffer,0); offset += count;
                }
            }
            sha.TransformFinalBlock(Array.Empty<byte>(),0,0); Key = Hex(sha.Hash!);
        }
        internal static string Hex(byte[] value) => string.Concat(value.Select(v => v.ToString("x2", System.Globalization.CultureInfo.InvariantCulture)));
    }

    public sealed class ResourceCacheOptions
    {
        public long QuotaBytes { get; set; } = 512L * 1024 * 1024;
        public int MaximumEntries { get; set; } = 4096;
        public int MaximumPending { get; set; } = 16;
        public long StagingBytes { get; set; } = BinaryHeader.MaxPayload + BinaryHeader.Size;
        public bool ReadOnly { get; set; }
        public bool Enabled { get; set; } = true;
    }

    /// <summary>A read lease keeps off-thread staging charged until its owner publishes or rejects it.</summary>
    public sealed class CachedResource : IDisposable
    {
        Action? release;
        public byte[] Frame { get; }
        internal CachedResource(byte[] frame, Action release) { Frame = frame; this.release = release; }
        public void Dispose() => Interlocked.Exchange(ref release, null)?.Invoke();
    }

    /// <summary>One bounded background IO worker. No filesystem or hash operation occurs in queue admission.</summary>
    public sealed class DiskResourceCache : IDisposable
    {
        const int Prefix = 96;
        static readonly byte[] Magic = Encoding.ASCII.GetBytes("RRXRC001");
        sealed class Entry { public string Path = ""; public long Size; public long Used; }
        readonly object gate = new object();
        readonly Queue<Action> operations = new Queue<Action>();
        readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        readonly SemaphoreSlim wake = new SemaphoreSlim(0);
        readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        readonly ResourceCacheOptions options;
        readonly string directory;
        readonly Task worker;
        FileStream? ownership;
        long staged, resident, sequence, quota;
        int pending;
        bool enabled = true, disposed, initialized;
        volatile bool writable;
        string status = "Starting";
        public bool Enabled { get { lock (gate) return enabled; } set { lock (gate) enabled = value; } }
        public long QuotaBytes { get { lock (gate) return quota; } }
        public long ResidentBytes { get { lock (gate) return resident; } }
        public long StagedBytes { get { lock (gate) return staged; } }
        public int EntryCount { get { lock (gate) return entries.Count; } }
        public string Status { get { lock (gate) return status; } }
        public bool IsWritable { get { lock (gate) return writable; } }
        public DiskResourceCache(string directory, ResourceCacheOptions? options = null)
        {
            this.directory = Path.GetFullPath(directory ?? throw new ArgumentNullException(nameof(directory)));
            this.options = options ?? new ResourceCacheOptions(); quota = this.options.QuotaBytes; enabled = this.options.Enabled;
            if (quota < Prefix || this.options.MaximumEntries < 1 || this.options.MaximumEntries > 16384 || this.options.MaximumPending < 1 || this.options.MaximumPending > 64 || this.options.StagingBytes < BinaryHeader.Size || this.options.StagingBytes > BinaryHeader.MaxPayload + BinaryHeader.Size) throw new ArgumentOutOfRangeException(nameof(options));
            worker = Task.Run(WorkAsync);
        }
        public static bool Supported(string fourcc) => fourcc == "MESH" || fourcc == "IMG " || fourcc == "VOLM" || fourcc == "POSE";
        bool Queue(Action action, long bytes, bool requireEnabled)
        {
            lock (gate) {
                if (disposed || (requireEnabled && !enabled) || pending >= options.MaximumPending || bytes > options.StagingBytes - staged) return false;
                pending++; staged += bytes; operations.Enqueue(action);
            }
            wake.Release(); return true;
        }
        void Release(long bytes) { lock (gate) staged -= bytes; }
        public Task<ResourceCacheScope?> CreateScopeAsync(string[] identities, CancellationToken cancellation = default)
        {
            var completion = new TaskCompletionSource<ResourceCacheScope?>(TaskCreationOptions.RunContinuationsAsynchronously);
            long bytes = identities.Sum(value => (long)(value?.Length ?? 0) * 2);
            if (!Queue(() => {
                try { completion.SetResult(cancellation.IsCancellationRequested ? null : new ResourceCacheScope(identities)); }
                finally { Release(bytes); }
            }, bytes, false)) completion.SetResult(null);
            return completion.Task;
        }
        public bool TryRead(ResourceCacheScope scope, ulong id, out Task<CachedResource?> result, CancellationToken cancellation = default)
        {
            var completion = new TaskCompletionSource<CachedResource?>(TaskCreationOptions.RunContinuationsAsynchronously);
            result = completion.Task;
            if (Queue(() => {
                CachedResource? lease = null;
                try { if (!cancellation.IsCancellationRequested && Enabled) lease = Read(scope, id, cancellation); completion.TrySetResult(lease); }
                catch (OperationCanceledException) { lease?.Dispose(); completion.TrySetCanceled(); }
                catch (Exception exception) when (Recoverable(exception)) { lease?.Dispose(); SetStatus("Read failed; fetching from host"); completion.TrySetResult(null); }
            }, 0, true)) return true;
            completion.SetResult(null); return false;
        }
        public bool TryStore(ResourceCacheScope scope, byte[] frame)
        {
            // Caller owns canonical validated immutable bytes. Hashing and disk validation run on worker.
            if (frame == null || frame.Length > BinaryHeader.MaxPayload + BinaryHeader.Size) return false;
            return Queue(() => { try { if (Enabled) Store(scope, frame); } catch (Exception exception) when (Recoverable(exception)) { SetStatus("Write failed; memory cache remains active"); } finally { Release(frame.Length); } }, frame.Length, true);
        }
        public void Invalidate(ResourceCacheScope scope, ulong id)
        {
            Queue(() => { try { if (writable) Remove(Name(scope, id)); } catch (Exception exception) when (Recoverable(exception)) { SetStatus("Could not remove invalid cache entry"); } }, 0, false);
        }
        public Task ClearAsync()
        {
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!Queue(() => { try { EnsureInitialized(); if (!writable) { SetStatus("Read-only cache cannot be cleared"); completion.SetResult(false); return; } foreach (var key in entries.Keys.ToArray()) Remove(key); completion.SetResult(true); } catch (Exception exception) when (Recoverable(exception)) { completion.SetException(exception); } }, 0, false)) completion.SetException(new InvalidOperationException("Cache operation queue is full"));
            return completion.Task;
        }
        public Task SetQuotaAsync(long bytes)
        {
            if (bytes < Prefix) throw new ArgumentOutOfRangeException(nameof(bytes));
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!Queue(() => {
                var previous = QuotaBytes;
                try {
                    if (!writable && ResidentBytes > bytes) throw new IOException("Read-only cache cannot enforce the smaller quota");
                    lock (gate) quota = bytes;
                    if (writable) Evict(0); completion.SetResult(true);
                } catch (Exception exception) when (Recoverable(exception)) { lock (gate) quota = previous; SetStatus("Quota change failed; keeping previous quota"); completion.SetException(exception); }
            }, 0, false)) completion.SetException(new InvalidOperationException("Cache operation queue is full"));
            return completion.Task;
        }
        public Task FlushAsync()
        {
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!Queue(() => completion.SetResult(true), 0, false)) completion.SetException(new InvalidOperationException("Cache operation queue is full"));
            return completion.Task;
        }
        async Task WorkAsync()
        {
            try {
                try { if (Enabled) EnsureInitialized(); else SetStatus("Disk cache off"); } catch (Exception exception) when (Recoverable(exception)) { writable = false; ownership?.Dispose(); ownership = null; SetStatus("Disk unavailable; memory cache active"); }
                while (true) {
                    await wake.WaitAsync(lifetime.Token).ConfigureAwait(false);
                    Action? action = null;
                    lock (gate) { if (operations.Count > 0) action = operations.Dequeue(); }
                    if (action != null) { try { action(); } finally { lock (gate) pending--; } }
                }
            } catch (OperationCanceledException) { }
            finally {
                // Complete queued operations without IO after disposal, releasing every staged byte.
                lock (gate) enabled = false;
                writable = false;
                while (true) { Action? action; lock (gate) { if (operations.Count == 0) break; action = operations.Dequeue(); } try { action(); } finally { lock (gate) pending--; } }
                ownership?.Dispose(); lifetime.Dispose(); wake.Dispose();
            }
        }
        void EnsureInitialized()
        {
            if (initialized) return; initialized = true;
            try { Initialize(); }
            catch (Exception exception) when (Recoverable(exception)) { writable = false; ownership?.Dispose(); ownership = null; SetStatus("Disk unavailable; memory cache active"); }
        }
        void Initialize()
        {
            for (var ancestor = directory; ancestor != null; ancestor = Path.GetDirectoryName(ancestor))
                if (Directory.Exists(ancestor) && (File.GetAttributes(ancestor) & FileAttributes.ReparsePoint) != 0) throw new IOException("Cache path cannot contain a link");
            if (options.ReadOnly && !Directory.Exists(directory)) { SetStatus("Read-only cache unavailable; memory cache active"); return; }
            Directory.CreateDirectory(directory);
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) throw new IOException("Cache directory cannot be a link");
            if (!options.ReadOnly) try { ownership = new FileStream(Path.Combine(directory, ".owner"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); writable = true; } catch (IOException) { }
            int seen = 0;
            foreach (var path in Directory.EnumerateFiles(directory)) {
                if (++seen > options.MaximumEntries * 2 + 32) throw new IOException("Cache directory inventory limit exceeded");
                var name = Path.GetFileName(path);
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) continue;
                if (writable && name.Length == 123 && NameValid(name.Substring(0, 86)) && name[86] == '.' && name.EndsWith(".tmp", StringComparison.Ordinal) && name.Substring(87, 32).All(Uri.IsHexDigit)) { File.Delete(path); continue; }
                if (!NameValid(name)) continue;
                var info = new FileInfo(path); if (info.Length < Prefix || info.Length > Prefix + BinaryHeader.MaxPayload + BinaryHeader.Size) { if (writable) File.Delete(path); continue; }
                lock (gate) { entries[name] = new Entry { Path = path, Size = info.Length, Used = info.LastWriteTimeUtc.Ticks }; resident += info.Length; }
            }
            sequence = Math.Max(DateTime.UtcNow.Ticks, entries.Count == 0 ? 0 : entries.Values.Max(entry => entry.Used)); if (writable) Evict(0); SetStatus(writable ? "Disk cache ready" : resident > quota ? "Read-only cache exceeds quota; using host" : "Read-only disk cache");
        }
        static bool NameValid(string name) => name.Length == 86 && name[64] == '-' && name.EndsWith(".rrxc", StringComparison.Ordinal) && name.Take(64).Concat(name.Skip(65).Take(16)).All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'));
        static string Name(ResourceCacheScope scope, ulong id) => scope.Key + "-" + id.ToString("x16", System.Globalization.CultureInfo.InvariantCulture) + ".rrxc";
        CachedResource? Read(ResourceCacheScope scope, ulong id, CancellationToken cancellation)
        {
            EnsureInitialized();
            var name = Name(scope, id); Entry? entry; lock (gate) entries.TryGetValue(name, out entry); if (entry == null || entry.Size > QuotaBytes || (!writable && ResidentBytes > QuotaBytes)) return null;
            long reservation = 0;
            try {
                if ((File.GetAttributes(entry.Path) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("Linked cache entry");
                using var input = new FileStream(entry.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var reader = new BinaryReader(input, Encoding.UTF8, true);
                if (!reader.ReadBytes(8).SequenceEqual(Magic) || reader.ReadInt32() != 1 || reader.ReadInt32() != Prefix || ResourceCacheScope.Hex(reader.ReadBytes(32)) != scope.Key) throw new InvalidDataException("Cache prefix mismatch");
                int length = reader.ReadInt32(); if (reader.ReadInt32() != 0 || length < BinaryHeader.Size || length > BinaryHeader.MaxPayload + BinaryHeader.Size || input.Length != Prefix + (long)length) throw new InvalidDataException("Cache length mismatch");
                var expected = reader.ReadBytes(32); if (reader.ReadUInt64() != id) throw new InvalidDataException("Cache identity mismatch");
                lock (gate) { if (length > options.StagingBytes - staged) return null; staged += length; reservation = length; }
                cancellation.ThrowIfCancellationRequested(); var bytes = new byte[length];
                for (int offset = 0; offset < length;) {
                    cancellation.ThrowIfCancellationRequested();
                    int read = input.Read(bytes,offset,Math.Min(65536,length-offset));
                    if (read == 0) throw new EndOfStreamException("Truncated cache frame"); offset += read;
                }
                cancellation.ThrowIfCancellationRequested();
                using var sha = SHA256.Create(); if (bytes.Length != length || !sha.ComputeHash(bytes).SequenceEqual(expected)) throw new InvalidDataException("Cache checksum mismatch");
                var header = BinaryHeader.Read(bytes);
                if (header.BlobId != id || !Supported(header.FourCC) || ResourceContentId.Compute(bytes, cancellation) != id) throw new InvalidDataException("Non-canonical cache identity");
                lock (gate) entry.Used = ++sequence;
                if (writable) File.SetLastWriteTimeUtc(entry.Path, DateTime.UtcNow);
                var held = reservation; reservation = 0; return new CachedResource(bytes, () => Release(held));
            } catch (Exception exception) when (exception is IOException || exception is InvalidDataException) { if (writable) Remove(name); return null; }
            finally { if (reservation != 0) Release(reservation); }
        }
        void Store(ResourceCacheScope scope, byte[] bytes)
        {
            EnsureInitialized();
            if (!writable) return;
            var header = BinaryHeader.Read(bytes); if (!Supported(header.FourCC) || ResourceContentId.Compute(bytes, lifetime.Token) != header.BlobId) return;
            var name = Name(scope, header.BlobId); lock (gate) if (entries.ContainsKey(name)) return;
            long size = Prefix + (long)bytes.Length; if (size > QuotaBytes) return;
            Evict(size); var destination = Path.Combine(directory, name); var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new BinaryWriter(output, Encoding.UTF8, true)) {
                    using var sha = SHA256.Create(); writer.Write(Magic); writer.Write(1); writer.Write(Prefix); writer.Write(ConvertHex(scope.Key)); writer.Write(bytes.Length); writer.Write(0); writer.Write(sha.ComputeHash(bytes)); writer.Write(header.BlobId); writer.Write(bytes); writer.Flush(); output.Flush(true);
                }
                if (!Enabled || lifetime.IsCancellationRequested) return;
                File.Move(temporary, destination); lock (gate) { entries[name] = new Entry { Path = destination, Size = size, Used = ++sequence }; resident += size; }
            } finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        static byte[] ConvertHex(string hex) { var bytes = new byte[hex.Length / 2]; for (int i = 0; i < bytes.Length; i++) bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16); return bytes; }
        void Evict(long incoming)
        {
            while (true) { string? victim; lock (gate) { if (resident + incoming <= quota && entries.Count + (incoming > 0 ? 1 : 0) <= options.MaximumEntries) return; victim = entries.OrderBy(pair => pair.Value.Used).Select(pair => pair.Key).FirstOrDefault(); } if (victim == null) return; Remove(victim); }
        }
        void Remove(string name) { Entry? entry; lock (gate) entries.TryGetValue(name, out entry); if (entry == null) return; File.Delete(entry.Path); lock (gate) { entries.Remove(name); resident -= entry.Size; } }
        void SetStatus(string value) { lock (gate) status = value; }
        static bool Recoverable(Exception exception) => exception is InvalidDataException || exception is IOException || exception is UnauthorizedAccessException || exception is System.Security.SecurityException || exception is ArgumentException || exception is NotSupportedException;
        public void Dispose() { lock (gate) { if (disposed) return; disposed = true; enabled = false; } lifetime.Cancel(); }
        public async Task DisposeAsync() { Dispose(); await worker.ConfigureAwait(false); }
    }
}
