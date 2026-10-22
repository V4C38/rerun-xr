using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using RerunXR.Client;
static class SendReleaseChecks
{
    static void Check(bool value,string reason){if(!value)throw new Exception(reason);}
    sealed class Owner:SynchronizationContext {
        readonly ConcurrentQueue<(SendOrPostCallback,object?)> queue=new();
        public override void Post(SendOrPostCallback cb,object? state)=>queue.Enqueue((cb,state));
        public void Complete(Task task){var deadline=DateTime.UtcNow.AddSeconds(5);while(!task.IsCompleted){Check(DateTime.UtcNow<deadline,"Owner deadline");if(queue.TryDequeue(out var w))w.Item1(w.Item2);else Thread.Sleep(1);}task.GetAwaiter().GetResult();}
    }
    sealed class DelayedSocket:WebSocket {
        readonly WebSocket inner;public readonly TaskCompletionSource Gate=new(TaskCreationOptions.RunContinuationsAsynchronously);int sends;
        public DelayedSocket(WebSocket socket){inner=socket;}
        public override async Task SendAsync(ArraySegment<byte> data,WebSocketMessageType kind,bool end,CancellationToken ct){await inner.SendAsync(data,kind,end,ct).ConfigureAwait(false);if(Interlocked.Increment(ref sends)==1)await Gate.Task.ConfigureAwait(false);}
        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> data,CancellationToken ct)=>inner.ReceiveAsync(data,ct);
        public override Task CloseAsync(WebSocketCloseStatus status,string? reason,CancellationToken ct)=>inner.CloseAsync(status,reason,ct);
        public override Task CloseOutputAsync(WebSocketCloseStatus status,string? reason,CancellationToken ct)=>inner.CloseOutputAsync(status,reason,ct);
        public override WebSocketCloseStatus? CloseStatus=>inner.CloseStatus;public override string? CloseStatusDescription=>inner.CloseStatusDescription;public override string? SubProtocol=>inner.SubProtocol;public override WebSocketState State=>inner.State;public override void Abort()=>inner.Abort();public override void Dispose()=>inner.Dispose();
    }
    public static void Run(){
        using var reserve=new TcpListener(IPAddress.Loopback,0);reserve.Start();var port=((IPEndPoint)reserve.LocalEndpoint).Port;reserve.Stop();
        using var listener=new HttpListener();listener.Prefixes.Add($"http://127.0.0.1:{port}/");listener.Start();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var gotFirst=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var gotSecond=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server=Task.Run(async()=>{using var ws=(await(await listener.GetContextAsync()).AcceptWebSocketAsync(null)).WebSocket;var data=new byte[16384];await ws.ReceiveAsync(data,deadline.Token); // original hello
            var first=await ws.ReceiveAsync(data,deadline.Token);Check(Encoding.UTF8.GetString(data,0,first.Count).Contains("first"),"Original first bytes changed");gotFirst.TrySetResult();
            var second=await ws.ReceiveAsync(data,deadline.Token);Check(Encoding.UTF8.GetString(data,0,second.Count).Contains("second"),"Original second bytes changed");gotSecond.TrySetResult();});
        var old=SynchronizationContext.Current;var owner=new Owner();SynchronizationContext.SetSynchronizationContext(owner);
        try {using var session=new RerunXRSession();owner.Complete(session.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/"),"memory-only-test-token",deadline.Token));
            var field=typeof(RerunXRSession).GetField("socket",BindingFlags.Instance|BindingFlags.NonPublic)!;var socket=new DelayedSocket((WebSocket)field.GetValue(session)!);field.SetValue(session,socket);
            var ownerThread=Environment.CurrentManagedThreadId;bool resumedOnOwner=false;
            async Task Caller(){await session.SendAsync(new{type="navigation_pose_request",label="first"},deadline.Token);Check(Environment.CurrentManagedThreadId==ownerThread,"Caller resumed off owner");resumedOnOwner=true;}
            var first=Caller();Check(gotFirst.Task.Wait(TimeSpan.FromSeconds(2)),"Real socket first frame not delivered");socket.Gate.TrySetResult();Thread.Sleep(100); // no owner pumping
            var second=session.SendAsync(new{type="navigation_pose_request",label="second"},deadline.Token);
            Check(gotSecond.Task.Wait(TimeSpan.FromSeconds(1)),"Transport completion held sender semaphore until owner pump");
            Check(!resumedOnOwner,"Caller published outside owner context");owner.Complete(first);owner.Complete(second);Check(resumedOnOwner,"Caller owner continuation missing");server.GetAwaiter().GetResult();
        }finally{SynchronizationContext.SetSynchronizationContext(old);listener.Stop();}
        Console.WriteLine("PASS actual WS semaphore releases on transport completion without owner pumping; caller stays owner-context");
    }
}
