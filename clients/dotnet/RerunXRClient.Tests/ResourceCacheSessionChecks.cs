using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
static class ResourceCacheSessionChecks
{
 static void Check(bool value,string name){if(!value)throw new Exception(name);}
 static async Task<JObject> Receive(WebSocket socket,CancellationToken token){using var memory=new MemoryStream();var buffer=new byte[4096];WebSocketReceiveResult part;do{part=await socket.ReceiveAsync(buffer,token);memory.Write(buffer,0,part.Count);}while(!part.EndOfMessage);return JObject.Parse(Encoding.UTF8.GetString(memory.ToArray()));}
 static Task Send(WebSocket socket,JObject value,CancellationToken token)=>socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(value.ToString(Formatting.None)+"\n")),WebSocketMessageType.Text,true,token);
 public static async Task Run(string fixture,string directory)
 {
  Directory.CreateDirectory(directory);var frame=Convert.FromHexString((string)JObject.Parse(File.ReadAllText(fixture))["frame_hex"]!);BitConverter.GetBytes(ResourceContentId.Compute(frame)).CopyTo(frame,8);var id=BinaryHeader.Read(frame).BlobId;
  using var reservation=new TcpListener(IPAddress.Loopback,0);reservation.Start();int port=((IPEndPoint)reservation.LocalEndpoint).Port;reservation.Stop();
  using var listener=new HttpListener();listener.Prefixes.Add($"http://127.0.0.1:{port}/");listener.Start();using var token=new CancellationTokenSource(TimeSpan.FromSeconds(20));
  var cache=new DiskResourceCache(directory);try {
   for(int pass=0;pass<4;pass++){
    if(pass==2){var file=Directory.GetFiles(directory,"*.rrxc").Single();var bytes=File.ReadAllBytes(file);bytes[^1]^=1;File.WriteAllBytes(file,bytes);}
    string store=pass==3?"other-original-store":"original-store";int requests=0;var done=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    var host=Task.Run(async()=>{
     using var socket=(await(await listener.GetContextAsync()).AcceptWebSocketAsync(null)).WebSocket;await Receive(socket,token.Token);
     await Send(socket,JObject.Parse("{type:'hello',minor:1,extensions:[],time_sync:{ts_client:0,ts_server:0}}"),token.Token);
     await Send(socket,new JObject{["type"]="recording",["store_id"]=store,["entities"]=new JArray(new JObject{["entity_idx"]=0,["entity_path"]="/imported"}),["timelines"]=JArray.Parse("[{name:'frame',time_type:'sequence',range:[0,9]}]")},token.Token);
     await Task.Delay(30,token.Token);
     await Send(socket,new JObject{["type"]="scene",["entities"]=new JArray(new JObject{["kind"]="mesh",["view_id"]=0,["entity_idx"]=0,["blob_ids"]=new JArray(id)})},token.Token);
     var read=Receive(socket,token.Token);
     if(await Task.WhenAny(read,done.Task)==read){var request=await read;Check((string?)request["type"]=="blob_request","expected resource request");requests+=((JArray)request["blob_ids"]!).Count;await socket.SendAsync(frame,WebSocketMessageType.Binary,true,token.Token);await done.Task;}
    });
    using(var session=new RerunXRSession()){session.ResourceCache=cache;await session.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/rerun-xr"),"never-disk",token.Token);while(session.Blobs.Get(id)==null)await session.ReceiveAsync(token.Token);Check(session.Blobs.Get(id)!.SequenceEqual(frame),"published exact original frame");Check(requests==(pass==1?0:1),"cache request count pass"+pass+" actual"+requests);Check(session.ResourceCacheHits==(pass==1?1:0),"cache hit counters");done.SetResult(true);await host;await cache.FlushAsync();}
   }
   // A checksum-valid, content-addressed but malformed typed payload must still miss and refetch.
   var bad=new byte[24];Encoding.ASCII.GetBytes("MESH").CopyTo(bad,0);var badId=ResourceContentId.Compute(bad);BitConverter.GetBytes(badId).CopyTo(bad,8);
   var catalog=new JArray(new JObject{["entity_idx"]=0,["entity_path"]="/imported"});
   var origin=new Uri($"ws://127.0.0.1:{port}/rerun-xr").GetComponents(UriComponents.SchemeAndServer|UriComponents.Path,UriFormat.UriEscaped);
   var badScope=new ResourceCacheScope(origin,"","","typed-invalid-original-store",catalog.ToString(Formatting.None),RerunXRSession.Protocol+"/content-v1/typed-readers-1/1/[]");
   Check(cache.TryStore(badScope,bad),"malformed typed seed");await cache.FlushAsync();
   var completed=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
   var typedHost=Task.Run(async()=>{
    using var socket=(await(await listener.GetContextAsync()).AcceptWebSocketAsync(null)).WebSocket;await Receive(socket,token.Token);
    await Send(socket,JObject.Parse("{type:'hello',minor:1,extensions:[],time_sync:{ts_client:0,ts_server:0}}"),token.Token);
    async Task Record(string name){await Send(socket,new JObject{["type"]="recording",["store_id"]=name,["entities"]=catalog.DeepClone(),["timelines"]=JArray.Parse("[{name:'frame',time_type:'sequence',range:[0,9]}]")},token.Token);}
    async Task Scene(ulong blob){await Send(socket,new JObject{["type"]="scene",["entities"]=new JArray(new JObject{["kind"]="mesh",["entity_idx"]=0,["view_id"]=0,["blob_ids"]=new JArray(blob)})},token.Token);}
    await Record("typed-invalid-original-store");await Task.Delay(30,token.Token);await Scene(badId);var requested=await Receive(socket,token.Token);Check(requested["blob_ids"]!.Select(value=>StrictJson.Unsigned64(value)).Contains(badId),"invalid typed disk frame was not refetched");
    await Record("new-source-after-invalid-cache");await Task.Delay(30,token.Token);await Scene(id);requested=await Receive(socket,token.Token);Check(requested["blob_ids"]!.Select(value=>StrictJson.Unsigned64(value)).Contains(id),"new source did not request its own resource");await socket.SendAsync(frame,WebSocketMessageType.Binary,true,token.Token);await completed.Task;
   });
   using(var session=new RerunXRSession()){session.ResourceCache=cache;await session.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/rerun-xr"),"never-disk",token.Token);while(session.Blobs.Get(id)==null){var receive=session.ReceiveAsync(token.Token);if(await Task.WhenAny(receive,typedHost)==typedHost)await typedHost;await receive;Check(session.Blobs.Get(badId)==null,"typed-invalid cached MESH became visible");}Check(session.ResourceCacheMisses>=1,"typed invalid disk path was not inspected");Check((string?)session.Recording!["store_id"]=="new-source-after-invalid-cache","source switch did not settle");completed.SetResult(true);await typedHost;}
   await cache.FlushAsync();Check(cache.TryRead(badScope,badId,out var removed),"invalid entry read");using(var lease=await removed)Check(lease==null,"typed invalid entry was not evicted");
  } finally{await cache.DisposeAsync();}
  Console.WriteLine("Session real-WebSocket reconnect/cache-without-further-network-frame/corruption/original-StoreID isolation/typed-validator/source-switch PASS");
 }
}
