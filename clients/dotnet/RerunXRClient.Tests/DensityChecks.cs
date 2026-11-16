using System.IO;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
static class DensityChecks
{
    public static void Run()
    {
        var definition=new TimelineDefinition{name="frame",range=new long[]{0,9},time_type="sequence"};
        static void Check(bool value){if(!value)throw new Exception("Density contract assertion failed");}
        void Reject(JObject value){try{_=TimelineDensity.Read(value,definition);}catch(InvalidDataException){return;}throw new Exception("Malformed timeline density accepted");}
        var valid=JObject.Parse("{timeline:'frame',bins:[{t0:0,t1:2,count:2},{t0:3,t1:5,count:0},{t0:6,t1:9,count:3}]}");
        var density=TimelineDensity.Read(valid,definition);Check(density.TotalCount==5&&density.Bins[1].Count==0&&density.Bounds.End==9);
        var extremes=new JObject{["timeline"]="frame",["bins"]=new JArray(new JObject{["t0"]=long.MinValue,["t1"]=-1,["count"]=1},new JObject{["t0"]=0,["t1"]=long.MaxValue,["count"]=2})};
        var full=TimelineDensity.Read(extremes,definition);Check(full.Bounds.Start==long.MinValue&&full.Bounds.End==long.MaxValue&&full.TotalCount==3);
        foreach(var mutate in new Action<JObject>[] {
            v=>v["timeline"]="unknown",v=>v["bins"]=new JArray(),v=>v["bins"]![1]!["t0"]=2,
            v=>v["bins"]![1]!["t0"]=4,v=>v["bins"]![0]!["count"]=-1,v=>v["bins"]![0]!["count"]=1.5,
            v=>v["bins"]![0]!["t1"]=-1,v=>v["bins"]![0]!["t0"]="0",v=>v["bins"]![0]!["count"]=ulong.MaxValue })
        {var bad=(JObject)valid.DeepClone();mutate(bad);Reject(bad);}
        var excessive=new JObject{["timeline"]="frame",["bins"]=new JArray(Enumerable.Range(0,TimelineDensity.MaxBins+1).Select(i=>new JObject{["t0"]=i,["t1"]=i,["count"]=0}))};Reject(excessive);
        SessionFlow().GetAwaiter().GetResult();
        Console.WriteLine("PASS: density inclusive i64 bounds, zero gaps, exact counts and malformed/oversized bins");
    }
    static async Task SessionFlow()
    {
        using var portReservation=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);portReservation.Start();
        var port=((System.Net.IPEndPoint)portReservation.LocalEndpoint).Port;portReservation.Stop();
        using var listener=new System.Net.HttpListener();listener.Prefixes.Add($"http://127.0.0.1:{port}/");listener.Start();
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var server=Task.Run(async ()=> {
            var context=await listener.GetContextAsync();using var socket=(await context.AcceptWebSocketAsync(null)).WebSocket;
            var request=new byte[4096];await socket.ReceiveAsync(request,deadline.Token);
            foreach(var message in new[]{
                "{type:'hello',minor:1,extensions:['timeline_density'],time_sync:{ts_client:0,ts_server:0}}",
                "{type:'recording',store_id:'first',timelines:[{name:'frame',time_type:'sequence',range:[0,9]}]}",
                "{type:'timeline_density',timeline:'frame',bins:[{t0:0,t1:9,count:2}]}",
                "{type:'timeline_density',timeline:'frame',bins:[{t0:0,t1:19,count:3}]}",
                "{type:'timeline_density',timeline:'frame',bins:[{t0:0,t1:9,count:1},{t0:9,t1:19,count:1}]}",
                "{type:'recording',store_id:'second',timelines:[{name:'frame',time_type:'sequence',range:[100,109]}]}",
                "{type:'timeline_density',timeline:'frame',bins:[{t0:100,t1:109,count:1}]}"})
            {
                var bytes=System.Text.Encoding.UTF8.GetBytes(JObject.Parse(message).ToString(Newtonsoft.Json.Formatting.None)+"\n");
                await socket.SendAsync(bytes,System.Net.WebSockets.WebSocketMessageType.Text,true,deadline.Token);
            }
        });
        using var session=new RerunXRSession();await session.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/rerun-xr"),"density-session-regression",deadline.Token);
        await session.ReceiveAsync(deadline.Token);await session.ReceiveAsync(deadline.Token);await session.ReceiveAsync(deadline.Token);
        if(session.Densities["frame"].TotalCount!=2)throw new Exception("Session did not retain density");
        await session.ReceiveAsync(deadline.Token);
        if(session.Timelines.Single().range[1]!=19)throw new Exception("Source density range growth did not update timeline bounds");
        var previous=session.Densities["frame"];var revision=session.DensityRevision;var rejected=false;
        try{await session.ReceiveAsync(deadline.Token);}catch(InvalidDataException){rejected=true;}
        if(!rejected||!ReferenceEquals(previous,session.Densities["frame"])||revision!=session.DensityRevision)throw new Exception("Malformed replacement changed live density");
        await session.ReceiveAsync(deadline.Token);
        if(session.Densities.Count!=0)throw new Exception("Source switch retained another recording's density");
        await session.ReceiveAsync(deadline.Token);
        if(session.Densities["frame"].TotalCount!=1||session.Densities["frame"].Bounds.Start!=100)throw new Exception("New source density did not replace namespace");
        await server;Console.WriteLine("PASS: live density negotiation, range growth, atomic malformed replacement and source isolation");
    }

}
