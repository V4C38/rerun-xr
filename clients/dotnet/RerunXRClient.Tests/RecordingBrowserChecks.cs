using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
static class RecordingBrowserChecks
{
 static JArray Catalog()=>JArray.Parse("[{store_id:'Recording:robot:A',name:'Robot A',source:'snapshot',state:'ready',reason:null},{store_id:'Recording:robot:B',name:'Robot B',source:'live',state:'ready',reason:null}]");
 static void Check(bool condition,string reason){if(!condition)throw new Exception(reason);}
 static void Reject(Action action){try{action();}catch(InvalidDataException){return;}throw new Exception("Malformed recording catalog accepted");}
 public static async Task Run()
 {
  var b=new RecordingBrowser();b.ApplyCatalog(Catalog());var before=b.Choices;
  Reject(()=>b.ApplyCatalog(new JArray(Catalog()[0].DeepClone(),Catalog()[0].DeepClone())));Check(ReferenceEquals(before,b.Choices),"Duplicate catalog partially committed");
  Reject(()=>b.ApplyCatalog(JArray.Parse("[{store_id:4,name:'bad',source:'snapshot',state:'ready'}]")));
  var huge=new JArray();for(int i=0;i<=RecordingBrowser.MaximumRecordings;i++){var entry=(JObject)Catalog()[0].DeepClone();entry["store_id"]="s"+i;huge.Add(entry);}Reject(()=>b.ApplyCatalog(huge));
  b.ObserveRecording("Recording:robot:A");Check(b.ObserveScene()&&b.CurrentStore=="Recording:robot:A","Single source auto activation failed");
  b.Begin("Recording:robot:B");Check(!b.ObserveScene()&&!b.Presentable,"Old source was presented during switch");
  Check(b.Cancel()=="Recording:robot:A","Cancel lost previous source");b.ObserveRecording("Recording:robot:B");Check(!b.ObserveScene(),"Canceled source scene was presented");
  b.AwaitCursor("frame",19);b.ObserveRecording("Recording:robot:A");Check(!b.ObserveScene("frame",0),"Cancel briefly showed source start rather than captured cursor");Check(b.ObserveScene("frame",19),"Cancel did not restore original captured cursor");
  b.Begin("Recording:robot:A");Check(!b.ObserveScene(),"Reopen accepted an old source epoch without a new header");b.ObserveRecording("Recording:robot:A");Check(b.ObserveScene(),"Reopen failed");
  b.Reset();b.ApplyCatalog(Catalog());b.Begin("Recording:robot:B");Check(b.Cancel()==null,"Initial cancel invented previous source");b.ObserveRecording("Recording:robot:B");Check(!b.ObserveScene()&&!b.Presentable,"Initial cancellation leaked pending source");
  b.Begin("Recording:robot:A");b.ObserveRecording("Recording:robot:A");Check(b.ObserveScene(),"Selection after initial cancellation failed");
  for(int i=0;i<1000;i++){var id=i%2==0?"Recording:robot:B":"Recording:robot:A";b.Begin(id);b.ObserveRecording(id);Check(b.ObserveScene(),"Repeated/reverse source switch failed");}Check(b.Choices.Count==2,"Browser accumulated source history");
  await StaleSend();await SessionReset();Console.WriteLine("PASS recording browser: strict atomic bounded catalog; initial choice, reverse, cancel, reopen,1000 switches; actual WebSocket source reset");
 }
 sealed class HeldSocket:WebSocket
 {
  public readonly TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously),Release=new(TaskCreationOptions.RunContinuationsAsynchronously);public int Sends;
  public override WebSocketCloseStatus? CloseStatus=>null;public override string? CloseStatusDescription=>null;public override WebSocketState State=>WebSocketState.Open;public override string? SubProtocol=>null;
  public override void Abort(){}public override void Dispose(){}public override Task CloseAsync(WebSocketCloseStatus c,string? d,CancellationToken t)=>Task.CompletedTask;public override Task CloseOutputAsync(WebSocketCloseStatus c,string? d,CancellationToken t)=>Task.CompletedTask;
  public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte>b,CancellationToken t)=>throw new NotSupportedException();
  public override async Task SendAsync(ArraySegment<byte>b,WebSocketMessageType k,bool end,CancellationToken t){Sends++;if(Sends==1){Entered.SetResult();await Release.Task.WaitAsync(t);}}
 }
 static async Task StaleSend()
 {
  using var session=new RerunXRSession();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));var socket=new HeldSocket();typeof(RerunXRSession).GetField("socket",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.SetValue(session,socket);
  var first=session.SendAsync(new{type="hello_request"},deadline.Token);await socket.Entered.Task.WaitAsync(deadline.Token);
  var stale=session.SendAsync(new{type="time_request",timeline="old",t=19},deadline.Token);session.InvalidateSourceControls();socket.Release.SetResult();await first;
  try{await stale;throw new Exception("Old source control crossed a recording switch");}catch(OperationCanceledException){}Check(socket.Sends==1,"Obsolete source control reached socket");await session.SendAsync(new{type="recording_request",store_id="new"},deadline.Token);Check(socket.Sends==2,"New recording request was canceled with old controls");
 }
 static async Task SessionReset()
 {
  using var reservation=new TcpListener(IPAddress.Loopback,0);reservation.Start();var port=((IPEndPoint)reservation.LocalEndpoint).Port;reservation.Stop();using var listener=new HttpListener();listener.Prefixes.Add($"http://127.0.0.1:{port}/");listener.Start();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));var done=new TaskCompletionSource();
  var host=Task.Run(async()=>{using var socket=(await(await listener.GetContextAsync()).AcceptWebSocketAsync(null)).WebSocket;await socket.ReceiveAsync(new byte[16384],deadline.Token);async Task Send(JObject value){var bytes=Encoding.UTF8.GetBytes(value.ToString(Formatting.None)+"\n");await socket.SendAsync(bytes,WebSocketMessageType.Text,true,deadline.Token);}
   await Send(JObject.Parse("{type:'hello',extensions:[],time_sync:{ts_client:0,ts_server:0}}"));await Send(new JObject{{"type","recordings"},{"recordings",Catalog()}});
   foreach(var id in new[]{"Recording:robot:A","Recording:robot:B"}){
    await Send(new JObject{{"type","recording"},{"store_id",id},{"timelines",JArray.Parse("[{name:'frame',time_type:'sequence',range:[0,10],playback_rate:30}]")}});
    await Send(JObject.Parse("{type:'scene',entities:[],pinholes:[],class_rates:{points:10},min_rate:1}"));
   }await Send(JObject.Parse("{type:'recording',store_id:42,timelines:[]}"));await done.Task;});
  using var session=new RerunXRSession();await session.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/"),"test",deadline.Token);
  await session.ReceiveAsync(deadline.Token);await session.ReceiveAsync(deadline.Token);Check(session.RecordingBrowser.Choices.Count==2,"Session discarded typed catalog");
  await session.ReceiveAsync(deadline.Token);await session.ReceiveAsync(deadline.Token);Check(session.Scene.ClassRates.ContainsKey("points"),"First source did not publish scene");
  var revision=session.SceneRevision;await session.ReceiveAsync(deadline.Token);Check(session.Scene.Representations.Count==0&&session.Scene.ClassRates.Count==0&&session.Blueprint==null&&session.SubscribedViews.Count==0&&session.SceneRevision>revision,"New source retained old scene/subscription/layout");
  Check((string?)session.Recording?["store_id"]=="Recording:robot:B","Original StoreID changed");await session.ReceiveAsync(deadline.Token);var prior=session.Recording;try{await session.ReceiveAsync(deadline.Token);throw new Exception("Malformed source header accepted");}catch(InvalidDataException){}Check(ReferenceEquals(prior,session.Recording),"Malformed source header partly replaced current recording");done.SetResult();await host;
 }
}
