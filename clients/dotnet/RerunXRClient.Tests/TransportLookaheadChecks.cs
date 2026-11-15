using System.Buffers.Binary;
using System.Collections;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using System.Threading.Channels;
using RerunXR.Client;

// Actual sockets exercise bounded read-ahead while the Unity-like owner is paused.
static class TransportLookaheadChecks
{
    static void Check(bool ok,string why){if(!ok)throw new Exception(why);}
    const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    public static T Field<T>(RerunXRSession session,string name)=>(T)typeof(RerunXRSession).GetField(name,Private)!.GetValue(session)!;
    public static (int Frames,long Bytes) Pending(RerunXRSession session){lock(Field<object>(session,"transportLookaheadGate"))return(Field<ICollection>(session,"readyTransportFrames").Count+Field<int>(session,"borrowedTransportFrames"),Field<long>(session,"queuedTransportBytes")+Field<long>(session,"borrowedTransportBytes"));}
    public static void Wait(Func<bool> condition)=>Check(SpinWait.SpinUntil(condition,TimeSpan.FromSeconds(5)),"Bounded pump transport deadline");
    sealed class Owner:SynchronizationContext{
        readonly ConcurrentQueue<(SendOrPostCallback,object?)> work=new();
        public override void Post(SendOrPostCallback cb,object? state)=>work.Enqueue((cb,state));
        public void Frame(){int count=work.Count;for(int i=0;i<count;i++)if(work.TryDequeue(out var item))item.Item1(item.Item2);}
        public void Complete(Task task){var until=DateTime.UtcNow.AddSeconds(5);while(!task.IsCompleted){Check(DateTime.UtcNow<until,"Pump owner deadline");if(work.TryDequeue(out var item))item.Item1(item.Item2);else Thread.Sleep(1);}task.GetAwaiter().GetResult();}
    }
    sealed class Socket:WebSocket{
        readonly WebSocket inner;public int Reads,Sends;public TaskCompletionSource? SendGate;
        public Socket(WebSocket value){inner=value;}
        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> data,CancellationToken ct){Interlocked.Increment(ref Reads);return inner.ReceiveAsync(data,ct);}
        public override async Task SendAsync(ArraySegment<byte> data,WebSocketMessageType kind,bool end,CancellationToken ct){Interlocked.Increment(ref Sends);var gate=SendGate;if(gate!=null)await gate.Task.WaitAsync(ct).ConfigureAwait(false);await inner.SendAsync(data,kind,end,ct).ConfigureAwait(false);}
        public override Task CloseAsync(WebSocketCloseStatus status,string? reason,CancellationToken ct)=>inner.CloseAsync(status,reason,ct);
        public override Task CloseOutputAsync(WebSocketCloseStatus status,string? reason,CancellationToken ct)=>inner.CloseOutputAsync(status,reason,ct);
        public override WebSocketCloseStatus? CloseStatus=>inner.CloseStatus;public override string? CloseStatusDescription=>inner.CloseStatusDescription;public override string? SubProtocol=>inner.SubProtocol;public override WebSocketState State=>inner.State;public override void Abort()=>inner.Abort();public override void Dispose()=>inner.Dispose();
    }
    sealed class Host:IDisposable{
        readonly HttpListener listener=new();readonly CancellationTokenSource lifetime=new(TimeSpan.FromSeconds(20));readonly Task task;
        readonly Channel<(byte[],WebSocketMessageType)> frames=Channel.CreateBounded<(byte[],WebSocketMessageType)>(64);public readonly Uri Url;
        public Host(){using var reserve=new TcpListener(IPAddress.Loopback,0);reserve.Start();var port=((IPEndPoint)reserve.LocalEndpoint).Port;reserve.Stop();Url=new Uri($"ws://127.0.0.1:{port}/rerun-xr");listener.Prefixes.Add($"http://127.0.0.1:{port}/");listener.Start();task=Task.Run(async()=>{using var ws=(await(await listener.GetContextAsync()).AcceptWebSocketAsync(null)).WebSocket;await ws.ReceiveAsync(new byte[16384],lifetime.Token);await ws.SendAsync(Text("{\"type\":\"hello\",\"minor\":1,\"extensions\":[],\"time_sync\":{\"ts_client\":0,\"ts_server\":0}}"),WebSocketMessageType.Text,true,lifetime.Token);await foreach(var item in frames.Reader.ReadAllAsync(lifetime.Token))await ws.SendAsync(item.Item1,item.Item2,true,lifetime.Token);await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure,"test complete",lifetime.Token);});}
        public void Send(byte[] data,bool binary=false)=>Check(frames.Writer.TryWrite((data,binary?WebSocketMessageType.Binary:WebSocketMessageType.Text)),"Test source exceeded bounded queue");
        public void Close()=>frames.Writer.TryComplete();
        public void Dispose(){lifetime.Cancel();frames.Writer.TryComplete();try{task.GetAwaiter().GetResult();}catch(OperationCanceledException)when(lifetime.IsCancellationRequested){}finally{listener.Close();lifetime.Dispose();}}
    }
    static byte[] Text(string json)=>Encoding.UTF8.GetBytes(json+"\n");
    static byte[] Time(int t,int padding=0)=>Text($"{{\"type\":\"time\",\"timeline\":\"frame\",\"t\":{t},\"mode\":\"playing\",\"speed\":1,\"padding\":\"{new string('x',padding)}\"}}");
    static void WithSession(Action<Host,RerunXRSession,Owner,Socket> run){using var host=new Host();var previous=SynchronizationContext.Current;var owner=new Owner();SynchronizationContext.SetSynchronizationContext(owner);try{using var session=new RerunXRSession();owner.Complete(session.ConnectAsync(host.Url,"memory-only-pump-test-token",CancellationToken.None));var socket=new Socket(TransportTestAccess.Get(session));TransportTestAccess.Set(session,socket);owner.Complete(session.ReceiveAsync(CancellationToken.None));Check(Field<Task?>(session,"transportPump")==null&&socket.Reads==1,"Pump crossed owner hello negotiation barrier");run(host,session,owner,socket);}finally{SynchronizationContext.SetSynchronizationContext(previous);}}
    public static void Run(){BoundedFrames();PacedControls();BoundedBytes();LargeBarrier();Fault();ResourceWrite();Console.WriteLine("PASS actual WS bounded32/1MiB pump, hello/large-frame barriers, FIFO owner-only publication, bounded yield, disposal/fault and nonblocking single-flight resource requests");}
    static void BoundedFrames()=>WithSession((host,session,owner,socket)=>{
        for(int t=1;t<=48;t++)host.Send(Time(t));var first=session.ReceiveAsync(CancellationToken.None);Wait(()=>Pending(session).Frames==32);Thread.Sleep(30);Check(Pending(session).Frames==32&&socket.Reads==33,"Paused owner did not bound total ready+borrowed frames to32");Check(session.Timeline.Current.t!=20,"Background pump published timeline state");owner.Complete(first);
        for(int t=2;t<=48;t++){owner.Complete(session.ReceiveAsync(CancellationToken.None));Check(session.Timeline.Current.t==t,"FIFO timeline publication changed order");Check(Pending(session).Frames<=32&&Pending(session).Bytes<=1024*1024,"Pump admission exceeded bounds");}
        session.Dispose();Wait(()=>Field<Task>(session,"transportPump").IsCompleted);Check(Pending(session)==(0,0L),"Dispose retained queued capacity");
    });
    static void PacedControls()=>WithSession((host,session,owner,socket)=>{
        const int Batches=30,Batch=24;int sent=0,received=0;var ownerThread=Environment.CurrentManagedThreadId;
        var producer=Task.Run(async()=>{for(int b=0;b<Batches;b++){for(int n=0;n<Batch;n++){host.Send(Time(b*Batch+n+1));Interlocked.Increment(ref sent);}await Task.Delay(100);}});
        async Task Drain(){while(received<Batches*Batch){await session.ReceiveAsync(CancellationToken.None);Check(Environment.CurrentManagedThreadId==ownerThread,"Paced controls published outside owner");received++;Check(session.Timeline.Current.t==received,"Paced controls lost FIFO state");}}
        var drain=Drain();var until=DateTime.UtcNow.AddSeconds(5);
        while(!drain.IsCompleted){Check(DateTime.UtcNow<until,$"Low-frame-rate owner accumulated live backlog: {received}/{sent}");Thread.Sleep(83);owner.Frame();}
        drain.GetAwaiter().GetResult();producer.GetAwaiter().GetResult();Check(received==Batches*Batch,"Paced live controls were dropped");
        Console.WriteLine("PASS actual WS720 controls at240Hz with12Hz owner; FIFO publication drains within5seconds without growing backlog");
    });
    static void BoundedBytes()=>WithSession((host,session,owner,socket)=>{
        for(int t=1;t<=6;t++)host.Send(Time(t,300*1024));var first=session.ReceiveAsync(CancellationToken.None);Wait(()=>Pending(session).Frames==3);Thread.Sleep(30);var held=Pending(session);Check(held.Bytes<=1024*1024&&Field<long>(session,"transportSerial")<=5,"Paused owner exceeded byte budget plus one bounded in-flight frame");owner.Complete(first);for(int t=2;t<=6;t++){owner.Complete(session.ReceiveAsync(CancellationToken.None));Check(session.Timeline.Current.t==t,"Byte-limited queue lost source data");}
    });
    static void LargeBarrier()=>WithSession((host,session,owner,socket)=>{
        var binary=new byte[2*1024*1024];Encoding.ASCII.GetBytes("IMG ").CopyTo(binary,0);BinaryPrimitives.WriteUInt16LittleEndian(binary.AsSpan(4),1);BinaryPrimitives.WriteUInt64LittleEndian(binary.AsSpan(8),44);BinaryPrimitives.WriteUInt32LittleEndian(binary.AsSpan(20),(uint)binary.Length-24);host.Send(binary,true);host.Send(Time(2));var first=session.ReceiveAsync(CancellationToken.None);Wait(()=>Field<object?>(session,"transportBarrier")!=null);Thread.Sleep(30);Check(Pending(session).Frames==1&&Pending(session).Bytes==2*1024*1024,"Large frame was not admitted exclusively");Check(Field<long>(session,"transportSerial")==2,"Large frame read successor before owner consumption");bool rejected=false;try{owner.Complete(first);}catch(InvalidDataException){rejected=true;}Check(rejected,"Malformed binary was accepted");owner.Complete(session.ReceiveAsync(CancellationToken.None));Check(session.Timeline.Current.t==2,"Large frame owner release failed to resume pump");
    });
    static void Fault()=>WithSession((host,session,owner,socket)=>{
        host.Close();bool surfaced=false;try{owner.Complete(session.ReceiveAsync(CancellationToken.None));}catch(Exception e)when(e is IOException||e is WebSocketException){surfaced=true;}Check(surfaced,"Pump swallowed upstream closure");
    });
    static void ResourceWrite()=>WithSession((host,session,owner,socket)=>{
        socket.SendGate=new(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Send(Text("{\"type\":\"scene\",\"entities\":[{\"entity_idx\":7,\"kind\":\"image\",\"blob_ids\":[44],\"params\":{\"resolution\":[1,1],\"opacity\":1,\"filter\":1}}]}"));owner.Complete(session.ReceiveAsync(CancellationToken.None));Check(socket.Sends==1,"Missing resource did not start request");
        for(int t=1;t<=4;t++){host.Send(Text($"{{\"type\":\"scene\",\"entities\":[{{\"entity_idx\":7,\"kind\":\"image\",\"blob_ids\":[{44+t}],\"params\":{{\"resolution\":[1,1],\"opacity\":1,\"filter\":1}}}}]}}"));owner.Complete(session.ReceiveAsync(CancellationToken.None));}
        host.Send(Time(42));owner.Complete(session.ReceiveAsync(CancellationToken.None));Check(session.Timeline.Current.t==42&&socket.Sends==1,"Blocked resource write blocked receiving controls or created concurrent sends");Check(Field<HashSet<ulong>>(session,"queuedResourceRequests").Count<=256,"Pending resource batch is unbounded");socket.SendGate.TrySetResult();Wait(()=>Field<Task>(session,"resourceRequestSend").IsCompleted);owner.Complete(session.FlushVideoAcksAsync(CancellationToken.None));Wait(()=>socket.Sends==2);Check(Field<HashSet<ulong>>(session,"queuedResourceRequests").Count==0,"Coalesced request batch did not retire");
    });
}
