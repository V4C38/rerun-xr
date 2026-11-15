using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
static class NavigationChecks
{
 static JObject Definition()=>JObject.Parse("{name:'@static_navigation',time_type:'sequence',range:[0,0],playback_rate:0,navigation:{kind:'static',source:'derived_ui',label:'Static recording · navigation only',playback:false,stepping:false}}");
 public static async Task Run(){
  var value=Definition();TimelineDefinition.ValidateNavigationToken(value);var parsed=value.ToObject<TimelineDefinition>()!;if(!parsed.IsNavigation||parsed.Bounds.Start!=0||parsed.Bounds.End!=0||parsed.navigation!.source!="derived_ui")throw new Exception("Static navigation lost its derived identity");
  void Reject(Action<JObject> mutate){var copy=Definition();mutate(copy);try{TimelineDefinition.ValidateNavigationToken(copy);_=copy.ToObject<TimelineDefinition>()!.Bounds;}catch(InvalidDataException){return;}throw new Exception("Malformed navigation clock admitted");}
  Reject(v=>v["range"]=new JArray(0,1));Reject(v=>v["playback_rate"]=30);Reject(v=>v["navigation"]!["source"]="recorded");Reject(v=>v["navigation"]!["playback"]=true);Reject(v=>v["navigation"]!["stepping"]="false");Reject(v=>v["navigation"]!["label"]=new string('x',257));
  using var reservation=new TcpListener(IPAddress.Loopback,0);reservation.Start();var port=((IPEndPoint)reservation.LocalEndpoint).Port;reservation.Stop();using var listener=new HttpListener();listener.Prefixes.Add($"http://127.0.0.1:{port}/");listener.Start();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));var done=new TaskCompletionSource();
  var server=Task.Run(async()=>{using var socket=(await(await listener.GetContextAsync()).AcceptWebSocketAsync(null)).WebSocket;await socket.ReceiveAsync(new byte[16384],deadline.Token);async Task Send(JObject v){var bytes=Encoding.UTF8.GetBytes(v.ToString(Formatting.None)+"\n");await socket.SendAsync(bytes,WebSocketMessageType.Text,true,deadline.Token);}await Send(JObject.Parse("{type:'hello',extensions:[],time_sync:{ts_client:0,ts_server:0}}"));await Send(new JObject{["type"]="recording",["store_id"]="timeless",["timelines"]=new JArray{Definition()}});await Send(JObject.Parse("{type:'time',timeline:'@static_navigation',t:0,mode:'paused',speed:1,ts_server:0}"));await Send(JObject.Parse("{type:'time',timeline:'@static_navigation',t:1,mode:'playing',speed:1,ts_server:0}"));await done.Task;});
  using var session=new RerunXRSession();await session.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/rerun-xr"),"test",deadline.Token);for(int i=0;i<3;i++)await session.ReceiveAsync(deadline.Token);if(session.ActiveTimeline?.IsNavigation!=true||session.Timeline.Current.t!=0)throw new Exception("Actual session did not activate static navigation");var current=session.Timeline.Current;try{await session.ReceiveAsync(deadline.Token);throw new Exception("Static playback mutation admitted");}catch(InvalidDataException){}if(!ReferenceEquals(current,session.Timeline.Current))throw new Exception("Invalid static time replaced authoritative paused state");done.SetResult();await server;
  Console.WriteLine("PASS static-only typed clock is explicitly derived; malformed catalog/playback rejected atomically over real WebSocket");
 }
}
