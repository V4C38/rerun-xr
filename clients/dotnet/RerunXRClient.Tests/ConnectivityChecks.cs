#nullable disable
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Connectivity;
static class ConnectivityChecks
{
 static string Fixture(string name)=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_CONNECTIVITY_FIXTURES")??"tests/fixtures/connectivity",name);
 static string Output(string name){var root=Environment.GetEnvironmentVariable("RERUN_XR_CONNECTIVITY_OUTPUT")??Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")??throw new InvalidOperationException("External build directory required"),"connectivity");Directory.CreateDirectory(root);return Path.Combine(root,name);}
 static void Need(bool b,string s){if(!b)throw new Exception(s);}
 static void Bad(Action a){try{a();}catch(ArgumentException){return;}throw new Exception("Malformed value accepted");}
 public static async Task Run(string[] args)
 {
  var target=ConnectionTarget.Parse("rerun-xr://127.0.0.1:9880");
  Need(target.Endpoint.ToString()=="ws://127.0.0.1:9880/rerun-xr"&&target.HttpOrigin.ToString()=="http://127.0.0.1:9880/","QR must directly yield plain transports");
  Need(ConnectionTarget.FromAddress("192.168.1.5").Endpoint.Port==9880,"Address default port");
  Need(ConnectionTarget.FromAddress("[::1]:12345").Endpoint.Port==12345,"IPv6 address");
  foreach(var bad in new[]{"rerun-xr://user@host:9880","rerun-xr://host:9880?token=old","rerun-xr://host:9880/q?c=old&fp=old","rerun-xr://host:9880#fragment","wss://host:9880/rerun-xr","ws://host:9880/wrong"})Bad(()=>ConnectionTarget.Parse(bad));
  Need(RerunXR.Client.WorkspacePreferences.NormalizeHost("http://host:9880/")=="http://host:9880/"&&RerunXR.Client.WorkspacePreferences.NormalizeHost("https://host:9880/")=="http://host:9880/","Saved origins migrate to HTTP");
  Bad(()=>ConnectionTarget.FromAddress("user@host"));Bad(()=>ConnectionTarget.FromAddress("host?token=x"));
  var qr=JObject.Parse(File.ReadAllText(Fixture("qr-fixture.json")));int modules=(int)qr["width"],side=(modules+8)*4;var luma=new byte[side*side];Array.Fill(luma,(byte)255);
  for(int y=0;y<modules;y++)for(int x=0;x<modules;x++)if((bool)qr["modules"][y*modules+x])for(int dy=0;dy<4;dy++)for(int dx=0;dx<4;dx++)luma[((y+4)*4+dy)*side+(x+4)*4+dx]=0;
  var decoder=new QrFrameDecoder();var decoded=decoder.Decode(luma,side,side);Need(decoded!=null&&decoded.Endpoint==target.Endpoint,"Rust endpoint QR pixels through actual decoder");
  for(int i=0;i<luma.Length;i++)luma[i]=(byte)(255-luma[i]);Need(decoder.Decode(luma,side,side)!=null,"Inverted endpoint QR");
  Array.Fill(luma,(byte)255);Need(decoder.Decode(luma,side,side)==null,"Blank camera frame");Bad(()=>decoder.Decode(new byte[1],2048,2048));
  var dns=JObject.Parse(File.ReadAllText(Fixture("dns-fixture.json")));var catalog=new DiscoveryCatalog();var now=DateTime.UtcNow;catalog.Observe(Convert.FromBase64String((string)dns["packet"]),now);var hosts=catalog.Snapshot(now);Need(hosts.Count==1&&hosts[0].Origin.ToString()=="http://192.168.1.33:9880/","mDNS plain HTTP locator");
  try{catalog.Observe(Convert.FromBase64String((string)dns["cycle"]),now);throw new Exception("DNS pointer cycle accepted");}catch(InvalidDataException){}
  Need(catalog.Snapshot(now).Count==1&&catalog.Snapshot(now.AddSeconds(121)).Count==0,"DNS rejection atomicity and expiry");
  await PinLookup();await CancelStalledUpgrade();NavigationPromotion();
  if(args.Length==2&&args[0]=="--mdns")await DiscoverNetwork(args[1]);
  Console.WriteLine("PASS: direct endpoint QR, plain LAN discovery, malformed locators and canceled connection");
 }
 static async Task PinLookup()
 {
  using var reservation=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);reservation.Start();int port=((System.Net.IPEndPoint)reservation.LocalEndpoint).Port;reservation.Stop();
  using var listener=new System.Net.HttpListener();listener.Prefixes.Add("http://127.0.0.1:"+port+"/");listener.Start();
  var reply=Task.Run(async()=>{var request=await listener.GetContextAsync();Need(request.Request.RawUrl=="/v1/pins/123456","PIN resolver made an unexpected host request");var bytes=System.Text.Encoding.UTF8.GetBytes("{\"ip\":\"192.168.1.33\",\"port\":9880}");request.Response.ContentType="application/json";request.Response.ContentLength64=bytes.Length;await request.Response.OutputStream.WriteAsync(bytes);request.Response.Close();});
  using var resolver=new PinRelayResolver(new Uri("http://127.0.0.1:"+port+"/"),true);using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
  var target=await resolver.ResolveAsync("123456",deadline.Token);Need(target.Endpoint.ToString()=="ws://192.168.1.33:9880/rerun-xr","PIN must locate plain endpoint without address input or host bootstrap");await reply;
 }
 static async Task CancelStalledUpgrade()
 {
  using var listener=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);listener.Start();
  var port=((System.Net.IPEndPoint)listener.LocalEndpoint).Port;using var session=new RerunXR.Client.RerunXRSession();
  var connecting=session.ConnectAsync(new ConnectionTarget(new Uri("ws://127.0.0.1:"+port+"/rerun-xr")),CancellationToken.None);
  using var peer=await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5));
  using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));var bytes=new byte[4096];var stream=peer.GetStream();Need(await stream.ReadAsync(bytes.AsMemory(),deadline.Token)>0,"No WebSocket upgrade request");
  session.Dispose();session.Dispose();
  try{await connecting.WaitAsync(TimeSpan.FromSeconds(5));throw new Exception("Disposed connection completed");}catch(Exception error)when(error is OperationCanceledException||error is System.Net.WebSockets.WebSocketException){}
  try{Need(await stream.ReadAsync(bytes.AsMemory(),deadline.Token)==0,"Canceled upgrade retained the socket");}catch(IOException){}
 }
 static void NavigationPromotion()
 {
  var current=JObject.Parse("{\"store_id\":\"source\",\"timelines\":[],\"history_truncated\":false}");
  var navigation=JObject.Parse("{\"name\":\"@static_navigation\",\"time_type\":\"sequence\",\"range\":[0,0],\"playback_rate\":0,\"navigation\":{\"kind\":\"static\",\"source\":\"derived_ui\",\"label\":\"Static recording\",\"playback\":false,\"stepping\":false}}");
  var update=new JObject{{"store_id","source"},{"revision",1},{"timelines",new JArray(navigation)},{"history_truncated",false},{"upstream_history_complete",JValue.CreateNull()}};
  var original=(JObject)current.DeepClone();var initial=RerunXR.Client.LiveRecordingDelta.Read(current,update);Need(initial.Timelines.Length==1&&initial.Timelines[0].IsNavigation,"Static-only live metadata must remain query navigation");Need(JToken.DeepEquals(current,original),"Live navigation parse mutated current metadata");
  var native=JObject.Parse("{\"name\":\"recording\",\"time_type\":\"temporal\",\"range\":[1792330155551222001,1792330155651222001],\"playback_rate\":30}");update["timelines"]=new JArray(native);update["revision"]=2;var promoted=RerunXR.Client.LiveRecordingDelta.Read(initial.Recording,update);Need(promoted.Timelines.Length==1&&!promoted.Timelines[0].IsNavigation&&promoted.Timelines[0].range[0]==1792330155551222001L,"Native source clock promotion rounded or fabricated timestamps");
  void RejectDelta(){try{RerunXR.Client.LiveRecordingDelta.Read(initial.Recording,update);throw new Exception("Malformed live navigation accepted");}catch(InvalidDataException){}}
  update["timelines"]=new JArray(navigation.DeepClone(),native.DeepClone());RejectDelta();update["timelines"]=new JArray(navigation.DeepClone());update["timelines"][0]["navigation"]["playback"]=true;RejectDelta();Need(JToken.DeepEquals(current,original),"Rejected navigation update mutated metadata");
 }
 static async System.Threading.Tasks.Task DiscoverNetwork(string path)
 {
  var setup=JObject.Parse(File.ReadAllText(path));using var browser=new LanDiscovery((int)setup["port"]);browser.Start();var until=DateTime.UtcNow.AddSeconds(12);DiscoveredHost host=null;
  while(DateTime.UtcNow<until){host=System.Linq.Enumerable.FirstOrDefault(browser.Snapshot(),item=>item.Id==(string)setup["server_id"]);if(host!=null)break;await System.Threading.Tasks.Task.Delay(50);}
  Need(host!=null&&host.Name=="Original publisher to managed browser"&&host.Origin.Port==9880,"Original Rust mdns-sd → actual managed UDP browser discovery");
  File.WriteAllText(Output("mdns-proof.json"),new JObject{{"result","passed"},{"actual_original_mdns_to_production_managed_browser",true},{"isolated_local_multicast_port",(int)setup["port"]},{"discovery_is_locator_only",true},{"hardware_verified",false}}.ToString());
  Console.WriteLine("Original Rust mDNS publisher → production managed UDP browser passed.");
 }
}
