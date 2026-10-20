using System.Globalization;
using Newtonsoft.Json.Linq;
using RerunXR.Client;

static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
static void Reject(Action action, string message) { try { action(); } catch (InvalidDataException) { return; } throw new Exception(message); }
var fixture = JObject.Parse(File.ReadAllText("tests/fixtures/points.json"));
var bytes = Convert.FromHexString((string)fixture["frame_hex"]!);
var tile = new PointTile(bytes);
Check(tile.Header.BlobId == ulong.Parse((string)fixture["blob_id"]!, CultureInfo.InvariantCulture), "u64 identity precision");
Check(tile.Header.EntityIndex == 7 && tile.Count == 2, "golden tile counts");
Check(tile.Coordinate(0, 0) == -1 && tile.Coordinate(1, 2) == 10 && tile.Coordinate(1, 1) == 4, "golden coordinates");
Check(bytes[tile.ColoursOffset] == 255 && bytes[tile.ColoursOffset + 5] == 255, "golden colours");
for (int count = 0; count < bytes.Length; count++) Reject(() => BinaryHeader.Read(bytes[..count]), "truncated frame accepted");
var malformed = (byte[])bytes.Clone(); malformed[6] = 1; Reject(() => BinaryHeader.Read(malformed), "compression accepted");
malformed = (byte[])bytes.Clone(); malformed[64] = 0; Reject(() => new PointTile(malformed), "unsupported tile layout accepted");
var cache = new BlobCache(8); cache.Add(1, new byte[4]); cache.Add(2, new byte[4]); cache.SetRequired(new ulong[] { 1 });
cache.Add(3, new byte[4]); Check(cache.Get(1) != null && cache.Get(2) == null && cache.Get(3) != null, "visible blob evicted");
cache.SetRequired(new ulong[] { 1, 3 }); Reject(() => cache.Add(4, new byte[1]), "visible cache overflow accepted");
Check(cache.Bytes == 8 && cache.Get(1) != null, "failed insertion mutated cache");
var scene = new SceneState(); scene.Apply(new SceneSnapshot { entities = new[] { new SceneEntity { entity_idx = 2 } } });
Reject(() => scene.Apply(new SceneSnapshot { entities = new[] { new SceneEntity { entity_idx = 3 }, new SceneEntity { entity_idx = 3 } } }), "duplicate entity accepted");
Check(scene.Entities.ContainsKey(2), "failed snapshot mutated scene"); scene.Apply(new SceneSnapshot()); Check(scene.Entities.Count == 0, "snapshot did not remove hidden entity");
var time = new TimelineView(); time.Synchronize(100, 200, 100);
time.Apply(new TimeSnapshot { t = 1_700_000_000_000_000_001, ts_server = 200, speed = 1, mode = "playing" });
Check(time.Cursor(101, true) == 1_700_000_001_000_000_001, "nanosecond precision lost");
var governor = new BudgetGovernor(); Check(governor.SuggestedRate(1, 30, 30, 10) == 1, "presence rate floor violated");
Console.WriteLine("PASS: shared binary golden, malformed frames, visible cache budgets, atomic snapshots, precise timeline and rate floor");
var spring = new Spring(); spring.Target = 1;
var prior = 0.0;
for (var i = 0; i < 120; i++) { spring.Step(1.0 / 120, .45); Check(spring.Value >= prior && spring.Value <= 1, "spring overshoot"); prior = spring.Value; }
Check(spring.AtRest, "spring did not settle");
spring.Target = 0; spring.Step(.01, .3); var interrupted = spring.Value; spring.Target = 1;
Check(spring.Value == interrupted, "retarget jumped");
Console.WriteLine("PASS: motion settles without overshoot and preserves continuity on interruption");
var lineFixture = JObject.Parse(File.ReadAllText("tests/fixtures/lines.json"));
var lineBytes = Convert.FromHexString((string)lineFixture["frame_hex"]!);
var lineTile = new LineTile(lineBytes);
Check(lineTile.Strips == 2 && lineTile.Points == 5 && lineTile.Segments == 3 && lineTile.Radius == 2 && lineTile.ScreenSpace, "LINE golden header");
Check(lineTile.Min.SequenceEqual(new float[]{0,0,0}) && lineTile.Max.SequenceEqual(new float[]{2,2,3}), "LINE bounds");
for (int count = 0; count < lineBytes.Length; count++) Reject(() => new LineTile(lineBytes[..count]), "truncated LINE accepted");
var badLine = (byte[])lineBytes.Clone(); Array.Fill(badLine, (byte)255, 44, 4); Reject(() => new LineTile(badLine), "malformed strip offsets accepted");
Console.WriteLine("PASS: independent LINE golden, bounds, truncation and invalid strip offsets");

if (args.Length >= 2)
{
    var robotics = args.Length >= 3 && args[2] == "robotics";
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    using var session = new RerunXRSession(); await session.ConnectAsync(new Uri(args[0]), args[1], deadline.Token);
    int points = 0; int lines = 0; bool frame20 = false;
    for (int received = 0; received < 100; received++)
    {
        var type = await session.ReceiveAsync(deadline.Token);
        if (type == "scene")
        {
            Check(session.Scene.Entities.Count == (robotics ? 6 : 3), "fixture entity presence");
            var expected = frame20 ? 18 : 6;
            Check(session.Scene.Entities.Values.Where(e => e.kind == "points").Sum(e => e.density.source) == expected, "latest-at fixture scene count");
            if (robotics)
            {
                Check(session.Scene.Entities.Values.Count(e => e.kind == "lines") == 2, "box/line presence");
                Check(session.Scene.Entities.Values.Single(e => e.kind == "unsupported").Parameters["reason"]!.ToString().Contains("TextDocument"), "unsupported entity reason missing");
                var a = session.Scene.Entities.Values.Single(e => e.Parameters["entity_path"]?.ToString() == "/world/a");
                Check((a.Parameters["reason"]?.ToString().Contains("TextDocument") == true) == frame20, "additional archetype latest-at visibility");
            }
        }
        if (type == "PNTS" || type == "LINE")
        {
            if (type == "PNTS") points++; else lines++;
            if (points == 3 && (!robotics || lines == 2) && !frame20)
            {
                frame20 = true; points = 0;
                await session.SendAsync(new { type = "time_request", timeline = "frame", t = 20, mode = "paused" }, deadline.Token);
            }
            else if (points == 3 && frame20)
            {
                Check(session.Timeline.Current.t == 20, "scrub time not applied");
                Check(session.Hello!["capabilities"]!["writeback"]!["available"]!.Value<bool>() == false, "robot capability falsely advertised");
                Console.WriteLine("PASS: authenticated Rust WebSocket → C# scene/blob requests, frame-20 scrub, explicit disabled writeback");
                break;
            }
        }
        if (received == 99) throw new Exception("Integration did not finish");
    }
}
