using RerunXR.Client;
using Newtonsoft.Json.Linq;

static class ImageQueueChecks
{
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    static void Until(Func<bool> condition) { Check(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(10)), "Decoder worker timed out"); }
    public static void Run()
    {
        var fixture=JObject.Parse(File.ReadAllText("tests/fixtures/encoded-images.json"));
        var tile=new ImageTile(Convert.FromHexString((string)fixture["png_frame_hex"]!));
        var main=Environment.CurrentManagedThreadId; int calls=0;
        using var entered=new ManualResetEventSlim(); using var proceed=new ManualResetEventSlim();
        using (var queue=new ImageDecodeQueue(t => {
            Check(Environment.CurrentManagedThreadId!=main,"Decode ran on caller thread");
            Interlocked.Increment(ref calls); entered.Set(); proceed.Wait(); return new byte[t.Pixels*4];
        }))
        {
            Check(queue.Enqueue(1,tile),"First job deferred"); entered.Wait(TimeSpan.FromSeconds(10));
            Check(queue.Enqueue(2,tile) && queue.Enqueue(3,tile) && !queue.Enqueue(4,tile),"Waiting queue bound violated");
            Check(queue.ActiveCount==1 && queue.WaitingCount==2 && queue.ReservedBytes==48,"Queue accounting mismatch");
            queue.SetRequired(new HashSet<ulong>{4});
            Check(queue.WaitingCount==0 && queue.ReservedBytes==16,"Obsolete queued jobs retained");
            Check(queue.Enqueue(4,tile),"Deferred job lost"); proceed.Set();
            Until(()=>queue.Get(4)?.State==ImageDecodeQueue.Phase.Uploading);
            Check(queue.Get(1)==null && calls==2 && queue.ReservedBytes==16,"Obsolete active result retained");
            queue.Release(4); Check(queue.ReservedBytes==0 && queue.Get(4)!.Output==null,"Completed buffer retained");
            queue.Reset(); Check(queue.Get(4)==null,"Reset retained state");
        }
        entered.Reset(); proceed.Reset();
        using (var queue=new ImageDecodeQueue(t => { entered.Set(); proceed.Wait(); return new byte[t.Pixels*4]; }))
        {
            queue.Enqueue(1,tile); Check(entered.Wait(TimeSpan.FromSeconds(10)),"Active reset test did not start");
            queue.Reset(); Check(queue.Enqueue(1,tile),"Reconnect did not admit same blob in a new generation");
            proceed.Set(); Until(()=>queue.Get(1)?.State==ImageDecodeQueue.Phase.Uploading);
            Check(queue.ReservedBytes==16,"Stale generation leaked/replaced a new result");
            queue.Release(1);
        }
        entered.Reset(); proceed.Reset();
        using (var queue=new ImageDecodeQueue(t=>{entered.Set();proceed.Wait();return new byte[t.Pixels*4];}))
        {
            queue.Enqueue(1,tile);Check(entered.Wait(TimeSpan.FromSeconds(10)),"Source close decode did not start");
            queue.Reset();var idle=queue.WaitForIdleAsync();
            Check(!idle.IsCompleted,"Source close released an active encoded input");
            proceed.Set();Check(idle.Wait(TimeSpan.FromSeconds(10)),"Source decoder did not retire");
            Check(queue.ReservedBytes==0&&queue.ActiveCount==0,"Source close retained decoder reservations");
        }
        using(var queue=new ImageDecodeQueue(t=>Enumerable.Repeat((byte)255,t.Pixels*4).ToArray()))
        {
            queue.Enqueue(1,tile);Until(()=>queue.Get(1)?.State==ImageDecodeQueue.Phase.Uploading);
            Check(queue.Get(1)!.IsOpaque,"Worker failed opaque alpha classification");
        }
        using(var queue=new ImageDecodeQueue(t=>new byte[t.Pixels*4]))
        {
            queue.Enqueue(1,tile);Until(()=>queue.Get(1)?.State==ImageDecodeQueue.Phase.Uploading);
            Check(!queue.Get(1)!.IsOpaque,"Worker lost transparent alpha");
        }
        calls=0;
        using (var queue=new ImageDecodeQueue(t=> { Interlocked.Increment(ref calls); throw new Exception("malformed PNG"); }))
        {
            queue.Enqueue(1,tile); Until(()=>queue.Get(1)?.State==ImageDecodeQueue.Phase.Failed);
            for(var i=0;i<10;i++) Check(!queue.Enqueue(1,tile),"Failed job retried");
            Check(calls==1 && queue.ReservedBytes==0 && queue.Get(1)!.Error!.Contains("malformed"),"Failure accounting/diagnostic mismatch");
            queue.Reset(); queue.Enqueue(1,tile); Until(()=>queue.Get(1)?.State==ImageDecodeQueue.Phase.Failed);
            Check(calls==2,"Session reset did not allow retry");
        }
        // Keep completed output staged while admitting more maximum-size jobs.
        var frame=new byte[32+1280*720*4];
        Array.Copy(tile.Frame,frame,32); BitConverter.GetBytes((uint)(frame.Length-24)).CopyTo(frame,20);
        BitConverter.GetBytes((ushort)1280).CopyTo(frame,24); BitConverter.GetBytes((ushort)720).CopyTo(frame,26); frame[28]=4;
        var maximum=new ImageTile(frame);
        using (var queue=new ImageDecodeQueue(t=>new byte[t.Pixels*4]))
        {
            for(ulong id=1;id<=4;id++) { Check(queue.Enqueue(id,maximum),"In-budget staging deferred"); Until(()=>queue.Get(id)?.State==ImageDecodeQueue.Phase.Uploading); }
            Check(!queue.Enqueue(5,maximum) && queue.ReservedBytes<=ImageDecodeQueue.ByteLimit,"Staging cap violated");
            queue.Reset(); Check(queue.ReservedBytes==0,"Reset leaked staging reservations");
        }
        Console.WriteLine("PASS: single background decoder, queue saturation, obsolete results, failure terminality, session reset and 16 MiB staging cap");
    }
}
