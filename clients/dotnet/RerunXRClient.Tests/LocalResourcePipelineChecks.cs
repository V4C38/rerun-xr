using System.Buffers.Binary;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Client.Packages;
using RerunXR.Client.Replay;

static class LocalResourcePipelineChecks
{
    static void Need(bool value, string message) { if (!value) throw new Exception(message); }
    sealed class MemoryStore : IPackageStore
    {
        readonly Dictionary<uint, byte[]> files = new();
        readonly JArray inventory = new();
        readonly object gate = new();
        readonly TaskCompletionSource<bool> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        uint next, pack;
        int reads, active;
        public readonly TaskCompletionSource<bool> PairStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Pause, FailFirst;
        public int MaximumActive { get; private set; }
        public int Active { get { lock (gate) return active; } }
        public readonly List<ulong> Offsets = new();
        public readonly Dictionary<ulong, byte[]> Expected = new();
        public PackageManifest Manifest { get; }
        public MemoryStore()
        {
            var frames = new List<(ulong Id, byte[] Bytes)>();
            for (int i = 0; i < 4; i++)
            {
                var frame = new byte[36]; Encoding.ASCII.GetBytes("IMG ").CopyTo(frame, 0);
                BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(20), 12);
                BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(24), 1);
                BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(26), 1);
                frame[28] = 4; frame[29] = 1; frame[32] = (byte)(20 + i); frame[35] = 255;
                ulong id = ResourceContentId.Compute(frame); BinaryPrimitives.WriteUInt64LittleEndian(frame.AsSpan(8), id);
                Expected.Add(id, frame); frames.Add((id, frame));
            }
            // Deliberately oppose content-ID order so the test detects arbitrary
            // hash-order pack seeks, rather than relying on incidental fixture IDs.
            frames = frames.OrderByDescending(frame => frame.Id).ToList();
            pack = Add("blobs/data-0000.pack", frames.SelectMany(frame => frame.Bytes).ToArray());
            var offsets = frames.Select((frame, i) => (frame.Id, Offset: (ulong)(i * 36))).ToDictionary(v => v.Id, v => v.Offset);
            var index = Index(PackageIndexKind.Blobs, 4); int row = 0;
            foreach (var frame in frames.OrderBy(frame => frame.Id))
            {
                int offset = 32 + row++ * 64;
                BinaryPrimitives.WriteUInt64LittleEndian(index.AsSpan(offset), frame.Id);
                BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(offset + 8), pack);
                BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(offset + 12), 36);
                BinaryPrimitives.WriteUInt64LittleEndian(index.AsSpan(offset + 16), offsets[frame.Id]);
                Encoding.ASCII.GetBytes("IMG ").CopyTo(index, offset + 24);
                Convert.FromHexString(PackageManifest.ComputeHash(frame.Bytes)).CopyTo(index, offset + 32);
            }
            uint blobIndex = Add("blobs/index.idx", index);
            Json("blobs/directory.json", new JObject { ["pages"] = new JArray(new JObject { ["file_id"] = blobIndex, ["count"] = 4, ["first"] = frames.Min(frame => frame.Id).ToString("x16"), ["last"] = frames.Max(frame => frame.Id).ToString("x16") }) });
            var state = new JObject {
                ["timeline_id"] = "log_time", ["t"] = 0, ["next_ordinal"] = 0, ["provenance"] = new JObject(),
                ["blueprint"] = new JObject { ["views"] = new JArray(new JObject { ["view_id"] = 0, ["class"] = "Spatial2D" }) },
                ["scene"] = new JObject { ["timeline"] = "log_time", ["t"] = 0, ["entities"] = new JArray(frames.Select((frame, i) => new JObject { ["view_id"] = 0, ["entity_idx"] = i + 1, ["kind"] = "image", ["blob_ids"] = new JArray(frame.Id), ["params"] = new JObject { ["resolution"] = new JArray(1, 1), ["opacity"] = 1, ["filter"] = 1 } })) }
            };
            uint stateFile = Json("timelines/0000/state.pack", state);
            var checkpoint = Index(PackageIndexKind.Checkpoints, 1);
            BinaryPrimitives.WriteUInt32LittleEndian(checkpoint.AsSpan(48), stateFile);
            BinaryPrimitives.WriteUInt32LittleEndian(checkpoint.AsSpan(52), (uint)files[stateFile].Length);
            uint checkpointFile = Add("timelines/0000/checkpoints.idx", checkpoint);
            var steps = Index(PackageIndexKind.Steps, 1); uint stepFile = Add("timelines/0000/steps.idx", steps);
            JObject Page(uint id) => new() { ["file_id"] = id, ["count"] = 1, ["first"] = "0", ["last"] = "0" };
            Json("timelines/0000/directory.json", new JObject { ["timeline_id"] = "log_time", ["range"] = new JArray("0", "0"), ["checkpoints"] = new JArray(Page(checkpointFile)), ["transitions"] = new JArray(), ["steps"] = new JArray(Page(stepFile)) });
            uint report = Json("metadata/report.json", new JObject());
            var manifest = JObject.Parse((string)JObject.Parse(File.ReadAllText("tests/fixtures/package-v1.json"))["manifest_json"]!);
            manifest["files"] = inventory; manifest["report_file"] = report;
            Manifest = new PackageManifest(Encoding.UTF8.GetBytes(manifest.ToString(Formatting.None)), new HashSet<string> { "scene_v1" });
        }
        uint Add(string path, byte[] bytes) { uint id = next++; files.Add(id, bytes); inventory.Add(new JObject { ["id"] = id, ["path"] = path, ["length"] = bytes.Length, ["sha256"] = PackageManifest.ComputeHash(bytes) }); return id; }
        uint Json(string path, JObject json) => Add(path, Encoding.UTF8.GetBytes(json.ToString(Formatting.None)));
        static byte[] Index(PackageIndexKind kind, int count)
        {
            var bytes = new byte[32 + PackageIndex.Stride(kind) * count]; Encoding.ASCII.GetBytes("RXPK").CopyTo(bytes, 0);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), 1); BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), (ushort)kind);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), 32); BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), (uint)PackageIndex.Stride(kind));
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(16), (ulong)count); return bytes;
        }
        public async Task<byte[]> ReadAsync(uint id, ulong offset, int length, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (id != pack) return files[id].AsSpan((int)offset, length).ToArray();
            int ordinal;
            lock (gate) { ordinal = ++reads; active++; MaximumActive = Math.Max(MaximumActive, active); Offsets.Add(offset); if (reads == 2) PairStarted.TrySetResult(true); }
            try
            {
                if (FailFirst && ordinal == 1) throw new InvalidDataException("Injected resource failure");
                if (Pause) await release.Task; // Deliberately ignore cancellation until this owned read drains.
                else await Task.Delay(10, cancellation);
                cancellation.ThrowIfCancellationRequested();
                return files[id].AsSpan((int)offset, length).ToArray();
            }
            finally { lock (gate) active--; }
        }
        public void Release() { Pause = false; release.TrySetResult(true); }
        public void Dispose() => Release();
    }

    public static async Task Run()
    {
        using (var store = new MemoryStore())
        using (var backend = await LocalReplayBackend.OpenAsync(store, 1024, default))
        {
            using (var frame = await backend.PrepareAsync("log_time", 0, default))
            {
                Need(store.MaximumActive == 2, "Resource reads did not use the bounded pair");
                Need(store.Offsets.Take(2).OrderBy(v => v).SequenceEqual(new ulong[] { 0, 36 }) && store.Offsets.Skip(2).OrderBy(v => v).SequenceEqual(new ulong[] { 72, 108 }), "Resource reads were not grouped by physical pack offset");
                foreach (var value in store.Expected) Need(frame.Blobs.Get(value.Key)!.SequenceEqual(value.Value), "Pipelined resource changed bytes or identity");
                Need(backend.RetainedFramedBytes == 144, "Completed resource accounting differs");
            }
            Need(backend.RetainedFramedBytes == 0, "Successful frame retirement leaked resources");
        }
        foreach (bool failure in new[] { false, true })
        {
            using var store = new MemoryStore { Pause = true, FailFirst = failure };
            using var backend = await LocalReplayBackend.OpenAsync(store, 1024, default);
            using var cancellation = new CancellationTokenSource();
            var opening = backend.PrepareAsync("log_time", 0, cancellation.Token);
            await store.PairStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (!failure) cancellation.Cancel();
            Need(!opening.IsCompleted, "Preparation returned while an admitted read still owned the store");
            store.Release();
            try { using var frame = await opening; throw new Exception("Failed/cancelled resource pair published a candidate"); }
            catch (InvalidDataException) when (failure) { }
            catch (OperationCanceledException) when (!failure) { }
            Need(store.Active == 0 && backend.RetainedFramedBytes == 0, "Failed/cancelled pair leaked admission or jobs");
        }
        using (var store = new MemoryStore())
        using (var backend = await LocalReplayBackend.OpenAsync(store, 100, default))
        {
            try { using var frame = await backend.PrepareAsync("log_time", 0, default); throw new Exception("Over-budget candidate accepted"); }
            catch (InvalidDataException) { }
            Need(backend.RetainedFramedBytes == 0 && backend.PeakFramedBytes <= 100, "Budget failure leaked or overshot admission");
        }
        using (var store = new MemoryStore { Pause = true })
        using (var backend = await LocalReplayBackend.OpenAsync(store, 1024, default))
        {
            var old = backend.PrepareAsync("log_time", 0, default);
            await store.PairStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var replacement = backend.PrepareAsync("log_time", 0, default);
            Need(!replacement.IsCompleted, "Replacement bypassed active preparation ownership");
            store.Release();
            try { using var frame = await old; throw new Exception("Superseded preparation published a candidate"); } catch (OperationCanceledException) { }
            using (var frame = await replacement) Need(backend.IsCurrent(frame), "Replacement candidate is stale");
            Need(store.Active == 0 && backend.RetainedFramedBytes == 0, "Supersession leaked reads or resource references");
        }
        Console.WriteLine("PASS: physical resource batches, two-read admission, exact payloads, failure/cancellation drain, budget rollback and supersession");
    }
}
