#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace RerunXR.Client.Packages
{
    public sealed class InstalledRecording
    {
        public string Path { get; }
        public PackageManifest Manifest { get; }
        public string? CompatibilityIssue { get; }
        public bool Compatible => CompatibilityIssue == null;
        internal InstalledRecording(string path, PackageManifest manifest, string? issue = null) { Path = path; Manifest = manifest; CompatibilityIssue = issue; }
    }

    /// <summary>Immutable offline installations. Download adapters write one bounded file at a time.
    /// Verified files survive cancellation; a complete directory is published by an atomic rename.</summary>
    public sealed partial class RecordingLibrary
    {
        readonly string root, partial;
        readonly HashSet<string> supported;
        sealed class LibraryState
        {
            internal readonly SemaphoreSlim Mutation = new SemaphoreSlim(1, 1);
            internal readonly object LeasesGate = new object();
            internal readonly Dictionary<string, int> Leases = new Dictionary<string, int>();
        }
        static readonly object rootsGate = new object();
        static readonly Dictionary<string, WeakReference<LibraryState>> roots = new Dictionary<string, WeakReference<LibraryState>>(StringComparer.Ordinal);
        readonly LibraryState state;
        SemaphoreSlim mutation => state.Mutation;
        object leasesGate => state.LeasesGate;
        Dictionary<string, int> leases => state.Leases;
        public RecordingLibrary(string root, ISet<string> supported)
        {
            this.root = System.IO.Path.GetFullPath(root);
            this.supported = new HashSet<string>(supported);
            partial = System.IO.Path.Combine(this.root, "partial");
            lock (rootsGate)
            {
                foreach (string key in roots.Where(pair => !pair.Value.TryGetTarget(out _)).Select(pair => pair.Key).ToArray()) roots.Remove(key);
                if (!roots.TryGetValue(this.root, out var reference) || !reference.TryGetTarget(out var shared))
                { shared = new LibraryState(); roots[this.root] = new WeakReference<LibraryState>(shared); }
                state = shared;
            }
            Directory.CreateDirectory(this.root); Safe(this.root);
            Directory.CreateDirectory(partial); Safe(partial);
        }
        static void Safe(string path)
        {
            // Check ancestors too: a nonlinked leaf inside a linked directory still escapes storage.
            for (string? current = System.IO.Path.GetFullPath(path); current != null; current = System.IO.Path.GetDirectoryName(current))
            {
                try { if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("Linked recording-library path"); }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
        }
        string Destination(string identity)
        {
            if (identity.Length != 64 || identity.Any(c => !(c >= '0' && c <= '9' || c >= 'a' && c <= 'f')))
                throw new InvalidDataException("Invalid recording identity");
            string path = System.IO.Path.Combine(root, identity); Safe(path); return path;
        }
        PackageManifest ReadManifest(string path, string identity, bool requireCompatible = true, Action<long>? charge = null)
        {
            Safe(path);
            string file = System.IO.Path.Combine(path, "manifest.json"); Safe(file);
            long length = new FileInfo(file).Length;
            if (length > PackageManifest.MaximumJsonBytes) throw new InvalidDataException("Manifest exceeds bound");
            charge?.Invoke(length);
            byte[] bytes = File.ReadAllBytes(file);
            var features = new HashSet<string>(supported);
            if (!requireCompatible)
                foreach (var feature in PackageManifest.Array(PackageManifest.ParseObject(bytes)["required_features"])) features.Add(PackageManifest.Text(feature, 256));
            var manifest = new PackageManifest(bytes, features, identity);
            if (!manifest.Complete) throw new InvalidDataException("Incomplete development package cannot be installed");
            return manifest;
        }
        public IReadOnlyList<InstalledRecording> List()
        {
            Safe(root);
            var result = new List<InstalledRecording>();
            int count = 0;
            long metadataBytes = 0;
            foreach (string path in Directory.EnumerateDirectories(root))
            {
                if (++count > 1024) throw new InvalidDataException("Recording library exceeds 1024 entries");
                string identity = System.IO.Path.GetFileName(path);
                if (identity == "partial") continue;
                try
                {
                    var manifest = ReadManifest(path, identity, false, length => {
                        metadataBytes = checked(metadataBytes + length);
                        if (metadataBytes > 16L * 1024 * 1024) throw new InvalidOperationException("Installed library metadata exceeds 16 MiB admission");
                    });
                    var missing = manifest.RequiredFeatures.Where(f => !supported.Contains(f)).ToArray();
                    result.Add(new InstalledRecording(Destination(identity), manifest, missing.Length == 0 ? null : "Requires " + string.Join(", ", missing)));
                }
                catch (IOException) { } // Interrupted/manual imports are never advertised as offline installations.
                catch (ArgumentException) { }
            }
            return result.OrderBy(r => r.Manifest.ApplicationId, StringComparer.Ordinal).ThenBy(r => r.Manifest.Identity, StringComparer.Ordinal).ToArray();
        }
        public IDisposable Pin(string identity)
        {
            lock (leasesGate)
            {
                string path = Destination(identity);
                _ = ReadManifest(path, identity);
                leases.TryGetValue(identity, out int count); leases[identity] = checked(count + 1);
                return new PinLease(() => { lock (leasesGate) { if (--leases[identity] == 0) leases.Remove(identity); } });
            }
        }
        sealed class PinLease : IDisposable
        {
            Action? release;
            internal PinLease(Action release) { this.release = release; }
            public void Dispose() => Interlocked.Exchange(ref release, null)?.Invoke();
        }
        public async Task DeleteAsync(string identity, CancellationToken cancellation)
        {
            await mutation.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                lock (leasesGate)
                {
                    if (leases.ContainsKey(identity)) throw new InvalidOperationException("Close this recording before deleting it");
                    string path = Destination(identity);
                    if (Directory.Exists(path)) { CheckTree(path); Directory.Delete(path, true); }
                    string resume=ResumePath(identity);Safe(resume);if(File.Exists(resume))File.Delete(resume);
                }
            }
            finally { mutation.Release(); }
        }
        static void CheckTree(string path)
        {
            Safe(path);
            foreach (string entry in Directory.EnumerateFileSystemEntries(path))
            { Safe(entry); if (Directory.Exists(entry)) CheckTree(entry); }
        }
        static async Task<bool> Matches(string path, PackageFileEntry file, CancellationToken cancellation)
        {
            Safe(path);
            if (!File.Exists(path) || new FileInfo(path).Length != file.Length) return false;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
            using var hash = SHA256.Create();
            var buffer = new byte[65536]; int read;
            while ((read = await stream.ReadAsync(buffer, 0, buffer.Length, cancellation).ConfigureAwait(false)) > 0)
                hash.TransformBlock(buffer, 0, read, buffer, 0);
            hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            return PackageManifest.Hex(hash.Hash!) == file.Sha256;
        }
        public async Task<InstalledRecording> InstallAsync(byte[] manifestBytes, string expectedIdentity,
            Func<PackageFileEntry, string, CancellationToken, Task> downloadFile, CancellationToken cancellation,
            IProgress<float>? progress = null, Func<long>? availableBytes = null)
        {
            // Own the input before any await: callers cannot change the pinned manifest during installation.
            if (manifestBytes.Length > PackageManifest.MaximumJsonBytes) throw new InvalidDataException("Manifest exceeds bound");
            manifestBytes = (byte[])manifestBytes.Clone();
            var manifest = new PackageManifest(manifestBytes, supported, expectedIdentity);
            if (!manifest.Complete) throw new InvalidDataException("Incomplete development package cannot be installed");
            string destination = Destination(manifest.Identity);
            await mutation.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                if (Directory.Exists(destination))
                {
                    var existing = ReadManifest(destination, manifest.Identity);
                    using var installed = new LocalPackageStore(destination, existing);
                    await installed.VerifyAsync(cancellation).ConfigureAwait(false);
                    await PackageVerifier.VerifyAsync(installed, cancellation).ConfigureAwait(false);
                    return new InstalledRecording(destination, existing);
                }
                string stage = System.IO.Path.Combine(partial, manifest.Identity);
                Safe(stage); Directory.CreateDirectory(stage);
                string data = System.IO.Path.Combine(stage, "data"); Safe(data); Directory.CreateDirectory(data);
                long total = manifest.Files.Values.Aggregate((long)manifestBytes.Length, (sum, f) => checked(sum + f.Length));
                var verified = new HashSet<uint>();
                long missing = 0;
                foreach (var file in manifest.Files.Values)
                {
                    string target = System.IO.Path.Combine(data, file.Path);
                    if (await Matches(target, file, cancellation).ConfigureAwait(false)) verified.Add(file.Id);
                    else missing = checked(missing + file.Length);
                }
                long available = availableBytes?.Invoke() ?? new DriveInfo(root).AvailableFreeSpace;
                if (available < checked(missing + manifestBytes.Length + 1024 * 1024)) throw new IOException("Insufficient storage for recording installation");
                long done = 0;
                foreach (var file in manifest.Files.Values.OrderBy(f => f.Id))
                {
                    cancellation.ThrowIfCancellationRequested();
                    string target = System.IO.Path.Combine(data, file.Path); Safe(target);
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
                    if (!verified.Contains(file.Id))
                    {
                        long free = availableBytes?.Invoke() ?? new DriveInfo(root).AvailableFreeSpace;
                        if (free < checked(file.Length + manifestBytes.Length + 1024 * 1024)) throw new IOException("Insufficient storage for recording installation");
                        string incoming = System.IO.Path.Combine(stage, file.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".part");
                        Safe(incoming); if (File.Exists(incoming)) File.Delete(incoming);
                        await downloadFile(file, incoming, cancellation).ConfigureAwait(false);
                        cancellation.ThrowIfCancellationRequested();
                        if (!await Matches(incoming, file, cancellation).ConfigureAwait(false)) throw new InvalidDataException("Downloaded recording checksum mismatch: " + file.Path);
                        if (File.Exists(target)) File.Delete(target);
                        File.Move(incoming, target);
                    }
                    done += file.Length; progress?.Report((float)((double)done / total));
                }
                using (var store = new LocalPackageStore(data, manifest))
                {
                    await store.VerifyAsync(cancellation).ConfigureAwait(false);
                    await PackageVerifier.VerifyAsync(store, cancellation).ConfigureAwait(false);
                }
                cancellation.ThrowIfCancellationRequested();
                string manifestPath = System.IO.Path.Combine(data, "manifest.json"); Safe(manifestPath);
                File.WriteAllBytes(manifestPath, manifestBytes);
                Safe(destination); Directory.Move(data, destination);
                CheckTree(stage); Directory.Delete(stage, true);
                progress?.Report(1);
                return new InstalledRecording(destination, manifest);
            }
            finally { mutation.Release(); }
        }
    }
}
