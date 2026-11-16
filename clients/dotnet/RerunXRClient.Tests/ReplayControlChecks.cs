using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using Newtonsoft.Json.Linq;
using RerunXR.Client;

static class ReplayControlChecks
{
    static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    static async Task Reject<T>(Func<Task> action)where T:Exception{try{await action();}catch(T){return;}throw new Exception("Invalid typed replay command accepted");}
    static async Task<JObject> Read(WebSocket socket,CancellationToken ct)
    {
        using var stream=new MemoryStream();var buffer=new byte[4096];WebSocketReceiveResult result;
        do{result=await socket.ReceiveAsync(buffer,ct);stream.Write(buffer,0,result.Count);Check(stream.Length<=16384,"Unbounded test control");}while(!result.EndOfMessage);
        return JObject.Parse(Encoding.UTF8.GetString(stream.ToArray()));
    }
    public static async Task Run()
    {
        using var reserve=new TcpListener(IPAddress.Loopback,0);reserve.Start();int port=((IPEndPoint)reserve.LocalEndpoint).Port;reserve.Stop();
        using var listener=new HttpListener();listener.Prefixes.Add($"http://127.0.0.1:{port}/");listener.Start();using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var server=Task.Run(async()=>{
            using var socket=(await(await listener.GetContextAsync()).AcceptWebSocketAsync(null)).WebSocket;
            _=await Read(socket,timeout.Token);
            async Task Send(string value)=>await socket.SendAsync(Encoding.UTF8.GetBytes(value+"\n"),WebSocketMessageType.Text,true,timeout.Token);
            await Send("{\"type\":\"hello\",\"minor\":1,\"extensions\":[\"splats\"],\"time_sync\":{\"ts_client\":0,\"ts_server\":0}}");
            await Send("{\"type\":\"recordings\",\"recordings\":[{\"store_id\":\"Recording:A\",\"name\":\"A\",\"source\":\"snapshot\",\"state\":\"ready\"},{\"store_id\":\"Recording:B\",\"name\":\"B\",\"source\":\"snapshot\",\"state\":\"loading\"}]}");
            await Send("{\"type\":\"recording\",\"store_id\":\"Recording:A\",\"timelines\":[{\"name\":\"replay\",\"range\":[9007199254740993,9007199254741093],\"time_type\":\"sequence\",\"playback_rate\":30}]}");
            await Send("{\"type\":\"time\",\"timeline\":\"replay\",\"t\":9007199254741093,\"mode\":\"paused\",\"speed\":2,\"ts_server\":0}");
            foreach(double speed in new[]{.5,1.0,2.0,3.0,5.0,10.0})
            {
                var rate=await Read(socket,timeout.Token);
                Check((string?)rate["type"]=="time_request"&&(double?)rate["speed"]==speed&&rate["mode"]==null,"Playback speed numeric wire changed");
            }
            var rates=await Read(socket,timeout.Token);Check((string?)rates["type"]=="budget_request"&&(int?)rates["rates"]?["points"]==7&&(int?)rates["rates"]?["graphs"]==5,"Typed class rates changed on wire");
            var count=await Read(socket,timeout.Token);Check((int?)count["budgets"]?["max_splats"]==1234&&count["budgets"]?["max_splat_sh_degree"]==null,"Splat count altered degree");
            var degree=await Read(socket,timeout.Token);Check((int?)degree["budgets"]?["max_splat_sh_degree"]==2&&degree["budgets"]?["max_splats"]==null,"Splat degree altered density");
            var recording=await Read(socket,timeout.Token);Check((string?)recording["type"]=="recording_request"&&(string?)recording["store_id"]=="Recording:A","Typed recording selection changed identity");
            var restart=await Read(socket,timeout.Token);Check((string?)restart["type"]=="time_request"&&(string?)restart["timeline"]=="replay"&&(long?)restart["t"]==9007199254740993&&(string?)restart["mode"]=="playing"&&restart["speed"]==null,"End Play failed atomic exact-clock host seek/restart or overwrote playback speed");
        });
        using var session=new RerunXRSession();await session.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/rerun-xr"),"typed-replay-test-token",timeout.Token);await session.ReceiveAsync(timeout.Token);await session.ReceiveAsync(timeout.Token);await session.ReceiveAsync(timeout.Token);await session.ReceiveAsync(timeout.Token);
        Check(session.SupportsDynamicQuality,"Host quality capability missing");
        await Reject<ArgumentException>(()=>session.SetClassRatesAsync(new Dictionary<string,int>(),default));
        foreach(var item in new[]{("graphs",6),("volumes",3),("points",0),("unknown",1)})await Reject<ArgumentOutOfRangeException>(()=>session.SetClassRatesAsync(new Dictionary<string,int>{{item.Item1,item.Item2}},default));
        await Reject<ArgumentOutOfRangeException>(()=>session.SetSplatQualityAsync(null,null,default));await Reject<ArgumentOutOfRangeException>(()=>session.SetSplatQualityAsync(0,null,default));await Reject<ArgumentOutOfRangeException>(()=>session.SetSplatQualityAsync(null,4,default));
        await Reject<ArgumentException>(()=>session.SelectRecordingAsync("Recording:B",default));await Reject<ArgumentException>(()=>session.SelectRecordingAsync("unknown",default));
        using var canceled=new CancellationTokenSource();canceled.Cancel();await Reject<OperationCanceledException>(()=>session.SelectRecordingAsync("Recording:A",canceled.Token));
        foreach(double speed in new[]{double.NaN,double.PositiveInfinity,0,.75,4,16})await Reject<ArgumentOutOfRangeException>(()=>session.SetSpeedAsync(speed,default));
        foreach(double speed in new[]{.5,1.0,2.0,3.0,5.0,10.0})await session.SetSpeedAsync(speed,timeout.Token);
        var mutable=new Dictionary<string,int>{{"points",7},{"graphs",5}};var sent=session.SetClassRatesAsync(mutable,timeout.Token);mutable["points"]=1;await sent;
        await session.SetSplatQualityAsync(1234,null,timeout.Token);await session.SetSplatQualityAsync(null,2,timeout.Token);await session.SelectRecordingAsync("Recording:A",timeout.Token);await session.SetPlayingAsync(true,timeout.Token);await server;
        Console.WriteLine("PASS: typed replay quality/recording controls validate before send, own mutable inputs and preserve exact real WebSocket requests");
    }
}
