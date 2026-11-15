using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;

internal static class NullHitSessionChecks
{
    public static async Task Run()
    {
        using var reservation=new TcpListener(IPAddress.Loopback,0);reservation.Start();int port=((IPEndPoint)reservation.LocalEndpoint).Port;reservation.Stop();
        using var listener=new HttpListener();listener.Prefixes.Add($"http://127.0.0.1:{port}/");listener.Start();
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));var done=new TaskCompletionSource();
        var server=Task.Run(async()=>{
            using var socket=(await(await listener.GetContextAsync()).AcceptWebSocketAsync(null)).WebSocket;
            async Task<JObject> Read(){using var body=new MemoryStream();var data=new byte[16384];WebSocketReceiveResult result;do{result=await socket.ReceiveAsync(data,deadline.Token);body.Write(data,0,result.Count);}while(!result.EndOfMessage);return JObject.Parse(Encoding.UTF8.GetString(body.ToArray()));}
            async Task Send(JObject value){var bytes=Encoding.UTF8.GetBytes(value.ToString(Formatting.None)+"\n");await socket.SendAsync(bytes,WebSocketMessageType.Text,true,deadline.Token);}
            _=await Read();await Send(JObject.Parse("{type:'hello',minor:1,extensions:['selection'],time_sync:{ts_client:0,ts_server:0}}"));
            foreach(int n in new[]{1,2,3}){
                var request=await Read();if((string?)request["type"]!="select_request"||(ulong)request["request_id"]! !=(ulong)n||request["hit"]!.Type!=JTokenType.Null)throw new Exception("Inspection did not send explicit null hit");
                var response=JObject.Parse("{type:'selection',request_id:1,offer_id:null,view_id:2,entity_idx:3,entity_path:'/shared',space_origin:'/',timeline:'frame',t:25,hit:null,components:[],truncated:false,rate:null}");response["request_id"]=n;
                if(n==2)response["hit"]=42;
                if(n==3){response["offer_id"]=9;response["hit"]=JObject.Parse("{kind:'instance',primitive_index:0,pose_index:0,blob_id:7,pos:[0,0,0]}");}
                await Send(response);
            }
            await done.Task.WaitAsync(deadline.Token);
        });
        using var session=new RerunXRSession();await session.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/rerun-xr"),"test",deadline.Token);await session.ReceiveAsync(deadline.Token);
        int events=0;session.SelectionReceived+=value=>events++;
        await session.InspectAsync(1,new PresentationKey(2,3),"/shared",25,deadline.Token);await session.ReceiveAsync(deadline.Token);
        var valid=session.Selection;if(valid==null||valid.Hit!=null||valid.RequestId!=1||events!=1)throw new Exception("Real session rejected explicit null inspection hit");
        foreach(ulong n in new ulong[]{2,3}){
            await session.InspectAsync(n,new PresentationKey(2,3),"/shared",25,deadline.Token);
            try{await session.ReceiveAsync(deadline.Token);throw new Exception("Malformed or unnegotiated hit accepted");}catch(InvalidDataException){}
            if(!ReferenceEquals(session.Selection,valid)||events!=1)throw new Exception("Rejected hit partially replaced valid inspection");
        }
        done.SetResult();await server;
        Console.WriteLine("PASS real WebSocket session explicit-null inspection hit; malformed shape/unnegotiated instance reject atomically");
    }
}
