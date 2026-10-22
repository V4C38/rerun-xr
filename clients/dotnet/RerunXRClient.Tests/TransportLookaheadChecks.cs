using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using System.Threading.Channels;
using RerunXR.Client;
static class TransportLookaheadChecks
{
    static void Check(bool value,string reason){if(!value)throw new Exception(reason);}
    sealed class Owner:SynchronizationContext {
        readonly ConcurrentQueue<(SendOrPostCallback,object?)> work=new();
        public override void Post(SendOrPostCallback cb,object? state)=>work.Enqueue((cb,state));
        public void Complete(Task task){var end=DateTime.UtcNow.AddSeconds(3);while(!task.IsCompleted){Check(DateTime.UtcNow<end,"Lookahead owner deadline");if(work.TryDequeue(out var w))w.Item1(w.Item2);else Thread.Sleep(1);}task.GetAwaiter().GetResult();}
    }
    sealed class Counter:WebSocket {
        readonly WebSocket inner;public int Reads;public Counter(WebSocket socket){inner=socket;}
        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> data,CancellationToken ct){Interlocked.Increment(ref Reads);return inner.ReceiveAsync(data,ct);}
        public override Task SendAsync(ArraySegment<byte> data,WebSocketMessageType kind,bool end,CancellationToken ct)=>inner.SendAsync(data,kind,end,ct);
        public override Task CloseAsync(WebSocketCloseStatus status,string? reason,CancellationToken ct)=>inner.CloseAsync(status,reason,ct);
        public override Task CloseOutputAsync(WebSocketCloseStatus status,string? reason,CancellationToken ct)=>inner.CloseOutputAsync(status,reason,ct);
        public override WebSocketCloseStatus? CloseStatus=>inner.CloseStatus;public override string? CloseStatusDescription=>inner.CloseStatusDescription;public override string? SubProtocol=>inner.SubProtocol;public override WebSocketState State=>inner.State;public override void Abort()=>inner.Abort();public override void Dispose()=>inner.Dispose();
    }
    static Task? Future(RerunXRSession session)=>(Task?)typeof(RerunXRSession).GetField("transportLookahead",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(session);
    static void Wait(Func<bool> condition){Check(SpinWait.SpinUntil(condition,TimeSpan.FromSeconds(2)),"Lookahead transport deadline");}
    public static void Run(){Loopback(0);Loopback(1);Loopback(2);Console.WriteLine("PASS actual WS hello gate, exactly one logical successor, 1MiB binary no-prefetch, cancel/fault/disposal, burst8 owner yield and atomic source publication");}
    static void Loopback(int mode){
        using var reservation=new TcpListener(IPAddress.Loopback,0);reservation.Start();var port=((IPEndPoint)reservation.LocalEndpoint).Port;reservation.Stop();
        using var listener=new HttpListener();listener.Prefixes.Add($"http://127.0.0.1:{port}/");listener.Start();using var lifetime=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var frames=Channel.CreateBounded<(byte[],WebSocketMessageType)>(1);var server=Task.Run(async()=>{using var ws=(await(await listener.GetContextAsync()).AcceptWebSocketAsync(null)).WebSocket;var buffer=new byte[16384];await ws.ReceiveAsync(buffer,lifetime.Token);
            await ws.SendAsync(Encoding.UTF8.GetBytes("{\"type\":\"hello\",\"minor\":1,\"extensions\":[],\"time_sync\":{\"ts_client\":0,\"ts_server\":0}}\n"),WebSocketMessageType.Text,true,lifetime.Token);
            await foreach(var item in frames.Reader.ReadAllAsync(lifetime.Token))await ws.SendAsync(item.Item1,item.Item2,true,lifetime.Token);
            if(mode==2)await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure,"bounded-test-upstream-closed",lifetime.Token);
        });
        var old=SynchronizationContext.Current;var owner=new Owner();SynchronizationContext.SetSynchronizationContext(owner);
        try {using var session=new RerunXRSession();owner.Complete(session.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/"),"lookahead-memory-only-token",lifetime.Token));
            var socket=typeof(RerunXRSession).GetField("socket",BindingFlags.Instance|BindingFlags.NonPublic)!;var counter=new Counter((WebSocket)socket.GetValue(session)!);socket.SetValue(session,counter);
            owner.Complete(session.ReceiveAsync(lifetime.Token));Check(session.Hello!=null&&Future(session)==null&&counter.Reads==1,"Read-ahead started before owner published hello");
            byte[] Time(int t)=>Encoding.UTF8.GetBytes($"{{\"type\":\"time\",\"timeline\":\"frame\",\"t\":{t},\"mode\":\"playing\",\"speed\":1}}\n");
            frames.Writer.TryWrite((Time(1),WebSocketMessageType.Text));owner.Complete(session.ReceiveAsync(lifetime.Token));Wait(()=>counter.Reads==3);var future=Future(session)!;
            frames.Writer.TryWrite((Time(2),WebSocketMessageType.Text));Wait(()=>future.IsCompleted);Thread.Sleep(30);Check(counter.Reads==3,"Prefetch recursively read more than one logical successor");Check(session.Timeline.Current.t==1,"Unconsumed future published source state");
            owner.Complete(session.ReceiveAsync(lifetime.Token));Wait(()=>counter.Reads==4);future=Future(session)!;
            int yielded=0;
            for(int time=3;time<=12;time++){
                Check(frames.Writer.TryWrite((Time(time),WebSocketMessageType.Text)),"Bounded source control writer unexpectedly full");Wait(()=>future.IsCompleted);
                var burst=(int)typeof(RerunXRSession).GetField("completedReceiveBurst",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(session)!;
                var receive=session.ReceiveAsync(lifetime.Token);
                if(burst==7){Check(!receive.IsCompleted&&session.Timeline.Current.t==time-1,"Eight-control burst did not yield before source publication");yielded++;}
                owner.Complete(receive);Check(session.Timeline.Current.t==time,"Control publication skipped original time");future=Future(session)!;
            }
            Check(yielded>=1,"Bounded ready-control burst never yielded");
            if(mode==1){session.Dispose();Wait(()=>future.IsCompleted);Check(session.SceneRevision==0,"Canceled transport published source scene");}
            else if(mode==2){frames.Writer.TryComplete();Wait(()=>future.IsCompleted);Check(future.IsFaulted,"Closed upstream did not fault the pending read");bool surfaced=false;try{owner.Complete(session.ReceiveAsync(lifetime.Token));}catch(Exception error)when(error is System.IO.IOException||error is WebSocketException){surfaced=true;}Check(surfaced,"Prefetched transport failure was swallowed");}
            else {Check(frames.Writer.TryWrite((new byte[1024*1024],WebSocketMessageType.Binary)),"Bounded binary writer full");Wait(()=>future.IsCompleted);var reads=counter.Reads;bool rejected=false;try{owner.Complete(session.ReceiveAsync(lifetime.Token));}catch(InvalidDataException){rejected=true;}Check(rejected,"Malformed typed resource accepted");Thread.Sleep(30);Check(Future(session)==null&&counter.Reads==reads,"Large binary resource prefetched a successor");}
        }finally{SynchronizationContext.SetSynchronizationContext(old);lifetime.Cancel();frames.Writer.TryComplete();try{server.GetAwaiter().GetResult();}catch(OperationCanceledException)when(lifetime.IsCancellationRequested){}finally{listener.Stop();}}
    }
}
