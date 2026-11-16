using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;

static class TransportContextChecks
{
    sealed class OwnerContext : SynchronizationContext
    {
        readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> work = new();
        readonly int owner = Environment.CurrentManagedThreadId;
        int posts;
        public int Posts => Volatile.Read(ref posts);
        public void Reset() => Interlocked.Exchange(ref posts, 0);
        public override void Post(SendOrPostCallback callback, object? state)
        { Interlocked.Increment(ref posts); work.Enqueue((callback,state)); }
        public void Complete(Task task, Func<long>? version=null)
        {
            var deadline=DateTime.UtcNow.AddSeconds(10);
            var observed=version?.Invoke();
            while(!task.IsCompleted)
            {
                Check(Environment.CurrentManagedThreadId==owner,"owner pump changed threads");
                if(DateTime.UtcNow>deadline)throw new TimeoutException("Transport owner context did not settle");
                Check(version==null || version()==observed,"state changed outside owner callback");
                if(work.TryDequeue(out var item)) {item.Callback(item.State);observed=version?.Invoke();}else Thread.Sleep(1);
            }
            Check(version==null || version()==observed,"state changed outside owner context");
            task.GetAwaiter().GetResult();
        }
    }
    static void Check(bool value,string message){if(!value)throw new Exception(message);}
    static TaskCompletionSource Gate()=>new(TaskCreationOptions.RunContinuationsAsynchronously);
    public static void Run()
    {
        using var reservation=new TcpListener(IPAddress.Loopback,0);reservation.Start();
        var port=((IPEndPoint)reservation.LocalEndpoint).Port;reservation.Stop();
        using var listener=new HttpListener();listener.Prefixes.Add($"http://127.0.0.1:{port}/");listener.Start();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var sceneGate=Gate();var sceneSent=Gate();var blobGate=Gate();var blobSent=Gate();
        var image=ImageFrame();
        // Extra JSON padding is deliberately ignored by the scene reader, but still traverses
        // the real WebSocket transport. No fake network or production-code injection is used.
        var snapshot=Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new {
            type="scene",entities=new[]{new {entity_idx=7,view_id=0,kind="image",blob_ids=new ulong[]{44},@params=new { resolution=new[]{256,256},opacity=1,filter=1 }}},
            transport_padding=new string('x',256*1024) })+"\n");
        var server=Task.Run(async ()=>
        {
            var context=await listener.GetContextAsync();
            using var socket=(await context.AcceptWebSocketAsync(null)).WebSocket;
            var hello=JObject.Parse(Encoding.UTF8.GetString(await Read(socket,timeout.Token)));
            Check((string?)hello["type"]=="hello_request","client did not send real hello");
            await socket.SendAsync(Encoding.UTF8.GetBytes("{\"type\":\"hello\",\"minor\":1,\"extensions\":[\"entity_attachments\",\"multi_view\"],\"time_sync\":{\"ts_client\":0,\"ts_server\":0}}\n"),WebSocketMessageType.Text,true,timeout.Token);
            await sceneGate.Task;
            await Fragment(socket,snapshot,WebSocketMessageType.Text,timeout.Token);sceneSent.SetResult();
            var request=JObject.Parse(Encoding.UTF8.GetString(await Read(socket,timeout.Token)));
            Check((string?)request["type"]=="blob_request"&&request["blob_ids"]!.Select(value=>StrictJson.Unsigned64(value)).SequenceEqual(new ulong[]{44}),"scene did not request its missing image");
            await blobGate.Task;
            await Fragment(socket,image,WebSocketMessageType.Binary,timeout.Token);blobSent.SetResult();
        },timeout.Token);
        var previous=SynchronizationContext.Current;var owner=new OwnerContext();SynchronizationContext.SetSynchronizationContext(owner);
        try
        {
            using var session=new RerunXRSession();
            owner.Complete(session.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/rerun-xr"),"fragmentation-test-token",timeout.Token));
            var hello=session.ReceiveAsync(timeout.Token);owner.Complete(hello);Check(hello.Result=="hello","hello parsing failed");
            owner.Reset();var scene=session.ReceiveAsync(timeout.Token);sceneGate.SetResult();
            owner.Complete(scene,()=>session.SceneRevision);
            Check(sceneSent.Task.Wait(TimeSpan.FromSeconds(5)),"server scene send did not finish");
            Check(scene.Result=="scene"&&session.SceneRevision==1,"owner did not apply complete scene");
            Check(owner.Posts>=1 && owner.Posts<=4,$"fragmented scene posted {owner.Posts} times; fragment reads captured owner context");
            owner.Reset();var blob=session.ReceiveAsync(timeout.Token);blobGate.SetResult();
            owner.Complete(blob,()=>session.Blobs.Get(44)==null?0:1);
            Check(blobSent.Task.Wait(TimeSpan.FromSeconds(5)),"server image send did not finish");
            Check(blob.Result=="IMG "&&session.Blobs.Get(44)!.SequenceEqual(image),"complete image not applied on owner");
            Check(owner.Posts>=1 && owner.Posts<=4,$"fragmented image posted {owner.Posts} times; fragment reads captured owner context");
            server.GetAwaiter().GetResult();
            Console.WriteLine("PASS: real fragmented WebSocket scene/image use bounded owner-context posts and apply state only on owner");
        }
        finally {SynchronizationContext.SetSynchronizationContext(previous);listener.Stop();}
        UnavailableAndDedup();
    }
    static void UnavailableAndDedup()
    {
        using var reservation=new TcpListener(IPAddress.Loopback,0);reservation.Start();
        var port=((IPEndPoint)reservation.LocalEndpoint).Port;reservation.Stop();
        using var listener=new HttpListener();listener.Prefixes.Add($"http://127.0.0.1:{port}/");listener.Start();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        const ulong MissingId=ulong.MaxValue, FollowingId=ulong.MaxValue-1;
        byte[] Snapshot(ulong id)=>Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new {
            type="scene",entities=new[]{new {entity_idx=7,view_id=0,kind="image",blob_ids=new[]{id},@params=new {resolution=new[]{256,256},opacity=1,filter=1}}}})+"\n");
        var server=Task.Run(async ()=>
        {
            var context=await listener.GetContextAsync();using var socket=(await context.AcceptWebSocketAsync(null)).WebSocket;
            _=await Read(socket,timeout.Token);
            await socket.SendAsync(Encoding.UTF8.GetBytes("{\"type\":\"hello\",\"minor\":1,\"extensions\":[],\"time_sync\":{\"ts_client\":0,\"ts_server\":0}}\n"),WebSocketMessageType.Text,true,timeout.Token);
            async Task Scene(ulong id)=>await socket.SendAsync(Snapshot(id),WebSocketMessageType.Text,true,timeout.Token);
            async Task Request(ulong id)
            {
                var request=JObject.Parse(Encoding.UTF8.GetString(await Read(socket,timeout.Token)));
                Check((string?)request["type"]=="blob_request" && request["blob_ids"]!.Select(value=>StrictJson.Unsigned64(value)).SequenceEqual(new[]{id}),
                    "duplicate or incorrectly renewed outstanding blob request: "+request);
            }
            async Task Missing(ulong id)=>await socket.SendAsync(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new {
                type="error",code="blob_unavailable",blob_id=id,message="Frame left server history"})+"\n"),WebSocketMessageType.Text,true,timeout.Token);
            await Scene(MissingId);await Request(MissingId);
            await Scene(MissingId); // Same in-flight ID must not create another request.
            await Scene(FollowingId);await Request(FollowingId); // The next actual request must be for 45.
            await Missing(MissingId); // Obsolete to the current scene, but must notify its pinned renderer.
            await Scene(MissingId);await Request(MissingId); // Terminal response must release the dedup entry.
            await Missing(MissingId); // Still-required failure must remain an actionable error.
        },timeout.Token);
        var previous=SynchronizationContext.Current;var owner=new OwnerContext();var ownerThread=Environment.CurrentManagedThreadId;
        SynchronizationContext.SetSynchronizationContext(owner);
        try
        {
            using var session=new RerunXRSession();var notifications=new List<ulong>();var accepted=new List<long>();
            session.SceneAccepted+=(timeline,cursor,revision)=>{
                Check(Environment.CurrentManagedThreadId==ownerThread&&ReferenceEquals(SynchronizationContext.Current,owner),"Scene acceptance escaped owner context");
                Check(revision==session.SceneRevision,"Acceptance did not describe current committed scene");accepted.Add(revision);
            };
            session.BlobUnavailable+=id=>
            {
                Check(Environment.CurrentManagedThreadId==ownerThread && ReferenceEquals(SynchronizationContext.Current,owner),
                    "BlobUnavailable notification escaped the owner context");
                notifications.Add(id);
            };
            owner.Complete(session.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/rerun-xr"),"terminal-blob-test-token",timeout.Token));
            void Receive(string kind){var task=session.ReceiveAsync(timeout.Token);owner.Complete(task);Check(task.Result==kind,"Unexpected session reply "+task.Result);}
            Receive("hello");Receive("scene");Receive("scene");Receive("scene");Receive("error");
            Check(notifications.SequenceEqual(new ulong[]{MissingId}),"Obsolete missing blob did not notify its pending renderer");
            Check(session.Scene.Representations.Single().blob_ids.Single()==FollowingId,"Stale missing blob changed current scene");
            Receive("scene");
            Check(accepted.SequenceEqual(new long[]{1,2,3,4}),"Ordered scene acceptance omitted or duplicated a receipt");
            var rejected=false;
            try{owner.Complete(session.ReceiveAsync(timeout.Token));}
            catch(InvalidDataException error){rejected=error.Message.Contains("blob_unavailable");}
            Check(rejected,"A still-required missing blob was silently ignored");
            Check(notifications.SequenceEqual(new ulong[]{MissingId,MissingId}),"Required missing blob did not notify before failing");
            server.GetAwaiter().GetResult();
            Console.WriteLine("PASS: missing-blob notifications stay on owner, stale failures release dedup entries, repeated scenes do not duplicate requests");
        }
        finally{SynchronizationContext.SetSynchronizationContext(previous);listener.Stop();}
    }
    static async Task Fragment(WebSocket socket,byte[] bytes,WebSocketMessageType kind,CancellationToken cancellation)
    {
        for(var at=0;at<bytes.Length;at+=4096)
        {
            var length=Math.Min(4096,bytes.Length-at);
            await socket.SendAsync(new ArraySegment<byte>(bytes,at,length),kind,at+length==bytes.Length,cancellation);
            await Task.Delay(2,cancellation); // Force genuinely pending fragment reads.
        }
    }
    static async Task<byte[]> Read(WebSocket socket,CancellationToken cancellation)
    {
        using var body=new MemoryStream();var buffer=new byte[4096];WebSocketReceiveResult received;
        do {received=await socket.ReceiveAsync(buffer,cancellation);body.Write(buffer,0,received.Count);}while(!received.EndOfMessage);
        return body.ToArray();
    }
    static byte[] ImageFrame()
    {
        using var body=new MemoryStream();using var writer=new BinaryWriter(body);
        writer.Write(Encoding.ASCII.GetBytes("IMG "));writer.Write((ushort)1);writer.Write((ushort)0);writer.Write(44UL);writer.Write(7U);writer.Write(8U+256U*256U*4U);
        writer.Write((ushort)256);writer.Write((ushort)256);writer.Write((byte)4);writer.Write((byte)1);writer.Write((ushort)0);
        for(var i=0;i<256*256;i++){writer.Write((byte)i);writer.Write((byte)(i>>8));writer.Write((byte)31);writer.Write((byte)255);}
        return body.ToArray();
    }
}
