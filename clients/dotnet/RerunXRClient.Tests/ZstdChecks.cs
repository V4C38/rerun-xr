using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using Newtonsoft.Json.Linq;
using RerunXR.Client;

static class ZstdChecks
{
    static void Check(bool value,string reason){if(!value)throw new Exception(reason);}
    sealed class Owner : SynchronizationContext
    {
        readonly ConcurrentQueue<(SendOrPostCallback,object?)> queue=new();
        public int Posts;
        public override void Post(SendOrPostCallback callback,object? state){Interlocked.Increment(ref Posts);queue.Enqueue((callback,state));}
        public T Complete<T>(Task<T> task,Func<long>? version=null)
        {
            long? observed=version?.Invoke();var end=DateTime.UtcNow.AddSeconds(10);
            while(!task.IsCompleted){Check(DateTime.UtcNow<end,"Zstd owner-context timeout");Check(version==null||version()==observed,"Zstd published outside owner context");if(queue.TryDequeue(out var work)){work.Item1(work.Item2);observed=version?.Invoke();}else Thread.Sleep(1);}
            Check(version==null||version()==observed,"Zstd published outside owner callback");return task.GetAwaiter().GetResult();
        }
        public void Complete(Task task)=>Complete(Finish(task));
        static async Task<bool> Finish(Task task){await task;return true;}
    }
    public static void Run()
    {
        var fixture=JObject.Parse(File.ReadAllText("tests/fixtures/zstd/transport.json"));
        foreach(var valid in fixture["valid"]!){var bytes=Convert.FromHexString((string)valid["canonical_hex"]!);Check(BinaryHeader.Read(bytes).Flags==0,"Canonical reader changed");}
        foreach(bool negotiated in new[]{true,false})Loopback(fixture,negotiated,true);
        Loopback(fixture,false,false);
        Check(BinaryFrameCompression.StagingBytes==0,"Zstd staging loan leaked");
        Check(BinaryFrameCompression.IdleContextCount<=2,"Zstd context pool exceeded worker bound");
        BinaryFrameCompression.ClearIdleContexts();Check(BinaryFrameCompression.IdleContextCount==0,"Zstd idle contexts not disposed");
        Console.WriteLine("PASS: real fragmented compressed session preserves canonical u64/minor, owner context, typed/cache atomicity and bounded staging");
    }
    static void Loopback(JObject fixture,bool negotiated,bool offered)
    {
        var valid=fixture["valid"]![1]!;var canonical=Convert.FromHexString((string)valid["canonical_hex"]!);var compressed=Convert.FromHexString((string)valid["wire_hex"]!);
        var badChecksum=Convert.FromHexString((string)fixture["invalid"]![0]!["wire_hex"]!);
        var badTyped=Convert.FromHexString((string)fixture["typed_invalid"]![0]!["wire_hex"]!);
        ulong id=BinaryHeader.Read(canonical).BlobId;
        using var reserve=new TcpListener(IPAddress.Loopback,0);reserve.Start();int port=((IPEndPoint)reserve.LocalEndpoint).Port;reserve.Stop();
        using var listener=new HttpListener();listener.Prefixes.Add($"http://127.0.0.1:{port}/");listener.Start();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var server=Task.Run(async()=>{
            var context=await listener.GetContextAsync();using var socket=(await context.AcceptWebSocketAsync(null)).WebSocket;
            var hello=JObject.Parse(Encoding.UTF8.GetString(await Read(socket,timeout.Token)));Check(hello["extensions"]!.Values<string>().Contains("zstd")==offered,"Client compression offer differs from configured capability");
            await Text(socket,new{type="hello",minor=1,extensions=negotiated||!offered?new[]{"zstd"}:Array.Empty<string>(),time_sync=new{ts_client=0,ts_server=0}},timeout.Token);
            await Text(socket,new{type="scene",entities=new[]{new{entity_idx=73,kind="points",blob_ids=new[]{id}}}},timeout.Token);
            _=await Read(socket,timeout.Token);
            foreach(var bytes in negotiated?new[]{compressed,badChecksum,badTyped}:new[]{compressed}){
                for(int at=0;at<bytes.Length;at+=17){await socket.SendAsync(new ArraySegment<byte>(bytes,at,Math.Min(17,bytes.Length-at)),WebSocketMessageType.Binary,at+17>=bytes.Length,timeout.Token);await Task.Delay(1,timeout.Token);}
            }
        },timeout.Token);
        var previous=SynchronizationContext.Current;var owner=new Owner();SynchronizationContext.SetSynchronizationContext(owner);
        try{
            using var session=new RerunXRSession{EnableZstd=offered};owner.Complete(session.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/rerun-xr"),"bounded-zstd-test-token",timeout.Token));
            Check(owner.Complete(session.ReceiveAsync(timeout.Token))=="hello","Missing negotiated hello");Check(session.ZstdNegotiated==negotiated,"Zstd negotiation mismatch");
            Check(owner.Complete(session.ReceiveAsync(timeout.Token))=="scene","Missing source scene");
            if(negotiated){owner.Posts=0;Check(owner.Complete(session.ReceiveAsync(timeout.Token),()=>session.Blobs.Get(id)==null?0:1)=="PNTS","Compressed resource not decoded");Check(owner.Posts is >=1 and <=6,"Compressed fragmentation captured owner per fragment");Check(session.Blobs.Get(id)!.SequenceEqual(canonical),"Compressed bytes/identity leaked into cache");
                for(int i=0;i<2;i++){bool rejected=false;try{owner.Complete(session.ReceiveAsync(timeout.Token));}catch(InvalidDataException){rejected=true;}Check(rejected,"Corrupt or invalid typed compressed frame accepted");Check(session.Blobs.Get(id)!.SequenceEqual(canonical),"Failed compressed publication mutated existing cache");}
            }else{bool rejected=false;try{owner.Complete(session.ReceiveAsync(timeout.Token));}catch(InvalidDataException){rejected=true;}Check(rejected&&session.Blobs.Get(id)==null,"Unnegotiated compressed frame published");}
            server.GetAwaiter().GetResult();
        }finally{SynchronizationContext.SetSynchronizationContext(previous);listener.Stop();}
    }
    static async Task Text(WebSocket socket,object value,CancellationToken cancellation)=>await socket.SendAsync(Encoding.UTF8.GetBytes(Newtonsoft.Json.JsonConvert.SerializeObject(value)+"\n"),WebSocketMessageType.Text,true,cancellation);
    static async Task<byte[]> Read(WebSocket socket,CancellationToken cancellation){using var stream=new MemoryStream();var buffer=new byte[4096];WebSocketReceiveResult part;do{part=await socket.ReceiveAsync(buffer,cancellation);stream.Write(buffer,0,part.Count);}while(!part.EndOfMessage);return stream.ToArray();}
}
