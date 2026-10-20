#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client
{
    /// <summary>Single-reader session. Receive on the owning synchronization context before reading Scene/Blobs.</summary>
    public sealed class RerunXRSession : IDisposable
    {
        public const string Protocol = "rerun-xr/1";
        readonly ClientWebSocket socket = new ClientWebSocket();
        readonly SemaphoreSlim sender = new SemaphoreSlim(1, 1);
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly double epoch = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        public SceneState Scene { get; } = new SceneState();
        public BlobCache Blobs { get; }
        public TimelineView Timeline { get; } = new TimelineView();
        public JObject? Hello { get; private set; }
        public JObject? Recording { get; private set; }
        public JObject? Blueprint { get; private set; }
        public JArray Recordings { get; private set; } = new JArray();
        public IReadOnlyList<TimelineDefinition> Timelines { get; private set; } = Array.Empty<TimelineDefinition>();
        public IReadOnlyList<uint> SubscribedViews { get; private set; } = new uint[] { 0 };
        public long SceneRevision { get; private set; }
        public TimelineDefinition? ActiveTimeline => Timelines.FirstOrDefault(t => t.name == Timeline.Current.timeline);
        public double Now => epoch + clock.Elapsed.TotalSeconds;
        public RerunXRSession(long blobBudget = 256 * 1024 * 1024) { Blobs = new BlobCache(blobBudget); }
        public async Task ConnectAsync(Uri endpoint, string token, CancellationToken cancellation)
        {
            if (endpoint.Scheme != "ws" && endpoint.Scheme != "wss") throw new ArgumentException("Expected WebSocket URI");
            await socket.ConnectAsync(endpoint, cancellation);
            await SendAsync(new { type = "hello_request", protocol = Protocol, token, ts_client = Now,
                client = new { device = "local_development", app_version = "0.1.0", renderer = "unity" },
                extensions = new[] { "entity_attachments" }, rates = new { points = 10 }, min_rates = 1, budgets = new { max_points = 8000000 }, decoders = Array.Empty<string>() }, cancellation);
        }
        public async Task SendAsync(object message, CancellationToken cancellation)
        {
            var bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(message) + "\n");
            await sender.WaitAsync(cancellation);
            try { await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, cancellation); }
            finally { sender.Release(); }
        }
        public async Task<string> ReceiveAsync(CancellationToken cancellation)
        {
            using var stream = new MemoryStream();
            var buffer = new byte[16 * 1024]; WebSocketReceiveResult received;
            WebSocketMessageType? kind = null;
            do
            {
                received = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellation);
                if (received.MessageType == WebSocketMessageType.Close) throw new EndOfStreamException("Server closed the session");
                if (kind.HasValue && kind.Value != received.MessageType) throw new InvalidDataException("Mixed WebSocket message types");
                kind = received.MessageType;
                if (stream.Length + received.Count > BinaryHeader.Size + BinaryHeader.MaxPayload) throw new InvalidDataException("Message exceeds session limit");
                stream.Write(buffer, 0, received.Count);
            } while (!received.EndOfMessage);
            var bytes = stream.ToArray();
            if (kind == WebSocketMessageType.Binary)
            {
                var header = BinaryHeader.Read(bytes);
                switch (header.FourCC)
                {
                    case "PNTS": _ = new PointTile(bytes); break;
                    case "LINE": _ = new LineTile(bytes); break;
                    case "MESH": _ = new MeshTile(bytes); break;
                    case "DPTH": _ = new DepthTile(bytes); break;
                    case "INST": _ = new InstanceTile(bytes); break;
                    case "POSE": _ = new PoseTile(bytes); break;
                    case "SERS": _ = new SeriesTile(bytes); break;
                    case "VSMP": _ = new VideoSample(bytes); break;
                    case "IMG ": _ = new ImageTile(bytes); break;
                    default: throw new InvalidDataException("Unsupported blob type " + header.FourCC);
                }
                if (header.FourCC == "VSMP")
                    throw new InvalidDataException("Video delivery requires an active decoder session");
                Blobs.Add(header.BlobId, bytes); return header.FourCC;
            }
            if (bytes.Length > 4 * 1024 * 1024) throw new InvalidDataException("Control frame exceeds session limit");
            var text = new UTF8Encoding(false, true).GetString(bytes);
            if (!text.EndsWith("\n", StringComparison.Ordinal)) throw new InvalidDataException("Control frame is missing newline");
            var message = JObject.Parse(text); var type = (string?)message["type"] ?? throw new InvalidDataException("Control frame has no type");
            switch (type)
            {
                case "hello":
                    Hello = message;
                    var sync = message["time_sync"] ?? throw new InvalidDataException("Missing clock sync");
                    Timeline.Synchronize((double)sync["ts_client"]!, (double)sync["ts_server"]!, Now); break;
                case "recordings": Recordings = message["recordings"] as JArray ?? throw new InvalidDataException("Invalid recording catalog"); break;
                case "recording":
                    var timelines = message["timelines"]?.ToObject<TimelineDefinition[]>() ?? throw new InvalidDataException("Missing timeline metadata");
                    if (timelines.Length == 0 || timelines.Any(t => string.IsNullOrEmpty(t.name)) || timelines.Select(t => t.name).Distinct().Count() != timelines.Length)
                        throw new InvalidDataException("Invalid timeline catalog");
                    foreach (var definition in timelines) _ = definition.Bounds;
                    Recording = message; Timelines = timelines; break;
                case "subscription":
                    var views = message["views"]?.ToObject<uint[]>() ?? throw new InvalidDataException("Missing subscription views");
                    if (views.Length > 1 || views.Any(v => v != 0)) throw new InvalidDataException("Unknown subscription view");
                    SubscribedViews = views; break;
                case "blueprint": Blueprint = message; break;
                case "time": Timeline.Apply(message.ToObject<TimeSnapshot>() ?? throw new InvalidDataException("Invalid time")); break;
                case "scene":
                    var snapshot = message.ToObject<SceneSnapshot>() ?? throw new InvalidDataException("Invalid scene");
                    if (snapshot.entities.Any(e => e.attachments != null && e.attachments.Length > 0) &&
                        (Hello?["extensions"] as JArray)?.Values<string>().Contains("entity_attachments") != true)
                        throw new InvalidDataException("Entity attachments were not negotiated");
                    Scene.Apply(snapshot);
                    SceneRevision++;
                    Blobs.SetRequired(Scene.Representations.SelectMany(e => e.blob_ids));
                    var missing = Scene.Representations.SelectMany(e => e.blob_ids).Concat(snapshot.prefetch).Distinct().Where(id => Blobs.Get(id) == null).ToArray();
                    for (var start = 0; start < missing.Length; start += 256)
                        await SendAsync(new { type = "blob_request", blob_ids = missing.Skip(start).Take(256).ToArray() }, cancellation);
                    break;
                case "error": throw new InvalidDataException((string?)message["code"] + ": " + (string?)message["message"]);
            }
            return type;
        }
        public void Dispose() { socket.Dispose(); sender.Dispose(); }
    }
}
