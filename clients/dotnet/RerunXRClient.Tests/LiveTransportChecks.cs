using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
internal static class LiveTransportChecks
{
    static void Check(bool value,string reason){if(!value)throw new Exception(reason);}
    public static void Run()=>RunAsync().GetAwaiter().GetResult();
    static async Task RunAsync()
    {
        using var reservation=new TcpListener(IPAddress.Loopback,0);reservation.Start();var port=((IPEndPoint)reservation.LocalEndpoint).Port;reservation.Stop();
        using var listener=new HttpListener();listener.Prefixes.Add($"http://127.0.0.1:{port}/");listener.Start();
        using var cancellation=new CancellationTokenSource(TimeSpan.FromSeconds(15));var token=cancellation.Token;
        var server=Task.Run(async ()=>{
            using var socket=(await (await listener.GetContextAsync()).AcceptWebSocketAsync(null)).WebSocket;
            var hello=JObject.Parse(Encoding.UTF8.GetString(await Read(socket,token)));Check(((JArray)hello["extensions"]!).Values<string>().Contains("live"),"Live extension not offered");
            await Send(socket,JObject.Parse("{\"type\":\"hello\",\"minor\":1,\"extensions\":[\"live\",\"video_streams\"],\"time_sync\":{\"ts_client\":0,\"ts_server\":0}}"),token);
            await Send(socket,JObject.Parse("{\"type\":\"recording\",\"store_id\":\"robot\",\"history_truncated\":false,\"timelines\":[{\"name\":\"frame\",\"time_type\":\"sequence\",\"range\":[0,10],\"playback_rate\":30}]}"),token);
            await Send(socket,JObject.Parse("{\"type\":\"video_stream\",\"stream_id\":1,\"entity_idx\":9,\"view_id\":0,\"codec\":\"h264\",\"width\":2,\"height\":2,\"timescale\":1000000000,\"pts_origin\":0,\"target_pts\":0,\"csd0\":[],\"csd1\":[]}"),token);
            await Send(socket,JObject.Parse("{\"type\":\"scene\",\"entities\":[{\"entity_idx\":7,\"view_id\":0,\"kind\":\"image\",\"blob_ids\":[44],\"params\":{\"resolution\":[1,1],\"opacity\":1,\"filter\":1}}]}"),token);
            var request=JObject.Parse(Encoding.UTF8.GetString(await Read(socket,token)));Check((string?)request["type"]=="blob_request","Image source not requested");
            await socket.SendAsync(Image(),WebSocketMessageType.Binary,true,token);
            await Send(socket,JObject.Parse("{\"type\":\"time\",\"timeline\":\"frame\",\"t\":10,\"mode\":\"follow_live\",\"speed\":1,\"ts_server\":0}"),token);
            await Send(socket,JObject.Parse("{\"type\":\"recording_update\",\"store_id\":\"robot\",\"revision\":1,\"history_truncated\":true,\"upstream_history_complete\":null,\"timelines\":[{\"name\":\"frame\",\"time_type\":\"sequence\",\"range\":[5,20],\"playback_rate\":30}]}"),token);
            await Send(socket,JObject.Parse("{\"type\":\"source_state\",\"source_id\":\"live\",\"revision\":1,\"state\":\"reconnecting\",\"transport_ready\":false,\"reason\":\"transport unavailable\",\"upstream_history_complete\":null}"),token);
            var follow=JObject.Parse(Encoding.UTF8.GetString(await Read(socket,token)));Check((string?)follow["mode"]=="paused","Explicit live exit missing");
        },token);
        using var session=new RerunXRSession();session.VideoDecoderCodecs=new[]{"h264"};var stopped=0;session.VideoStopped+=_=>stopped++;
        await session.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/rerun-xr"),"loopback-live-token",token);
        foreach(var expected in new[]{"hello","recording","video_stream","scene","IMG ","time"})Check(await session.ReceiveAsync(token)==expected,"Unexpected live setup control");
        var scene=session.Scene.Entities.Values.Single();var image=session.Blobs.Get(44);var video=session.Videos.Get(1);
        Check(await session.ReceiveAsync(token)=="recording_update","Live metadata missing");Check(session.Timelines[0].Bounds.Start==5&&session.Timelines[0].Bounds.End==20,"Retained range not updated");
        Check(ReferenceEquals(scene,session.Scene.Entities.Values.Single())&&ReferenceEquals(image,session.Blobs.Get(44))&&ReferenceEquals(video,session.Videos.Get(1))&&stopped==0,"Metadata reset visible scene/blob/decoder");
        Check(session.Timeline.Current.mode=="follow_live"&&session.Timeline.Cursor(500,false)==10,"Live metadata changed/extrapolated cursor");
        Check(await session.ReceiveAsync(token)=="source_state","Source lifecycle missing");Check(session.LiveSources.Sources["live"].Phase==LiveSourcePhase.Reconnecting&&session.Scene.Entities.Count==1,"Reconnect discarded visible data");
        await session.SetFollowLiveAsync(false,token);Check(session.Timeline.Current.mode=="follow_live","Request optimistically changed authoritative cursor");await server;
        Console.WriteLine("PASS: actual WebSocket live metadata/reconnect retain scene, blob and native video configuration; explicit follow request stays authoritative");
    }
    static Task Send(WebSocket socket,JObject message,CancellationToken token)=>socket.SendAsync(Encoding.UTF8.GetBytes(message.ToString(Newtonsoft.Json.Formatting.None)+"\n"),WebSocketMessageType.Text,true,token);
    static async Task<byte[]> Read(WebSocket socket,CancellationToken token){using var bytes=new MemoryStream();var buffer=new byte[4096];WebSocketReceiveResult result;do{result=await socket.ReceiveAsync(buffer,token);bytes.Write(buffer,0,result.Count);}while(!result.EndOfMessage);return bytes.ToArray();}
    static byte[] Image(){using var bytes=new MemoryStream();using var writer=new BinaryWriter(bytes);writer.Write(Encoding.ASCII.GetBytes("IMG "));writer.Write((ushort)1);writer.Write((ushort)0);writer.Write(44UL);writer.Write(7U);writer.Write(12U);writer.Write((ushort)1);writer.Write((ushort)1);writer.Write((byte)4);writer.Write((byte)1);writer.Write((ushort)0);writer.Write(new byte[]{37,90,128,255});return bytes.ToArray();}
}
