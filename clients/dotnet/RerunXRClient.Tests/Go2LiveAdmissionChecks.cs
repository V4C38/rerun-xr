using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;

internal static class Go2LiveAdmissionChecks
{
    static void Need(bool condition,string reason){if(!condition)throw new InvalidOperationException(reason);}
    sealed class Peer:IDisposable
    {
        readonly HttpListener listener=new();
        readonly CancellationTokenSource lifetime=new(TimeSpan.FromSeconds(20));
        public readonly RerunXRSession Session=new();
        WebSocket socket=null!;ulong barrier=700;
        public static async Task<Peer> Open(bool go2=true,bool live=true)
        {
            var peer=new Peer();using var reservation=new TcpListener(IPAddress.Loopback,0);reservation.Start();
            int port=((IPEndPoint)reservation.LocalEndpoint).Port;reservation.Stop();
            peer.listener.Prefixes.Add($"http://127.0.0.1:{port}/");peer.listener.Start();
            var accept=Task.Run(async()=>{peer.socket=(await (await peer.listener.GetContextAsync()).AcceptWebSocketAsync(null)).WebSocket;return await peer.Read();});
            await peer.Session.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/rerun-xr"),"go2-admission-loopback-token",peer.lifetime.Token);
            var request=await accept;Need((string?)request["type"]=="hello_request","Production session did not authenticate first");
            var extensions=new JArray();if(go2)extensions.Add("go2_demo");if(live)extensions.Add("live");
            await peer.Emit(new JObject{{"type","hello"},{"minor",1},{"extensions",extensions},{"time_sync",new JObject{{"ts_client",peer.Session.Now},{"ts_server",peer.Session.Now}}}});
            return peer;
        }
        public async Task Emit(JObject value)
        {
            byte[] bytes=Encoding.UTF8.GetBytes(value.ToString(Formatting.None)+"\n");
            await socket.SendAsync(bytes,WebSocketMessageType.Text,true,lifetime.Token);
            Need(await Session.ReceiveAsync(lifetime.Token)==(string?)value["type"],"Unexpected production control ordering");
        }
        async Task<JObject> Read()
        {
            using var data=new MemoryStream();var buffer=new byte[16384];WebSocketReceiveResult record;
            do{record=await socket.ReceiveAsync(buffer,lifetime.Token);Need(record.MessageType==WebSocketMessageType.Text,"Expected JSON command");data.Write(buffer,0,record.Count);}while(!record.EndOfMessage);
            return JObject.Parse(Encoding.UTF8.GetString(data.ToArray()));
        }
        // A valid read-only resource request fences sends without time-based absence assertions.
        public async Task<List<JObject>> Drain()
        {
            ulong id=++barrier;await Session.SendAsync(new{type="blob_request",blob_ids=new[]{id}},lifetime.Token);
            var commands=new List<JObject>();
            while(true){var command=await Read();if((string?)command["type"]=="blob_request"&&(ulong?)command["blob_ids"]?[0]==id)return commands;commands.Add(command);}
        }
        public void Dispose(){Session.Dispose();socket?.Dispose();listener.Close();lifetime.Dispose();}
    }
    static JObject Recording(string store="robot",bool live=true)=>new(){["type"]="recording",["store_id"]=store,["source_id"]=live?"live":JValue.CreateNull(),["application_id"]="dimos",["history_truncated"]=false,["timelines"]=new JArray(new JObject{["name"]="log_time",["time_type"]="temporal",["range"]=new JArray(100,200),["playback_rate"]=30})};
    static JObject Time(string mode="paused",long cursor=100)=>new(){["type"]="time",["timeline"]="log_time",["t"]=cursor,["mode"]=mode,["speed"]=1,["ts_server"]=0};
    static JObject State(ulong generation=1,string store="robot",bool ready=true,string timeline="log_time")=>new(){["type"]="go2_state",["source_generation"]=generation,["store_id"]=store,["timeline"]=timeline,["ready"]=ready,["reason"]=ready?JValue.CreateNull():"Waiting for live data",["motion_phase"]="stationary",["reacquisition_generation"]=1,["outline_eligible"]=true,["backend"]=new JObject()};
    static void FollowOnly(List<JObject> commands,string context)
    {
        Need(commands.Count==1,context+": expected exactly one initial follow, got "+string.Join(",",commands.Select(c=>c.ToString(Formatting.None))));
        Need(JToken.DeepEquals(commands[0],new JObject{{"type","time_request"},{"mode","follow_live"}}),context+": follow command invented a seek, goal or Stop");
    }
    public static async Task Run()
    {
        foreach(bool stateFirst in new[]{false,true})
        {
            using var peer=await Peer.Open();
            await peer.Session.SendAsync(new{type="subscribe_request",views=new[]{0}},CancellationToken.None);
            var subscription=await peer.Drain();Need(subscription.Count==1&&(string?)subscription[0]["type"]=="subscribe_request","Initial Go2 subscription sent a global Stop");
            if(stateFirst)await peer.Emit(State());
            await peer.Emit(Recording());await peer.Emit(Time());
            if(!stateFirst)await peer.Emit(State());
            FollowOnly(await peer.Drain(),stateFirst?"state before recording":"recording before state");
            Need(peer.Session.Timeline.Current.mode=="paused","Initial request optimistically fabricated a live clock");
            await peer.Emit(State());await peer.Emit(State());Need((await peer.Drain()).Count==0,"Repeated Ready replayed initial admission");
            await peer.Emit(Time("follow_live"));
            await peer.Session.SendAsync(new{type="time_request",timeline="log_time",t=150,mode="paused"},CancellationToken.None);
            var seek=await peer.Drain();Need(seek.Count==1&&(string?)seek[0]["type"]=="time_request"&&(long?)seek[0]["t"]==150,"Passive seek sent global Stop or extra control");
            await peer.Emit(Time("paused",150));await peer.Emit(State());Need((await peer.Drain()).Count==0,"Manual pause/seek was silently forced back to live");
            await peer.Emit(State(2,"next"));Need((await peer.Drain()).Count==0,"New Go2 binding followed the old recording");
            await peer.Emit(Recording("next"));await peer.Emit(Time());await peer.Emit(State(2,"next"));FollowOnly(await peer.Drain(),"new bound recording");
            await peer.Emit(State(1));Need((await peer.Drain()).Count==0,"Stale generation replayed live admission");
        }
        foreach(var invalid in new[]{State(ready:false),State(store:"other"),State(timeline:"unbound-frame")})
        {
            using var peer=await Peer.Open();await peer.Emit(Recording());await peer.Emit(Time());await peer.Emit(invalid);Need((await peer.Drain()).Count==0,"Unready or mismatched source/frame automatically followed");
        }
        using(var peer=await Peer.Open())
        {
            await peer.Emit(Recording(live:false));await peer.Emit(Time());await peer.Emit(State());Need((await peer.Drain()).Count==0,"Finite recording was admitted as live");
        }
        using(var peer=await Peer.Open(go2:false))
        {
            await peer.Emit(Recording());await peer.Emit(Time());Need((await peer.Drain()).Count==0,"Ordinary live/replay connection silently enabled follow-live");
        }
        using(var peer=await Peer.Open(live:false))
        {
            await peer.Emit(Recording());await peer.Emit(Time());await peer.Emit(State());Need((await peer.Drain()).Count==0,"Unnegotiated live capability accepted automatic follow");
        }
        Console.WriteLine("PASS: production Go2 live admission follows once across metadata order/generation changes, preserves explicit seeks and emits no global Stop for passive view intents");
    }
}
