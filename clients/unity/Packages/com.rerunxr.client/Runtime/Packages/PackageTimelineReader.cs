#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Packages
{
    /// <summary>Random-access reconstruction reads a bounded checkpoint chain, never recording history.</summary>
    public sealed class PackageTimelineReader
    {
        sealed class Page
        {
            public uint File;
            public long First, Last;
            public int Count;
        }
        readonly IPackageStore store;
        readonly Page[] checkpoints, transitions, steps;
        readonly SemaphoreSlim pageGate=new SemaphoreSlim(1,1),reconstructionGate=new SemaphoreSlim(1,1);
        PackageState? forwardState;
        long forwardCheckpoint;
        int forwardTransactions,forwardBytes;
        public int CachedStateBytes {get;private set;}
        readonly Dictionary<(uint,PackageIndexKind,long,long,int),PackageStateRecord[]> recordPages=new Dictionary<(uint,PackageIndexKind,long,long,int),PackageStateRecord[]>();
        readonly LinkedList<(uint,PackageIndexKind,long,long,int)> recordLru=new LinkedList<(uint,PackageIndexKind,long,long,int)>();
        public int CachedRecordPageCount {get {lock(recordPages)return recordPages.Count;}}
        public int CachedRecordBytes {get {lock(recordPages)return recordPages.Values.Sum(records=>records.Length*32);}}
        public string TimelineId { get; }
        public TimelineRange Bounds { get; }

        PackageTimelineReader(IPackageStore store, JObject directory)
        {
            this.store = store;
            TimelineId = PackageManifest.Text(directory["timeline_id"], 4096);
            var range = PackageManifest.Array(directory["range"]);
            if (range.Count != 2) throw new InvalidDataException("Invalid package timeline range");
            Bounds = new TimelineRange(Time(range[0]), Time(range[1]));
            checkpoints = ReadPages(directory["checkpoints"]);
            transitions = ReadPages(directory["transitions"]);
            steps = ReadPages(directory["steps"]);
            if (checkpoints.Length == 0 || checkpoints[0].First != Bounds.Start) throw new InvalidDataException("Missing initial checkpoint");
        }

        public static async Task<PackageTimelineReader> OpenAsync(IPackageStore store, uint directoryFile, CancellationToken cancellation)
        {
            if (!store.Manifest.Files.TryGetValue(directoryFile, out var file) || file.Length > PackageManifest.MaximumJsonBytes) throw new InvalidDataException("Invalid timeline directory file");
            var bytes = await store.ReadAsync(file.Id, 0, (int)file.Length, cancellation).ConfigureAwait(false);
            return new PackageTimelineReader(store, PackageManifest.ParseObject(bytes));
        }

        Page[] ReadPages(JToken? token)
        {
            var output = new List<Page>();
            foreach (var entry in PackageManifest.Array(token))
            {
                var page = new Page { File = PackageManifest.UInt(entry["file_id"]), First = Time(entry["first"]), Last = Time(entry["last"]) };
                uint count = PackageManifest.UInt(entry["count"]);
                if (count == 0 || count > PackageIndex.MaximumPageBytes / 8 || page.First > page.Last || page.First < Bounds.Start || page.Last > Bounds.End ||
                    output.Count != 0 && output[output.Count - 1].Last >= page.First || !store.Manifest.Files.ContainsKey(page.File)) throw new InvalidDataException("Invalid/overlapping timeline pages");
                page.Count = (int)count;
                output.Add(page);
            }
            return output.ToArray();
        }

        static long Time(JToken? value)
        {
            if (value?.Type != JTokenType.String || !long.TryParse((string?)value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long time)) throw new InvalidDataException("Expected decimal-string timestamp");
            return time;
        }

        async Task<byte[]> ReadPage(Page page, PackageIndexKind kind, CancellationToken cancellation)
        {
            var file = store.Manifest.Files[page.File];
            if (file.Length > PackageIndex.HeaderBytes + PackageIndex.MaximumPageBytes) throw new InvalidDataException("Index file exceeds page bound");
            var bytes = await store.ReadAsync(page.File, 0, (int)file.Length, cancellation).ConfigureAwait(false);
            if (PackageIndex.Validate(bytes, kind) != page.Count) throw new InvalidDataException("Index count differs from directory");
            return bytes;
        }

        async Task<PackageStateRecord[]> ReadRecords(Page page, PackageIndexKind kind, CancellationToken cancellation)
        {
            var key=(page.File,kind,page.First,page.Last,page.Count);
            await pageGate.WaitAsync(cancellation).ConfigureAwait(false);
            try {
                cancellation.ThrowIfCancellationRequested();
                lock(recordPages)if(recordPages.TryGetValue(key,out var hit)){recordLru.Remove(key);recordLru.AddLast(key);return hit;}
            byte[] bytes = await ReadPage(page, kind, cancellation).ConfigureAwait(false);
            var records = new PackageStateRecord[page.Count];
            for (int i = 0; i < records.Length; i++)
            {
                var r = new PackageStateRecord(bytes.AsSpan(32 + i * 32, 32));
                if (i > 0 && records[i - 1].Time >= r.Time || !store.Manifest.Files.TryGetValue(r.FileId, out var file) ||
                    r.Offset > (ulong)file.Length || (ulong)r.Length > (ulong)file.Length - r.Offset) throw new InvalidDataException("Unsorted/out-of-file state record");
                records[i] = r;
            }
            if (records[0].Time != page.First || records[records.Length - 1].Time != page.Last) throw new InvalidDataException("Index range differs from directory");
            cancellation.ThrowIfCancellationRequested();
            lock(recordPages){
                if(recordPages.Count==2){recordPages.Remove(recordLru.First!.Value);recordLru.RemoveFirst();}
                recordPages.Add(key,records);recordLru.AddLast(key);
            }
            return records;
            }
            finally{pageGate.Release();}
        }

        async IAsyncEnumerable<PackageStateRecord> AllRecords(Page[] pages, PackageIndexKind kind,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellation)
        {
            foreach (var page in pages)
                foreach (var record in await ReadRecords(page, kind, cancellation).ConfigureAwait(false))
                { cancellation.ThrowIfCancellationRequested(); yield return record; }
        }

        /// <summary>Validate all epochs and original steps. Two cached pages plus bounded iterator/read scratch.</summary>
        public async Task VerifyAsync(Func<PackageState, CancellationToken, Task> verifyState, CancellationToken cancellation)
        {
            await using var cp = AllRecords(checkpoints, PackageIndexKind.Checkpoints, cancellation).GetAsyncEnumerator(cancellation);
            await using var tx = AllRecords(transitions, PackageIndexKind.Transitions, cancellation).GetAsyncEnumerator(cancellation);
            bool hasCp = await cp.MoveNextAsync().ConfigureAwait(false), hasTx = await tx.MoveNextAsync().ConfigureAwait(false);
            while (hasCp || hasTx)
            {
                cancellation.ThrowIfCancellationRequested();
                if (hasCp && hasTx && cp.Current.Time == tx.Current.Time) throw new InvalidDataException("Checkpoint and transition overlap");
                bool checkpoint = hasCp && (!hasTx || cp.Current.Time < tx.Current.Time);
                var record = checkpoint ? cp.Current : tx.Current;
                var state = await ReconstructAsync(record.Time, cancellation).ConfigureAwait(false);
                if (state.Time != record.Time || state.NextOrdinal != (checkpoint ? record.Ordinal : checked(record.Ordinal + 1)))
                    throw new InvalidDataException("Reconstructed epoch differs from its index");
                await verifyState(state, cancellation).ConfigureAwait(false);
                if (checkpoint) hasCp = await cp.MoveNextAsync().ConfigureAwait(false);
                else hasTx = await tx.MoveNextAsync().ConfigureAwait(false);
            }
            foreach (var page in steps)
            {
                byte[] bytes = await ReadPage(page, PackageIndexKind.Steps, cancellation).ConfigureAwait(false);
                long? previous = null;
                for (int i = 0; i < page.Count; i++)
                {
                    long time = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(32 + i * 8, 8));
                    if (i == 0 && time != page.First || i == page.Count - 1 && time != page.Last || previous.HasValue && previous.Value >= time)
                        throw new InvalidDataException("Unordered source-step page");
                    previous = time;
                }
            }
        }

        static int LastAtOrBefore(Page[] pages, long target)
        {
            int lo = 0, hi = pages.Length;
            while (lo < hi) { int mid = lo + (hi - lo) / 2; if (pages[mid].First <= target) lo = mid + 1; else hi = mid; }
            return lo - 1;
        }

        public async Task<PackageState> ReconstructAsync(long target, CancellationToken cancellation)
        {
            await reconstructionGate.WaitAsync(cancellation).ConfigureAwait(false);
            try {
            if (target < Bounds.Start || target > Bounds.End) throw new ArgumentOutOfRangeException(nameof(target));
            int index = LastAtOrBefore(checkpoints, target);
            if (index < 0) throw new InvalidDataException("Missing checkpoint");
            var records = await ReadRecords(checkpoints[index], PackageIndexKind.Checkpoints, cancellation).ConfigureAwait(false);
            var checkpoint = records.Last(r => r.Time <= target);
            bool incremental=forwardState!=null&&forwardCheckpoint==checkpoint.Time&&forwardState.Time<=target;
            var state=incremental?forwardState!.Copy():new PackageState(await store.ReadAsync(checkpoint.FileId,checkpoint.Offset,checkpoint.Length,cancellation).ConfigureAwait(false),store.Manifest.AllowLargeF16Volumes);
            if(state.TimelineId!=TimelineId||!incremental&&(state.Time!=checkpoint.Time||state.NextOrdinal!=checkpoint.Ordinal))throw new InvalidDataException("Checkpoint index mismatch");
            long anchor=state.Time;
            int transactions=incremental?forwardTransactions:0,bytes=incremental?forwardBytes:0;
            int firstPage = Math.Max(0, LastAtOrBefore(transitions, anchor));
            for (int p = firstPage; p < transitions.Length && transitions[p].First <= target; p++)
            {
                if (transitions[p].Last <= anchor) continue;
                foreach (var record in await ReadRecords(transitions[p], PackageIndexKind.Transitions, cancellation).ConfigureAwait(false))
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (record.Time <= anchor || record.Time > target) continue;
                    bytes = checked(bytes + record.Length);
                    if (++transactions > 256 || bytes > PackageManifest.MaximumJsonBytes) throw new InvalidDataException("Checkpoint reconstruction bound exceeded");
                    byte[] delta = await store.ReadAsync(record.FileId, record.Offset, record.Length, cancellation).ConfigureAwait(false);
                    var metadata = PackageManifest.ParseObject(delta);
                    if (PackageManifest.Integer(metadata["t"]) != record.Time || PackageManifest.ULong(metadata["ordinal"]) != record.Ordinal) throw new InvalidDataException("Delta index mismatch");
                    state.Apply(metadata);
                }
            }
            cancellation.ThrowIfCancellationRequested();
            if(!incremental||forwardState!.Time!=state.Time){
                int encoded=state.EncodedBytes;
                // One detached, validated forward state. Large valid states retain random access.
                forwardState=encoded<=16*1024*1024?state.Copy():null;
                CachedStateBytes=forwardState==null?0:encoded;
                forwardCheckpoint=checkpoint.Time;forwardTransactions=transactions;forwardBytes=bytes;
            }
            return state;
            }
            finally{reconstructionGate.Release();}
        }

        /// <summary>Next prepared state boundary; original sensor steps remain a separate index.</summary>
        public async Task<long?> NextTransitionAsync(long cursor,CancellationToken cancellation)
        {
            if(cursor<Bounds.Start||cursor>Bounds.End)throw new ArgumentOutOfRangeException(nameof(cursor));
            long? next=null;
            foreach(var pair in new[]{(checkpoints,PackageIndexKind.Checkpoints),(transitions,PackageIndexKind.Transitions)}){
                int page=Math.Max(0,LastAtOrBefore(pair.Item1,cursor));
                while(page<pair.Item1.Length){
                    if(pair.Item1[page].Last<=cursor){page++;continue;}
                    var records=await ReadRecords(pair.Item1[page],pair.Item2,cancellation).ConfigureAwait(false);
                    int lo=0,hi=records.Length;while(lo<hi){int mid=lo+(hi-lo)/2;if(records[mid].Time<=cursor)lo=mid+1;else hi=mid;}
                    if(lo<records.Length){next=next.HasValue?Math.Min(next.Value,records[lo].Time):records[lo].Time;break;}page++;
                }
            }
            return next;
        }

        public async Task<long?> NeighborAsync(long cursor, int direction, CancellationToken cancellation)
        {
            if (direction != -1 && direction != 1) throw new ArgumentOutOfRangeException(nameof(direction));
            int p = LastAtOrBefore(steps, cursor);
            if (direction == 1 && p < 0) p = 0;
            while (p >= 0 && p < steps.Length)
            {
                byte[] bytes = await ReadPage(steps[p], PackageIndexKind.Steps, cancellation).ConfigureAwait(false);
                var times = new long[steps[p].Count];
                for (int i = 0; i < times.Length; i++)
                {
                    times[i] = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(32 + i * 8, 8));
                    if (i > 0 && times[i - 1] >= times[i]) throw new InvalidDataException("Unsorted source steps");
                }
                if (times[0] != steps[p].First || times[times.Length - 1] != steps[p].Last) throw new InvalidDataException("Step directory mismatch");
                int lo = 0, hi = times.Length;
                while (lo < hi) { int mid = lo + (hi - lo) / 2; if (direction == 1 ? times[mid] <= cursor : times[mid] < cursor) lo = mid + 1; else hi = mid; }
                int selected = direction == 1 ? lo : lo - 1;
                if (selected >= 0 && selected < times.Length) return times[selected];
                p += direction;
            }
            return null;
        }
    }
}
