#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace RerunXR.Client
{
    public static class NativeImageDecoder
    {
        [DllImport("rerun_image_decoder", CallingConvention = CallingConvention.Cdecl)]
        static extern int rx_decode(IntPtr input, UIntPtr length, int format, int width, int height, IntPtr output, UIntPtr capacity);
        public static byte[] Decode(ImageTile tile)
        {
            var output = new byte[checked(tile.Pixels * 4)];
            var src = GCHandle.Alloc(tile.Frame, GCHandleType.Pinned);
            var dst = GCHandle.Alloc(output, GCHandleType.Pinned);
            try
            {
                var result = rx_decode(IntPtr.Add(src.AddrOfPinnedObject(), ImageTile.PixelsOffset),
                    (UIntPtr)(tile.Frame.Length - ImageTile.PixelsOffset), tile.Format, tile.Width, tile.Height,
                    dst.AddrOfPinnedObject(), (UIntPtr)output.Length);
                if (result != 0) throw new InvalidOperationException(result == 3 ? "Decoded dimensions differ from IMG metadata" : "Native JPEG/PNG decode failed (" + result + ")");
                return output;
            }
            catch (DllNotFoundException error) { throw new InvalidOperationException("JPEG/PNG decoder capability unavailable: native plugin missing for this platform", error); }
            catch (EntryPointNotFoundException error) { throw new InvalidOperationException("JPEG/PNG decoder capability unavailable: incompatible native plugin", error); }
            finally { dst.Free(); src.Free(); }
        }
    }

    /// <summary>One worker, two waiting jobs. Reservations include queued, active and upload staging bytes.</summary>
    public sealed class ImageDecodeQueue : IDisposable
    {
        public const long ByteLimit = 16 * 1024 * 1024;
        public enum Phase { Queued, Decoding, Uploading, Ready, Failed }
        public sealed class Job
        {
            public readonly ulong Id;
            public ImageTile? Tile;
            public byte[]? Output;
            public string? Error;
            public volatile Phase State;
            public double DecodeMilliseconds;
            public bool IsOpaque;
            internal readonly long Generation;
            internal readonly int Bytes;
            internal Job(ulong id, ImageTile tile, long generation) { Id=id; Tile=tile; Generation=generation; Bytes=tile.Pixels*4; }
        }
        readonly object gate = new object();
        readonly Dictionary<ulong, Job> jobs = new Dictionary<ulong, Job>();
        readonly Queue<Job> waiting = new Queue<Job>();
        readonly Func<ImageTile, byte[]> decode;
        readonly long byteLimit;
        public long MaximumOutputBytes => byteLimit;
        readonly Thread worker;
        Job? active;
        bool stopped;
        long generation, reserved;
        TaskCompletionSource<bool>? idle;
        public Task WaitForIdleAsync()
        {
            lock(gate) return active==null&&waiting.Count==0 ? Task.CompletedTask : (idle??=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        }
        void CompleteIdle(){if(active==null&&waiting.Count==0){idle?.TrySetResult(true);idle=null;}}
        public long ReservedBytes { get { lock(gate) return reserved; } }
        public int WaitingCount { get { lock(gate) return waiting.Count; } }
        public int ActiveCount { get { lock(gate) return active == null ? 0 : 1; } }
        double lastDecodeMilliseconds;
        public double LastDecodeMilliseconds { get { lock(gate) return lastDecodeMilliseconds; } }
        public ImageDecodeQueue(Func<ImageTile, byte[]>? decoder = null, long byteLimit = ByteLimit-16384)
        {
            if(byteLimit<4||byteLimit>ByteLimit)throw new ArgumentOutOfRangeException(nameof(byteLimit));this.byteLimit=byteLimit;
            decode = decoder ?? NativeImageDecoder.Decode;
            worker = new Thread(Work) { IsBackground=true, Name="Rerun image decoder" }; worker.Start();
        }
        public Job? Get(ulong id) { lock(gate) return jobs.TryGetValue(id, out var job) ? job : null; }
        public bool Enqueue(ulong id, ImageTile tile)
        {
            lock(gate)
            {
                if (stopped || jobs.ContainsKey(id)) return false;
                var bytes = tile.Pixels*4;
                if (waiting.Count >= 2 || reserved + bytes > byteLimit) return false;
                var job = new Job(id,tile,generation); jobs.Add(id,job); waiting.Enqueue(job); reserved += bytes;
                ReplayTrace.Record(ReplayStage.DecodeQueued,resource:id,value:reserved);
                Monitor.Pulse(gate); return true;
            }
        }
        public void Release(ulong id)
        {
            lock(gate) if (jobs.TryGetValue(id,out var job) && job.State == Phase.Uploading)
            { job.Output=null; job.Tile=null; job.State=Phase.Ready; reserved -= job.Bytes; }
        }
        public void Forget(ulong id) { lock(gate) jobs.Remove(id); }
        // A changed required set invalidates obsolete work, including a decode already in progress.
        public void SetRequired(HashSet<ulong> required)
        {
            lock(gate)
            {
                foreach (var job in jobs.Values.Where(j => !required.Contains(j.Id) && j.State != Phase.Failed && j.State != Phase.Ready).ToArray())
                {
                    jobs.Remove(job.Id);
                    if (job != active) { reserved -= job.Bytes; job.Output=null; job.Tile=null; }
                }
                var keep = waiting.Where(j => jobs.TryGetValue(j.Id,out var current) && current == j).ToArray();
                waiting.Clear(); foreach(var job in keep) waiting.Enqueue(job);
            }
        }
        public void Reset()
        {
            lock(gate)
            {
                generation++;
                foreach (var job in jobs.Values) if (job != active && (job.State == Phase.Queued || job.State == Phase.Uploading)) { reserved -= job.Bytes; job.Output=null; job.Tile=null; }
                waiting.Clear(); jobs.Clear();
                CompleteIdle();
            }
        }
        void Work()
        {
            while (true)
            {
                Job job;
                lock(gate)
                {
                    while (!stopped && waiting.Count == 0) Monitor.Wait(gate);
                    if (stopped) return;
                    job = waiting.Dequeue(); active=job; job.State=Phase.Decoding;ReplayTrace.Record(ReplayStage.DecodeStart,resource:job.Id);
                }
                byte[]? output=null; string? error=null;
                var timer=Stopwatch.StartNew();
                try {
                    output=decode(job.Tile!); if (output.Length != job.Bytes) throw new InvalidOperationException("Invalid decoder output length");
                    // Classify alpha on the decoder worker, never scan a full camera frame on the render thread.
                    job.IsOpaque=true;
                    for(int alpha=3;alpha<output.Length;alpha+=4)if(output[alpha]!=255){job.IsOpaque=false;break;}
                }
                catch(Exception exception) { error=exception.Message; output=null; }
                lock(gate)
                {
                    ReplayTrace.Record(ReplayStage.DecodeEnd,resource:job.Id,value:timer.ElapsedTicks);
                    active=null; lastDecodeMilliseconds=job.DecodeMilliseconds=timer.Elapsed.TotalMilliseconds;
                    if (stopped || job.Generation != generation || !jobs.TryGetValue(job.Id,out var current) || current != job)
                    { ReplayTrace.Record(ReplayStage.DecodeDiscarded,resource:job.Id);reserved -= job.Bytes; job.Tile=null; CompleteIdle(); continue; }
                    job.Tile=null; job.Error=error; job.Output=output;
                    job.State=error == null ? Phase.Uploading : Phase.Failed;
                    if (error != null) reserved -= job.Bytes;
                    CompleteIdle();
                }
            }
        }
        public void Dispose() { lock(gate) { if(stopped) return; Reset(); stopped=true; Monitor.PulseAll(gate); } worker.Join(); }
    }
}
