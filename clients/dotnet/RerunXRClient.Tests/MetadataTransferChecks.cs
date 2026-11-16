using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
internal static class MetadataTransferChecks
{
    static void Check(bool value,string reason){if(!value)throw new Exception(reason);}
    static void Reject(Action action){try{action();}catch(InvalidDataException){return;}throw new Exception("Malformed catalog transfer accepted");}
    const string Id="0123456789abcdef";
    static JObject Begin(int count)=>new JObject{["type"]="metadata_begin",["transfer_id"]=Id,["target"]="blueprint",["field"]="views",["count"]=count,["header"]=new JObject{["type"]="blueprint",["source"]="auto"}};
    static JObject Page(int offset,int count)=>new JObject{["type"]="metadata_rows",["transfer_id"]=Id,["offset"]=offset,["rows"]=new JArray(Enumerable.Range(offset,count).Select(id=>new JObject{["view_id"]=id,["class"]="TextDocument",["name"]="Original source "+id,["space_origin"]="/sources/"+id,["visible"]=id<2,["source_time"]=1700000000000000001L+id}))};
    static JObject End()=>new JObject{["type"]="metadata_end",["transfer_id"]=Id};
    public static void Run(){var transfer=new MetadataTransfer();Check(transfer.Accept(Begin(1025))==null,"Incomplete metadata published");Reject(()=>transfer.Accept(Page(1,1)));Reject(()=>transfer.Accept(End()));for(int offset=0;offset<1025;offset+=512)Check(transfer.Accept(Page(offset,Math.Min(512,1025-offset)))==null,"Partial catalog became visible");var complete=transfer.Accept(End())!;Check(!transfer.Pending&&complete["views"]!.Count()==1025&&(long)complete["views"]![1024]!["source_time"]! ==1700000000000001025L,"Catalog rows or exact source clock changed");Check(BlueprintLayout.Read(complete).Resolve().Count==2,"Metadata catalog created a panel per source row");Reject(()=>transfer.Accept(Begin(65537)));Reject(()=>transfer.Accept(Page(0,1)));transfer.Accept(Begin(1));var bad=Page(0,1);bad["rows"]![0]=42;Reject(()=>transfer.Accept(bad));transfer.Accept(Page(0,1));Check(transfer.Accept(End())!=null,"Rejected page partially mutated transfer");Loopback().GetAwaiter().GetResult();Console.WriteLine("PASS: bounded negotiated catalog pages, original IDs/i64 clocks, atomic metadata publication and actual WebSocket layout assembly");}
    static async Task Loopback(){using var reservation=new TcpListener(IPAddress.Loopback,0);reservation.Start();var port=((IPEndPoint)reservation.LocalEndpoint).Port;reservation.Stop();using var listener=new HttpListener();listener.Prefixes.Add($"http://127.0.0.1:{port}/");listener.Start();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));var done=new TaskCompletionSource();
        var server=Task.Run(async()=>{var context=await listener.GetContextAsync();var accepted=await context.AcceptWebSocketAsync(null);using var socket=accepted.WebSocket;var input=new byte[16384];await socket.ReceiveAsync(input,deadline.Token);async Task Send(JObject value){var bytes=Encoding.UTF8.GetBytes(value.ToString(Formatting.None)+"\n");await socket.SendAsync(bytes,WebSocketMessageType.Text,true,deadline.Token);}await Send(JObject.Parse("{type:'hello',extensions:['metadata_chunks'],time_sync:{ts_client:0,ts_server:0}}"));await Send(JObject.Parse("{type:'blueprint',source:'auto',views:[{view_id:77,class:'Spatial3D',name:'previous',space_origin:'/'}]}"));await Send(Begin(20));await Send(Page(0,10));await Send(Page(10,10));await Send(End());await done.Task;});
        using var session=new RerunXRSession();await session.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/rerun-xr"),"test",deadline.Token);await session.ReceiveAsync(deadline.Token);await session.ReceiveAsync(deadline.Token);var previous=session.Blueprint;for(int i=0;i<3;i++){await session.ReceiveAsync(deadline.Token);Check(ReferenceEquals(previous,session.Blueprint),"Partial source catalog replaced valid previous layout");}await session.ReceiveAsync(deadline.Token);Check(session.Layout!.Views.Count==20&&session.Layout.Resolve().Count==2,"Complete source catalog did not reach actual Session.Layout");done.SetResult();await server;
    }
}
