using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using RerunXR.Client;
static class ReceiveOwnerHopChecks
{
    static void Check(bool value,string reason){if(!value)throw new Exception(reason);}
    sealed class Owner:SynchronizationContext {
        readonly ConcurrentQueue<(SendOrPostCallback,object?)> queue=new();
        public bool Pending=>!queue.IsEmpty;
        public override void Post(SendOrPostCallback cb,object? state)=>queue.Enqueue((cb,state));
        public void Frame(){int count=queue.Count;for(int i=0;i<count;i++)if(queue.TryDequeue(out var w))w.Item1(w.Item2);}
        public void Complete(Task task){var deadline=DateTime.UtcNow.AddSeconds(5);while(!task.IsCompleted){Check(DateTime.UtcNow<deadline,"Owner startup deadline");Frame();Thread.Sleep(1);}task.GetAwaiter().GetResult();}
    }
    sealed class DelayedReceive:WebSocket {
        readonly WebSocket inner;public DelayedReceive(WebSocket socket){inner=socket;}
        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> data,CancellationToken ct){var result=await inner.ReceiveAsync(data,ct).ConfigureAwait(false);await Task.Delay(1,ct).ConfigureAwait(false);return result;}
        public override Task SendAsync(ArraySegment<byte> data,WebSocketMessageType kind,bool end,CancellationToken ct)=>inner.SendAsync(data,kind,end,ct);
        public override Task CloseAsync(WebSocketCloseStatus status,string? reason,CancellationToken ct)=>inner.CloseAsync(status,reason,ct);
        public override Task CloseOutputAsync(WebSocketCloseStatus status,string? reason,CancellationToken ct)=>inner.CloseOutputAsync(status,reason,ct);
        public override WebSocketCloseStatus? CloseStatus=>inner.CloseStatus;public override string? CloseStatusDescription=>inner.CloseStatusDescription;public override string? SubProtocol=>inner.SubProtocol;public override WebSocketState State=>inner.State;public override void Abort()=>inner.Abort();public override void Dispose()=>inner.Dispose();
    }
    public static void Run(){
        const int Frames=120;
        using var reserve=new TcpListener(IPAddress.Loopback,0);reserve.Start();var port=((IPEndPoint)reserve.LocalEndpoint).Port;reserve.Stop();
        using var listener=new HttpListener();listener.Prefixes.Add($"http://127.0.0.1:{port}/");listener.Start();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));var begin=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var finished=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server=Task.Run(async()=>{using var ws=(await(await listener.GetContextAsync()).AcceptWebSocketAsync(null)).WebSocket;var data=new byte[16384];await ws.ReceiveAsync(data,deadline.Token);
            await ws.SendAsync(Encoding.UTF8.GetBytes("{\"type\":\"hello\",\"minor\":1,\"extensions\":[],\"time_sync\":{\"ts_client\":0,\"ts_server\":0}}\n"),WebSocketMessageType.Text,true,deadline.Token);
            await begin.Task;
            for(int i=0;i<Frames;i++){await ws.SendAsync(Encoding.UTF8.GetBytes($"{{\"type\":\"time\",\"timeline\":\"frame\",\"t\":{i},\"mode\":\"playing\",\"speed\":1}}\n"),WebSocketMessageType.Text,true,deadline.Token);}
            await finished.Task.WaitAsync(deadline.Token);
        });
        var old=SynchronizationContext.Current;var owner=new Owner();SynchronizationContext.SetSynchronizationContext(owner);
        try {using var session=new RerunXRSession();owner.Complete(session.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/rerun-xr"),"memory-only-owner-hop-token",deadline.Token));owner.Complete(session.ReceiveAsync(deadline.Token));
            TransportTestAccess.Set(session,new DelayedReceive(TransportTestAccess.Get(session)));
            var ownerThread=Environment.CurrentManagedThreadId;int received=0;
            async Task Drain(){while(received<Frames){var type=await session.ReceiveAsync(deadline.Token);Check(Environment.CurrentManagedThreadId==ownerThread,"Session publication escaped owner");Check(type=="time","Unexpected source control");received++;}}
            var drain=Drain();begin.TrySetResult();Thread.Sleep(100); // raw socket work must finish without any owner callback
            var transport=(Task?)typeof(RerunXRSession).GetField("resourceTransportRead",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(session);
            Check(transport?.IsCompleted==true,"Complete raw transport frame still requires an owner-context post");
            Check(received==0&&session.SceneRevision==0,"Source publication escaped unpumped owner");
            // Measure owner hops rather than scheduler throughput. A hosted runner's
            // timer granularity must not turn a transport correctness test into a benchmark.
            while(received<Frames){
                int before=received;
                var until=DateTime.UtcNow.AddSeconds(5);
                while(true){
                    var read=(Task?)typeof(RerunXRSession).GetField("resourceTransportRead",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(session);
                    if(read?.IsCompleted==true&&owner.Pending)break;
                    Check(DateTime.UtcNow<until,"Raw receive required owner pumping");Thread.Sleep(1);
                }
                owner.Frame();
                Check(received>before,$"Completed transport frame required extra owner hops: {received}/{Frames}");
            }
            drain.GetAwaiter().GetResult();finished.TrySetResult();
            Check(session.SceneRevision==0,"Transport mutated source scene outside typed publication");
            Console.WriteLine($"PASS actual WS {received}/{Frames} controls with one snapshot owner frame per completed transport receive; publication remains owner-only with bounded transport read-ahead");
        }finally{SynchronizationContext.SetSynchronizationContext(old);deadline.Cancel();try{server.GetAwaiter().GetResult();}catch(OperationCanceledException)when(deadline.IsCancellationRequested){}finally{listener.Stop();}}
    }
}
