using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using Newtonsoft.Json.Linq;
using RerunXR.Client;

static class VideoPlaybackChecks
{
    static void Check(bool value,string why){if(!value)throw new Exception(why);}
    static void Reject(Action action,string why){try{action();}catch(InvalidDataException){return;}throw new Exception(why);}
    const long Epoch=1_777_436_785_302_221_001;
    static JObject Config(uint id=9,uint view=3)=>JObject.Parse($$"""{"type":"video_stream","stream_id":{{id}},"entity_idx":7,"view_id":{{view}},"codec":"h264","width":1920,"height":1200,"timescale":1000000000,"pts_origin":{{Epoch}},"target_pts":{{Epoch+3_000_000_000}},"csd0":[0,0,1,103],"csd1":"AAABaA==","color_matrix":"unspecified","full_range":null} """);
    static byte[] Packet(uint id,uint ordinal,long pts,bool key=true,int length=4,byte codec=0,ushort minor=1)
    {
        var bytes=new byte[40+length];Encoding.ASCII.GetBytes("VSMP").CopyTo(bytes,0);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4),minor);BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(8),((ulong)id<<32)|ordinal);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16),7);BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(20),(uint)(16+length));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(24),id);bytes[28]=codec;bytes[29]=key?(byte)1:(byte)0;
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(32),pts);return bytes;
    }
    public static void Run()
    {
        var goldens=JObject.Parse(File.ReadAllText("tests/fixtures/video-streams/goldens.json"));
        foreach(var valid in goldens["valid"]!){var sample=new VideoSample(Convert.FromHexString((string)valid["frame_hex"]!));Check((byte)sample.Codec==(int)valid["codec"]!&&sample.Pts==long.Parse((string)valid["pts"]!,System.Globalization.CultureInfo.InvariantCulture),"Independent VSMP golden mismatch");}
        foreach(var invalid in goldens["invalid"]!)Reject(()=>new VideoSample(Convert.FromHexString((string)invalid["frame_hex"]!)),"Malformed independent VSMP golden accepted");
        var rates=new SceneState();rates.Apply(new SceneSnapshot {class_rates=new JObject {{"video_transcoded",5}}});
        Check(rates.ClassRates["video_transcoded"]==5,"Transcoded class cap missing");
        Reject(()=>rates.Apply(new SceneSnapshot {class_rates=new JObject {{"video_transcoded",6}}}),"Invalid transcoded class cap accepted");
        Check(rates.ClassRates["video_transcoded"]==5,"Failed rate transaction replaced cap");
        var config=VideoStreamConfiguration.Read(Config());
        Check(config.DecoderMicroseconds(Epoch+1001)==1&&config.DecoderMicroseconds(Epoch-1001)==-1,"Relative nanoseconds lost epoch precision");
        Check(config.Csd0.SequenceEqual(new byte[]{0,0,1,103})&&config.Csd1.SequenceEqual(new byte[]{0,0,1,104}),"Codec configuration transport wrong");
        var sequence=Config();sequence["timescale"]=0;var seq=VideoStreamConfiguration.Read(sequence);Check(seq.DecoderMicroseconds(Epoch+17)==17,"Sequence ticks fabricated FPS");
        var native=Config();native["timescale"]=90000;var clock=VideoStreamConfiguration.Read(native);Check(clock.DecoderMicroseconds(Epoch+90001)==1000011,"MP4 native tick rational rounding wrong");
        foreach(var mutate in new Action<JObject>[] {v=>v["stream_id"]=0,v=>v["stream_id"]=4294967296UL,v=>v["timescale"]=1.0,v=>v["timescale"]=1000000000001UL,v=>v["pts_origin"]=1.5,v=>v["target_pts"]=JToken.Parse("9223372036854775808"),v=>v["width"]=0,v=>v["height"]=16385,v=>v["csd0"]=new JArray(-1),v=>v["csd1"]="?",v=>v["full_range"]=1,v=>v["color_matrix"]="bt2020",v=>v["codec"]="mpeg4",v=>v["codec"]=new JObject(),v=>v["color_matrix"]=new JArray(1)})
        {var invalid=Config();mutate(invalid);Reject(()=>VideoStreamConfiguration.Read(invalid),"Malformed video configuration accepted");}
        for(byte codec=0;codec<5;codec++)
        {
            var sample=new VideoSample(Packet(9,1,long.MinValue+17,codec:codec));Check((byte)sample.Codec==codec&&sample.Pts==long.MinValue+17,"VSMP codec/source PTS changed");
            if(codec>=3)Reject(()=>new VideoSample(Packet(9,1,0,codec:codec,minor:0)),"VP8/9 accepted with minor0");
        }
        var playback=new VideoPlayback();
        Reject(()=>playback.Receive(new VideoSample(Packet(9,1,Epoch))),"Video sample accepted before configuration");
        playback.Configure(config,1);
        Reject(()=>playback.Receive(new VideoSample(Packet(9,1,Epoch,key:false))),"Non-keyframe generation accepted");
        for(uint ordinal=1;ordinal<=32;ordinal++)Check(playback.Receive(new VideoSample(Packet(9,ordinal,Epoch+ordinal))),"Expected active sample missing");
        Reject(()=>playback.Receive(new VideoSample(Packet(9,33,Epoch))),"Credit window overflow accepted");
        Check(!playback.Acknowledge(9,((ulong)9<<32)|1),"Credit released before decoder took input");
        var peeked=playback.TryPeek(9,out var peek);var took=playback.TryTake(9,out var taken);
        Check(peeked&&took&&ReferenceEquals(peek,taken),"Input changed between peek/take");
        Check(playback.Acknowledge(9,taken!.Header.BlobId)&&!playback.Acknowledge(9,taken.Header.BlobId),"Duplicate ACK inflated credits");
        Reject(()=>playback.Receive(new VideoSample(Packet(9,1,Epoch))),"Replayed ACKed sample accepted");
        Check(playback.Receive(new VideoSample(Packet(9,33,Epoch))),"Consumed credit not renewed");
        var replacement=VideoStreamConfiguration.Read(Config(10,8));Check(playback.Configure(replacement,1)==9&&playback.Count==1,"Multiple views allocated multiple source decoders");
        Check(!playback.Receive(new VideoSample(Packet(9,34,Epoch))),"Cancelled generation entered replacement queue");
        Reject(()=>playback.Configure(config,1),"Old stream id reused");
        Check(playback.End(10)&&!playback.End(10)&&playback.IsEnded(10)&&playback.IsDrained(10),"Empty final decoder not flushable");
        Reject(()=>playback.Receive(new VideoSample(Packet(10,1,Epoch))),"Input accepted after EOF");
        playback.StopAll();Check(playback.Count==0,"Source change retained queues");
        var wide=new VideoPlayback();var wideConfig=VideoStreamConfiguration.Read(Config(uint.MaxValue));wide.Configure(wideConfig,1);
        var wideSample=new VideoSample(Packet(uint.MaxValue,1,long.MaxValue));Check(wide.Receive(wideSample)&&wide.TryTake(uint.MaxValue,out _)&&wide.Acknowledge(uint.MaxValue,((ulong)uint.MaxValue<<32)|1),"Full uint32 generation/u64 sample credit precision lost");
        var bounded=new VideoPlayback();bounded.Configure(config,1);
        for(uint i=1;i<=3;i++)bounded.Receive(new VideoSample(Packet(9,i,Epoch,length:2*1024*1024)));
        Reject(()=>bounded.Receive(new VideoSample(Packet(9,4,Epoch,length:2*1024*1024))),"Byte credit exceeded despite available sample slots");
        Loopback().GetAwaiter().GetResult();
        RefusedNegotiation(0,true,true).GetAwaiter().GetResult();
        RefusedNegotiation(1,false,true).GetAwaiter().GetResult();
        RefusedNegotiation(1,true,false).GetAwaiter().GetResult();
        Console.WriteLine("PASS: video native PTS, codec negotiation, shared-source epochs, stale cancellation, bounded credits and real WebSocket ACK/EOF controls");
    }
    static async Task<byte[]> Read(WebSocket socket,CancellationToken token)
    {
        using var stream=new MemoryStream();var buffer=new byte[4096];WebSocketReceiveResult result;
        do{result=await socket.ReceiveAsync(new ArraySegment<byte>(buffer),token);stream.Write(buffer,0,result.Count);}while(!result.EndOfMessage);return stream.ToArray();
    }
    static async Task RefusedNegotiation(int minor,bool extension,bool decoder)
    {
        using var reservation=new TcpListener(IPAddress.Loopback,0);reservation.Start();var port=((IPEndPoint)reservation.LocalEndpoint).Port;reservation.Stop();
        using var listener=new HttpListener();listener.Prefixes.Add($"http://127.0.0.1:{port}/");listener.Start();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var server=Task.Run(async()=>{
            var context=await listener.GetContextAsync();using var socket=(await context.AcceptWebSocketAsync(null)).WebSocket;_=await Read(socket,deadline.Token);
            var hello=new JObject { ["type"]="hello",["minor"]=minor,["extensions"]=extension?new JArray("video_streams"):new JArray(),["time_sync"]=new JObject{["ts_client"]=0,["ts_server"]=0} };
            foreach(var control in new[]{hello,Config()})await socket.SendAsync(Encoding.UTF8.GetBytes(control.ToString(Newtonsoft.Json.Formatting.None)+"\n"),WebSocketMessageType.Text,true,deadline.Token);
        });
        using var session=new RerunXRSession {VideoDecoderCodecs=decoder?new[]{"h264"}:Array.Empty<string>(),MaxVideoPixels=2_304_000};
        await session.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/rerun-xr"),"video-refusal",deadline.Token);await session.ReceiveAsync(deadline.Token);
        var rejected=false;try{await session.ReceiveAsync(deadline.Token);}catch(InvalidDataException){rejected=true;}
        Check(rejected&&session.Videos.Count==0,"Unnegotiated decoder generation published");await server;
    }
    static async Task Loopback()
    {
        using var reservation=new TcpListener(IPAddress.Loopback,0);reservation.Start();var port=((IPEndPoint)reservation.LocalEndpoint).Port;reservation.Stop();
        using var listener=new HttpListener();listener.Prefixes.Add($"http://127.0.0.1:{port}/");listener.Start();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var server=Task.Run(async()=>{
            var context=await listener.GetContextAsync();using var socket=(await context.AcceptWebSocketAsync(null)).WebSocket;
            var hello=JObject.Parse(Encoding.UTF8.GetString(await Read(socket,deadline.Token)));
            Check(hello["extensions"]!.Values<string>().Contains("video_streams")&&hello["decoders"]!.Values<string>().SequenceEqual(new[]{"h264"}),"Video negotiation not sent");
            async Task Control(JObject value)=>await socket.SendAsync(Encoding.UTF8.GetBytes(value.ToString(Newtonsoft.Json.Formatting.None)+"\n"),WebSocketMessageType.Text,true,deadline.Token);
            await Control(JObject.Parse("{type:'hello',minor:1,extensions:['video_streams'],time_sync:{ts_client:0,ts_server:0}}"));await Control(Config());
            await socket.SendAsync(Packet(9,1,Epoch),WebSocketMessageType.Binary,true,deadline.Token);
            var failed=JObject.Parse(Encoding.UTF8.GetString(await Read(socket,deadline.Token)));
            Check((string?)failed["type"]=="video_failed"&&(uint?)failed["stream_id"]==9&&(uint?)failed["entity_idx"]==7&&(string?)failed["reason"]=="synthetic decoder failure","Decoder failure fallback request missing/corrupt");
            var ack=JObject.Parse(Encoding.UTF8.GetString(await Read(socket,deadline.Token)));
            Check((string?)ack["type"]=="video_ack"&&(uint?)ack["stream_id"]==9&&StrictJson.Unsigned64(ack["sample_id"])==((ulong)9<<32|1),"Decoder ACK missing/corrupt");
            await Control(JObject.Parse($$"""{"type":"video_target","stream_id":9,"target_pts":{{Epoch+17}}} """));
            await Control(JObject.Parse("{type:'video_end',stream_id:9}"));await Control(JObject.Parse("{type:'video_stop',stream_id:9}"));
            await socket.SendAsync(Packet(9,2,Epoch+33),WebSocketMessageType.Binary,true,deadline.Token);
        });
        using var session=new RerunXRSession {VideoDecoderCodecs=new[]{"h264"},MaxVideoPixels=2_304_000};
        var configured=0;var ended=0;var stopped=0;var samples=0;
        session.VideoConfigured+=_=>configured++;session.VideoEnded+=_=>ended++;session.VideoStopped+=_=>stopped++;session.VideoSampleAvailable+=_=>samples++;
        await session.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/rerun-xr"),"video-test",deadline.Token);
        await session.ReceiveAsync(deadline.Token);await session.ReceiveAsync(deadline.Token);await session.ReceiveAsync(deadline.Token);
        var available=session.Videos.TryTake(9,out var packet);
        Check(configured==1&&samples==1&&available,"Video controls did not reach active owner state");
        await session.ReportVideoFailureAsync(9,"synthetic decoder failure",deadline.Token);
        await session.ReportVideoFailureAsync(8,"stale decoder failure",deadline.Token); // Never sent.
        session.AcknowledgeVideoSample(9,packet!.Header.BlobId);await session.FlushVideoAcksAsync(deadline.Token);
        await session.ReceiveAsync(deadline.Token);Check(session.Videos.Get(9)!.TargetPts==Epoch+17,"Authoritative target lost precision");
        await session.ReceiveAsync(deadline.Token);await session.ReceiveAsync(deadline.Token);await session.ReceiveAsync(deadline.Token);
        Check(ended==1&&stopped==1&&samples==1&&session.Videos.Count==0,"Stale cancelled packet reached decoder");await server;
    }
}
