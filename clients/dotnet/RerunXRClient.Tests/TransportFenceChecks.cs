using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using System.Threading.Channels;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
static class TransportFenceChecks
{
    static void Check(bool ok,string why){if(!ok)throw new Exception(why);}
    const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    sealed class Owner:SynchronizationContext {
        readonly ConcurrentQueue<(SendOrPostCallback,object?)> work=new();
        public override void Post(SendOrPostCallback cb,object? state)=>work.Enqueue((cb,state));
        public void Complete(Task task){var end=DateTime.UtcNow.AddSeconds(3);while(!task.IsCompleted){Check(DateTime.UtcNow<end,"Fence owner deadline");if(work.TryDequeue(out var w))w.Item1(w.Item2);else Thread.Sleep(1);}task.GetAwaiter().GetResult();}
    }
    sealed class AsyncReadSocket:WebSocket {
        readonly WebSocket inner;public TaskCompletionSource? Gate;public AsyncReadSocket(WebSocket value){inner=value;}
        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> data,CancellationToken ct){var result=await inner.ReceiveAsync(data,ct).ConfigureAwait(false);var gate=Interlocked.Exchange(ref Gate,null);if(gate!=null)await gate.Task.ConfigureAwait(false);else await Task.Delay(1,ct).ConfigureAwait(false);return result;}
        public override Task SendAsync(ArraySegment<byte> data,WebSocketMessageType kind,bool end,CancellationToken ct)=>inner.SendAsync(data,kind,end,ct);
        public override Task CloseAsync(WebSocketCloseStatus status,string? reason,CancellationToken ct)=>inner.CloseAsync(status,reason,ct);
        public override Task CloseOutputAsync(WebSocketCloseStatus status,string? reason,CancellationToken ct)=>inner.CloseOutputAsync(status,reason,ct);
        public override WebSocketCloseStatus? CloseStatus=>inner.CloseStatus;public override string? CloseStatusDescription=>inner.CloseStatusDescription;public override string? SubProtocol=>inner.SubProtocol;public override WebSocketState State=>inner.State;public override void Abort()=>inner.Abort();public override void Dispose()=>inner.Dispose();
    }
    static Task BeginHeldReceive(RerunXRSession session){var socket=(AsyncReadSocket)TransportTestAccess.Get(session);var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);socket.Gate=gate;var read=session.ReceiveAsync(CancellationToken.None);gate.TrySetResult();return read;}
    static Task? FieldTask(RerunXRSession session,string name)=>(Task?)typeof(RerunXRSession).GetField(name,Private)!.GetValue(session);
    static void Wait(Func<bool> test)=>Check(SpinWait.SpinUntil(test,TimeSpan.FromSeconds(2)),"Fence transport deadline");
    static byte[] Json(object value)=>Encoding.UTF8.GetBytes(Newtonsoft.Json.JsonConvert.SerializeObject(value)+"\n");
    static byte[] Time(int t)=>Json(new{type="time",timeline="frame",t,mode="playing",speed=1});
    static byte[] Segment(ulong id,byte[] payload,int total=0){var frame=new byte[32+payload.Length];Encoding.ASCII.GetBytes("NSEG").CopyTo(frame,0);BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(4),1);BinaryPrimitives.WriteUInt64LittleEndian(frame.AsSpan(8),id);BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(16),1);BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(20),(uint)(frame.Length-24));BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(24),(uint)(total==0?payload.Length:total));payload.CopyTo(frame,32);return frame;}
    sealed class Host:IDisposable {
        readonly HttpListener listener=new();readonly CancellationTokenSource lifetime=new(TimeSpan.FromSeconds(15));readonly Task task;
        readonly Channel<(byte[],WebSocketMessageType)> frames=Channel.CreateBounded<(byte[],WebSocketMessageType)>(8);
        public readonly Uri Url;
        public Host(){using var reserve=new TcpListener(IPAddress.Loopback,0);reserve.Start();var port=((IPEndPoint)reserve.LocalEndpoint).Port;reserve.Stop();Url=new Uri($"ws://127.0.0.1:{port}/rerun-xr");listener.Prefixes.Add($"http://127.0.0.1:{port}/");listener.Start();
            task=Task.Run(async()=>{using var ws=(await(await listener.GetContextAsync()).AcceptWebSocketAsync(null)).WebSocket;var input=new byte[16384];await ws.ReceiveAsync(input,lifetime.Token);await ws.SendAsync(Json(new{type="hello",minor=1,extensions=new[]{"network_budget","zstd"},time_sync=new{ts_client=0,ts_server=0}}),WebSocketMessageType.Text,true,lifetime.Token);await foreach(var item in frames.Reader.ReadAllAsync(lifetime.Token))await ws.SendAsync(item.Item1,item.Item2,true,lifetime.Token);});}
        public void Send(byte[] value,bool binary=false)=>Check(frames.Writer.TryWrite((value,binary?WebSocketMessageType.Binary:WebSocketMessageType.Text)),"Bounded test source queue full");
        public void Dispose(){lifetime.Cancel();frames.Writer.TryComplete();try{task.GetAwaiter().GetResult();}catch(OperationCanceledException)when(lifetime.IsCancellationRequested){}finally{listener.Stop();listener.Close();lifetime.Dispose();}}
    }
    static void WithSession(Action<Host,RerunXRSession,Owner> run){using var host=new Host();var old=SynchronizationContext.Current;var owner=new Owner();Set(owner);try{using var session=new RerunXRSession();owner.Complete(session.ConnectAsync(host.Url,"bounded-memory-only-fence-test-token",CancellationToken.None));owner.Complete(session.ReceiveAsync(CancellationToken.None));TransportTestAccess.Set(session,new AsyncReadSocket(TransportTestAccess.Get(session)));run(host,session,owner);}finally{Set(old);}}
    static void Set(SynchronizationContext? context)=>SynchronizationContext.SetSynchronizationContext(context);
    public static void Run(){PartialCancel();UnknownFutureCancel();DisposeBurst();DisposeDecode();Console.WriteLine("PASS actual WS partial A/cancel A/replacement B; unknown future cancellation rejection; disposed bounded-yield/zstd decode publish nothing and pending reads retire");}
    static void PartialCancel()=>WithSession((host,session,owner)=>{
        host.Send(Segment(1,new byte[NetworkSegments.ChunkBytes],NetworkSegments.ChunkBytes+1),true);host.Send(Json(new{type="network_cancel",transfer_id=1,started=true}));host.Send(Segment(2,Time(2)),true);
        var read=BeginHeldReceive(session);Wait(()=>FieldTask(session,"resourceTransportRead")?.IsCompleted==true);Thread.Sleep(30);
        Check(TransportLookaheadChecks.Field<object?>(session,"transportBarrier")!=null,"Cancellation with partial transfer started replacement before owner cleared A");owner.Complete(read);owner.Complete(session.ReceiveAsync(CancellationToken.None));Check(session.Timeline.Current.t==2,"Replacement B lost original source time");
    });
    static void UnknownFutureCancel()=>WithSession((host,session,owner)=>{
        host.Send(Json(new{type="network_cancel",transfer_id=10,started=true}));host.Send(Segment(10,Time(3)),true);
        var read=BeginHeldReceive(session);Wait(()=>FieldTask(session,"resourceTransportRead")?.IsCompleted==true);Wait(()=>TransportLookaheadChecks.Pending(session).Frames>=2);
        bool rejected=false;try{owner.Complete(read);}catch(InvalidDataException){rejected=true;}Check(rejected,"Future-prefetched transfer made an unknown cancellation valid");Check(session.SceneRevision==0&&session.Timeline.Current.t!=3,"Rejected cancellation published future source");
    });
    static void DisposeBurst()=>WithSession((host,session,owner)=>{
        host.Send(Time(1));owner.Complete(session.ReceiveAsync(CancellationToken.None));
        for(int t=2;t<45;t++){
            host.Send(Time(t));Wait(()=>TransportLookaheadChecks.Pending(session).Frames>0);
            int burst=(int)typeof(RerunXRSession).GetField("completedReceiveBurst",Private)!.GetValue(session)!;
            var read=session.ReceiveAsync(CancellationToken.None);
            if(burst==31){Check(!read.IsCompleted,"Thirty-second ready frame did not yield");var previous=session.Timeline.Current.t;session.Dispose();bool rejected=false;try{owner.Complete(read);}catch(ObjectDisposedException){rejected=true;}Check(rejected&&session.Timeline.Current.t==previous&&session.SceneRevision==0,"Disposed yield published a new source epoch");Check(FieldTask(session,"resourceTransportRead")==null&&TransportLookaheadChecks.Pending(session).Frames==0,"Dispose retained pending read handles");return;}
            owner.Complete(read);
        }
        throw new Exception("Dispose test never reached thirty-second ready-control yield");
    });
    static void DisposeDecode()=>WithSession((host,session,owner)=>{
        var fixture=JObject.Parse(File.ReadAllText("tests/fixtures/zstd/transport.json"));var valid=fixture["valid"]![1]!;var raw=Convert.FromHexString((string)valid["canonical_hex"]!);var compressed=Convert.FromHexString((string)valid["wire_hex"]!);ulong id=BinaryHeader.Read(raw).BlobId;
        host.Send(Json(new{type="scene",entities=new[]{new{entity_idx=73,kind="points",blob_ids=new[]{id}}}}));owner.Complete(session.ReceiveAsync(CancellationToken.None));
        var future=FieldTask(session,"transportPump")!;
        var workers=(SemaphoreSlim)typeof(BinaryFrameCompression).GetField("Workers",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!;Check(workers.Wait(1000)&&workers.Wait(1000),"Codec workers not idle before isolated scheduling test");
        Task read;
        try{
            host.Send(compressed,true);Wait(()=>BinaryFrameCompression.StagingBytes>0);
            Check(!future.IsCompleted,"Bounded transport did not await immutable decode");
            read=session.ReceiveAsync(CancellationToken.None);Check(!read.IsCompleted,"Owner published a resource before decode completed");session.Dispose();
        }finally{workers.Release(2);}
        bool rejected=false;try{owner.Complete(read);}catch(ObjectDisposedException){rejected=true;}catch(OperationCanceledException){rejected=true;}
        Check(rejected&&session.Blobs.Get(id)==null,"Decoded resource published after disposal");Wait(()=>BinaryFrameCompression.StagingBytes==0);
    });
}
