#nullable disable
using System;
using System.IO;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Connectivity;
static class ConnectivityChecks
{
 static string Fixture(string name)=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_CONNECTIVITY_FIXTURES")??"tests/fixtures/connectivity",name);
 static string Output(string name){var root=Environment.GetEnvironmentVariable("RERUN_XR_CONNECTIVITY_OUTPUT")??Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")??throw new InvalidOperationException("External build directory required"),"connectivity");Directory.CreateDirectory(root);return Path.Combine(root,name);}
 static void Need(bool b,string s){if(!b)throw new Exception(s);}
 static void Bad(Action a){try{a();}catch(ArgumentException){return;}throw new Exception("Malformed value accepted");}
 static async System.Threading.Tasks.Task PinnedCancellation()
 {
  using var listener=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);listener.Start();
  var port=((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
  var credentials=new ConnectionCredentials(new Uri("wss://127.0.0.1:"+port+"/rerun-xr"),new string('a',64),new string('1',32),new string('2',64),new string('3',64));
  using var session=new RerunXR.Client.RerunXRSession();
  var connecting=session.ConnectAsync(credentials,System.Threading.CancellationToken.None);
  using var peer=await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5));
  using var deadline=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(5));
  var buffer=new byte[4096];var stream=peer.GetStream();
  Need(await stream.ReadAsync(buffer.AsMemory(),deadline.Token)>0,"Pinned TLS sent no handshake");
  session.Dispose();session.Dispose();
  try{await connecting.WaitAsync(TimeSpan.FromSeconds(5));throw new Exception("Disposed TLS connection completed");}catch(OperationCanceledException){}
  var bytes=0;int read;while((read=await stream.ReadAsync(buffer.AsMemory(),deadline.Token))!=0){bytes+=read;Need(bytes<=16384,"Unbounded cancelled TLS handshake");}
  Console.WriteLine("PASS: session disposal cancels a stalled TLS handshake, closes its owned TCP socket and is idempotent");
 }
 static void PinnedUpgrade()
 {
  var parser=typeof(RerunXR.Client.RerunXRSession).Assembly.GetType("RerunXR.Client.Connectivity.PinnedWebSocket").GetMethod("ValidateUpgrade",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic);
  const string key="dGhlIHNhbXBsZSBub25jZQ==";
  const string valid="HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: keep-alive, Upgrade\r\nSec-WebSocket-Accept: s3pPLMBiTxaQ9kYGzzhZRbK+xOo=\r\n\r\n";
  parser.Invoke(null,new object[]{valid,key});
  foreach(var response in new[]{valid.Replace("101","200"),valid.Replace("Upgrade: websocket\r\n",""),valid.Replace("s3pPLMBiTxaQ9kYGzzhZRbK+xOo=","wrong"),valid.Replace("\r\n\r\n","\r\nSec-WebSocket-Accept: duplicate\r\n\r\n"),valid.Replace("\r\n\r\n","\r\nSec-WebSocket-Extensions: permessage-deflate\r\n\r\n"),valid.Replace("\r\n\r\n","\r\nSec-WebSocket-Protocol: surprise\r\n\r\n"),valid.Replace("Upgrade: websocket"," Upgrade: websocket"),valid.Substring(0,valid.Length-1),valid.Replace("\r\n\r\n","\r\nX-Padding: "+new string('x',8192)+"\r\n\r\n")})
  {
   try{parser.Invoke(null,new object[]{response,key});throw new Exception("Malformed pinned WebSocket upgrade accepted");}
   catch(System.Reflection.TargetInvocationException error)when(error.InnerException is InvalidDataException){}
  }
  Console.WriteLine("PASS: independent RFC6455 upgrade golden, malformed headers, duplicate accept, extension and bounded admission");
 }
 public static async System.Threading.Tasks.Task Run(string[] args)
 {
  var compact="rerun-xr://localhost:9880/q?c="+new string('a',32)+"&fp="+new string('b',64);var bootstrap=ConnectionCredentials.Parse(compact);Need(bootstrap.BootstrapCode==new string('a',32)&&bootstrap.Endpoint.AbsolutePath=="/rerun-xr","Compact QR parse");Need(!JObject.FromObject(bootstrap).ToString().Contains(bootstrap.BootstrapCode),"Bootstrap capability serialized into diagnostics");foreach(var malformed in new[]{compact+"&c=x",compact+"#fragment",compact.Replace("c=","unknown="),compact.Replace(new string('a',32),"x")})Bad(()=>ConnectionCredentials.Parse(malformed));
  PinnedUpgrade();
  await PinnedCancellation();
  NavigationPromotion();
  var j=JObject.Parse(File.ReadAllText(Fixture("pair-transcript.json")));
  var identity=new PairIdentity((string)j["server_id"],(string)j["source_id"],(string)j["certificate_sha256"]);
  Need(PairTranscript.ClientCommit(identity,(string)j["client_nonce"])==(string)j["client_commit"],"Independent client commitment");
  Need(PairTranscript.ServerCommit(identity,(string)j["challenge_id"],(string)j["server_nonce"])==(string)j["server_commit"],"Independent server commitment");
  Need(PairTranscript.Comparison(identity,(string)j["challenge_id"],(string)j["client_nonce"],(string)j["server_nonce"])==(string)j["comparison"],"Independent comparison");
  var token=new string('a',64);var uri="rerun-xr://127.0.0.1:9880?token="+token+"&fp="+identity.Fingerprint+"&server="+identity.ServerId+"&source="+identity.SourceId;
  var connection=ConnectionCredentials.Parse(uri);Need(connection.Token==token&&connection.Endpoint.ToString()=="wss://127.0.0.1:9880/rerun-xr","QR complete source binding");
  Need(!connection.ToString().Contains(token),"Debug secret leak");
  foreach(var bad in new[]{uri+"&token="+token,uri+"&unknown=1",uri+"#fragment",uri.Replace("rerun-xr://","ws://"),uri.Replace("127.0.0.1","user@127.0.0.1"),uri.Replace("?token=","/bad?token=")})Bad(()=>ConnectionCredentials.Parse(bad));
  Bad(()=>ConnectionCredentials.Parse(uri.Replace(token,"short")));
  var qr=JObject.Parse(File.ReadAllText(Fixture("qr-fixture.json")));
  var modules=(int)qr["width"];const int scale=4;var side=(modules+8)*scale;var luma=new byte[side*side];Array.Fill(luma,(byte)255);
  for(var y=0;y<modules;y++)for(var x=0;x<modules;x++)if((bool)qr["modules"][y*modules+x])for(var dy=0;dy<scale;dy++)for(var dx=0;dx<scale;dx++)luma[((y+4)*scale+dy)*side+(x+4)*scale+dx]=0;
  var decoder=new QrFrameDecoder();var decoded=decoder.Decode(luma,side,side);Need(decoded!=null&&decoded.ServerId==identity.ServerId&&decoded.Token==token,"Actual Rust-encoded QR pixels through production .NET decoder");
  var compactFixture=JObject.Parse(File.ReadAllText(Fixture("compact-qr.json")));var cm=(int)compactFixture["width"];var cs=(cm+8)*4;var compactPixels=new byte[cs*cs];Array.Fill(compactPixels,(byte)255);for(int y=0;y<cm;y++)for(int x=0;x<cm;x++)if((bool)compactFixture["modules"][y*cm+x])for(int dy=0;dy<4;dy++)for(int dx=0;dx<4;dx++)compactPixels[((y+4)*4+dy)*cs+(x+4)*4+dx]=0;var decodedCompact=decoder.Decode(compactPixels,cs,cs);Need(decodedCompact?.BootstrapCode==new string('a',32)&&cm<modules,"Compact Rust QR pixels retain capability and reduce module density");
  for(var i=0;i<luma.Length;i++)luma[i]=(byte)(255-luma[i]);Need(decoder.Decode(luma,side,side)!=null,"Inverted terminal QR decode");
  Array.Fill(luma,(byte)255);Need(decoder.Decode(luma,side,side)==null,"Blank camera frame");
  Bad(()=>decoder.Decode(new byte[1],2048,2048));
  Need(ManualEndpoint.Parse("192.168.1.5").Port==9880,"Manual default port");
  Need(ManualEndpoint.Parse("[::1]:12345").Host=="[::1]"&&ManualEndpoint.Parse("wss://test.local:9880").Port==9880,"Manual IPv6/name");
  Bad(()=>ManualEndpoint.Parse("user@host"));Bad(()=>ManualEndpoint.Parse("host?token=secret"));
  var dns=JObject.Parse(File.ReadAllText(Fixture("dns-fixture.json")));var catalog=new DiscoveryCatalog();var now=DateTime.UtcNow;
  catalog.Observe(Convert.FromBase64String((string)dns["packet"]),now);var hosts=catalog.Snapshot(now);Need(hosts.Count==1&&hosts[0].Origin.ToString()=="https://192.168.1.33:9880/"&&hosts[0].Name=="Host <script>","Original DNS fields discover locator only");
  try{catalog.Observe(Convert.FromBase64String((string)dns["cycle"]),now);throw new Exception("DNS pointer cycle accepted");}catch(InvalidDataException){}
  Need(catalog.Snapshot(now).Count==1,"Malformed packet does not partially mutate catalog");Need(catalog.Snapshot(now.AddSeconds(121)).Count==0,"Advertised TTL expires");
  var truncated=Convert.FromBase64String((string)dns["packet"]);Array.Resize(ref truncated,truncated.Length-1);try{catalog.Observe(truncated,now);throw new Exception("Truncated DNS accepted");}catch(InvalidDataException){}
  if(args.Length==2&&args[0]=="--mdns")await DiscoverNetwork(args[1]);
  if(args.Length==1)await PairNetwork(args[0]);
  Console.WriteLine("Connection URI, independent committed-pair transcript and actual bounded QR pixel decode checks passed.");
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
 static async System.Threading.Tasks.Task PairNetwork(string path)
 {
  var setup=JObject.Parse(File.ReadAllText(path));using var local=new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler{UseProxy=false});
  var status=new Uri((string)setup["status"]);var html=await local.GetStringAsync(status);
  var match=System.Text.RegularExpressions.Regex.Match(html,"const proof='([a-f0-9]{64})'");Need(match.Success,"Local status CSRF proof");
  string code=null;using var pairing=new PairClient(new Uri((string)setup["origin"]));
  using var timeout=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15));
  var pending=pairing.PairAsync((bool?)setup["direct"]==true?"":(string)setup["pin"],"Managed interoperability client",prompt=>code=prompt.Comparison,timeout.Token);
  while(code==null){Need(!pending.IsCompleted,"Pair failed before comparison");await System.Threading.Tasks.Task.Delay(20,timeout.Token);}
  Need(!pending.IsCompleted,"Credential leaked before host approval");
  var state=JObject.Parse(await local.GetStringAsync(new Uri(status,"api/status")));var challenge=(JObject)state["pending"][0];
  Need((string)challenge["comparison"]==code,"Cross-language committed comparison");
  using(var request=new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post,new Uri(status,"api/pair/"+(string)challenge["id"]+"/approve")))
  {
   request.Headers.Add("X-Rerun-Status",match.Groups[1].Value);request.Content=new System.Net.Http.StringContent(new JObject{{"comparison",code}}.ToString(),System.Text.Encoding.UTF8,"application/json");
   using var response=await local.SendAsync(request);response.EnsureSuccessStatusCode();
  }
  var credentials=await pending;Need(credentials.Endpoint.Scheme=="wss"&&credentials.Token.Length>=24,"Approved bound credential");
  using(var session=new RerunXR.Client.RerunXRSession())
  {
   await session.ConnectAsync(credentials,timeout.Token);Need(await session.ReceiveAsync(timeout.Token)=="hello"&&session.Hello!=null,"Production WebSocket session certificate/hello binding");
  }
  var wrongLeaf=new ConnectionCredentials(credentials.Endpoint,credentials.Token,credentials.ServerId,credentials.SourceId,new string('0',64));
  using(var session=new RerunXR.Client.RerunXRSession())
  {
   try{await session.ConnectAsync(wrongLeaf,timeout.Token);throw new Exception("Wrong TLS leaf accepted");}catch(System.Net.WebSockets.WebSocketException){}
   Need(session.Hello==null,"Untrusted TLS hello was published");
  }
  var wrongSource=new ConnectionCredentials(credentials.Endpoint,credentials.Token,credentials.ServerId,new string('0',64),credentials.CertificateSha256);
  using(var session=new RerunXR.Client.RerunXRSession())
  {
   await session.ConnectAsync(wrongSource,timeout.Token);try{await session.ReceiveAsync(timeout.Token);throw new Exception("Wrong source accepted");}catch(InvalidDataException){}
   Need(session.Hello==null,"Wrong-source hello was published");
  }
  var wrongToken=new ConnectionCredentials(credentials.Endpoint,new string('z',64),credentials.ServerId,credentials.SourceId,credentials.CertificateSha256);
  using(var session=new RerunXR.Client.RerunXRSession())
  {
   await session.ConnectAsync(wrongToken,timeout.Token);try{await session.ReceiveAsync(timeout.Token);throw new Exception("Wrong token accepted");}catch(InvalidDataException){}
   Need(session.Hello==null,"Wrong-token hello was published");
  }
  if((bool?)setup["production"]!=true)using(var session=new RerunXR.Client.RerunXRSession{ClientDevice="tamper_source"})
  {
   await session.ConnectAsync(credentials,timeout.Token);try{await session.ReceiveAsync(timeout.Token);throw new Exception("Tampered hello accepted");}catch(InvalidDataException){}
   Need(session.Hello==null,"Mismatched hello was published before validation");
  }
  using(var wrongPin=new PairClient(new Uri((string)setup["origin"])))
  {
   try{await wrongPin.PairAsync((string)setup["pin"]=="000000"?"111111":"000000","Wrong PIN client",_=>{},timeout.Token);throw new Exception("Wrong PIN accepted");}catch(InvalidOperationException){}
  }
  using var cancelled=new PairClient(new Uri((string)setup["origin"]));using var stop=new System.Threading.CancellationTokenSource();stop.Cancel();
  try{await cancelled.PairAsync((string)setup["pin"],"Cancelled client",_=>{},stop.Token);throw new Exception("Cancellation ignored");}catch(OperationCanceledException){}
  if((bool?)setup["production"]==true){File.WriteAllText(Output("session-proof.json"),new JObject{{"result","passed"},{"source","production Go2"},{"pin_free_request",(bool?)setup["direct"]==true},{"host_approval_before_token",true},{"wrong_pin_rejected",true},{"wrong_leaf_rejected",true},{"wrong_source_rejected",true},{"wrong_token_rejected",true},{"cancelled_pairing",true},{"synthetic_tamper_and_shutdown_cases","not applicable to production server"}}.ToString());Console.WriteLine("Production TLS pairing and identity rejection checks passed");return;}
  using(var active=new RerunXR.Client.RerunXRSession())
  {
   await active.ConnectAsync(credentials,timeout.Token);await active.ReceiveAsync(timeout.Token);
   Need((bool)setup["synthetic"],"Shutdown may target only owned synthetic fixture");var pid=(int)setup["pid"];
   var clock=System.Diagnostics.Stopwatch.StartNew();var start=new System.Diagnostics.ProcessStartInfo("/bin/kill"){UseShellExecute=false};start.ArgumentList.Add("-TERM");start.ArgumentList.Add(pid.ToString());using var signal=System.Diagnostics.Process.Start(start);signal.WaitForExit();Need(signal.ExitCode==0,"Owned SIGTERM delivery");
   try{await active.ReceiveAsync(timeout.Token);throw new Exception("Shutdown did not close active WS");}catch(EndOfStreamException){}
   Need(clock.Elapsed.TotalSeconds<4,"Shutdown exceeded bounded active-WS drain");
   File.WriteAllText(Output("session-proof.json"),new JObject{{"result","passed"},{"fixture","synthetic Rust TLS host with real production C# session"},{"committed_pairing",true},{"host_approval_before_token",true},{"certificate_pin",true},{"wrong_pin_rejected",true},{"wrong_leaf_rejected",true},{"wrong_token_rejected",true},{"wrong_source_rejected",true},{"tampered_hello_atomic",true},{"cancelled_pairing",true},{"sigterm_active_ws_drain_ms",clock.Elapsed.TotalMilliseconds},{"hardware_verified",false}}.ToString());
  }
  Console.WriteLine("Actual Rust TLS host → production Session: pairing, wrong PIN/token/leaf/source, atomic hello, cancellation, SIGTERM drain passed.");
 }
}
