using System.Globalization;
using Newtonsoft.Json.Linq;
using RerunXR.Client;

if(args.Length==3&&args[0]=="assistant-menu-context-live"){await MenuContextLiveChecks.Run(args[1],args[2]);return;}
if(args.Length==4&&args[0]=="assistant-production-question-live"){await OpenAiProductionCatalogChecks.QuestionLive(args[1],args[3],args[2]);return;}
if(args.Length==2&&args[0]=="assistant-overview-only"){await AssistantLocalQueryChecks.OverviewOnly(args[1]);return;}
if(args.Length==3&&args[0]=="assistant-production-question-live"){await OpenAiProductionCatalogChecks.QuestionLive(args[1],args[2]);return;}
if(args.Length==2&&args[0]=="assistant-production-catalog-live"){await OpenAiProductionCatalogChecks.Live(args[1]);return;}
if(args.Length==1&&args[0]=="loading-integrity-only"){await PackageLoadingIntegrityChecks.Run();BundledArchiveChecks.Run();return;}
if(args.Length==1&&args[0]=="resource-pipeline-only"){await LocalResourcePipelineChecks.Run();return;}
if(args.Length==1&&args[0]=="content-id-only"){ResourceContentIdChecks.Run();return;}

if(args.Length>0&&args[0]=="assistant-workspace"){await AssistantWorkspaceChecks.Run();return;}
if(args.Length==2&&args[0]=="assistant-recording-guide"){await AssistantRecordingGuideChecks.Run(args[1]);return;}
if(args.Length==1&&args[0]=="assistant-guide-contracts"){await AssistantRecordingGuideChecks.RunContracts();return;}
if(args.Length==1&&args[0]=="assistant-live-contracts"){await AssistantStandaloneLiveCheck.VerifyContracts();return;}
if(args.Length==2&&args[0]=="initial-cursor-prepared"){await BundledInitialCursorChecks.RunPrepared(args[1]);return;}
if(args.Length==1&&args[0]=="source-anchors-only"){SourcePoseAnchorChecks.Run();return;}
if(args.Length==1&&args[0]=="bundled-retirement-only"){BundledRetirementChecks.Run();return;}
if(args.Length==1&&args[0]=="volume-only"){VolumeChecks.Run();return;}
if(args.Length==1&&args[0]=="recovery-only"){await TransportRecoveryChecks.Run();return;}
if(args.Length==1&&args[0]=="connectivity-only"){await ConnectivityChecks.Run(Array.Empty<string>());return;}
if(args.Length==1&&args[0]=="managed-tail")goto ManagedTail;
if(args.Length==1&&args[0]=="managed-after-recovery")goto ManagedAfterRecovery;
if(args.Length==1&&args[0]=="managed-after-cache")goto ManagedAfterCache;
if(args.Length==1&&args[0]=="cache-only"){await ResourceCacheChecks.Run();return;}
if(args.Length==1&&args[0]=="assistant-speech-only"){await CloudSpeechChecks.Run();return;}
if(args.Length==2&&args[0]=="assistant-direct-live"){await OpenAiLiveCheck.Run(args[1]);return;}
if(args.Length==3&&args[0]=="assistant-local-knowledge"){await AssistantLocalQueryChecks.Run(args[1],args[2]);return;}
if(args.Length==3&&args[0]=="assistant-standalone-live"){await AssistantStandaloneLiveCheck.Run(args[1],args[2]);return;}
RenderBudgetChecks.Run();
if(args.Length==1&&args[0]=="render-budget-only")return;
await AssistantStandaloneLiveCheck.VerifyContracts();
await AssistantChecks.Run();
await AssistantAppChecks.Run();
await AssistantRecordingGuideChecks.RunContracts();
await AssistantWorkspaceChecks.Run();
if(args.Length==1&&args[0]=="assistant-only")return;
DerivedPosePlotChecks.Run();
ScaleDetentChecks.Run();
PlaybackLoopChecks.Run();
if(args.Length==1&&args[0]=="loop-only")return;
PanelPlacementChecks.Run();
if(args.Length==2&&args[0]=="local-tensors-prepared"){await LocalTensorChecks.RunPrepared(args[1]);return;}
if(args.Length==1&&args[0]=="local-tensors-only"){await LocalTensorChecks.Run();return;}
if(args.Length==3&&args[0]=="bundled-extract"){BundledArchiveChecks.RunPrepared(args[1],args[2]);return;}
BundledArchiveChecks.Run();
if(args.Length==1&&args[0]=="bundles-only")return;
ReplayResponsivenessChecks.Run();
if(args.Length==1&&args[0]=="responsiveness-only")return;
await PackageChecks.Run();
await PackageLoadingIntegrityChecks.Run();
await LocalResourcePipelineChecks.Run();
ResourceContentIdChecks.Run();
RecordedEntityBrowserChecks.Run();
await TensorVectorChecks.Run();
await LocalTableChecks.Run();
if (args.Length == 1 && args[0] == "package-only") return;
if(args.Length==2&&args[0]=="text-case"){TextCaseChecks.Run(args[1]);return;}
if(args.Length==2&&args[0]=="local-tables"){await LocalTableChecks.RunPrepared(args[1]);return;}
if(args.Length==2&&args[0]=="local-table-session"){await LocalTableSessionChecks.Run(args[1]);return;}
if(args.Length==2&&args[0]=="local-bars"){await LocalBarChecks.Run(args[1]);return;}
if(args.Length==2&&args[0]=="local-text"){await LocalTextChecks.Run(args[1]);return;}
if(args.Length==2&&args[0]=="local-static-text"){await LocalTextChecks.RunStatic(args[1]);return;}
if (args.Length == 2 && args[0] == "local-plots") { await LocalPlotChecks.Run(args[1]); return; }
if (args.Length == 2 && args[0] == "package-generated") { await PackageChecks.RunGenerated(args[1]); return; }
if (args.Length == 2 && args[0] == "package-prepared") { await PackageChecks.RunPrepared(args[1]); return; }

ManagedTail:
await TransportRecoveryChecks.Run();
ManagedAfterRecovery:
await ReplayControlChecks.Run();
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
static void Reject(Action action, string message) { try { action(); } catch (InvalidDataException) { return; } throw new Exception(message); }
static void RejectControl(Action action,string message){try{action();}catch(ControlRequestException error)when(error.Code=="request_failed"){return;}throw new Exception(message);}

await ResourceCacheChecks.Run();
ManagedAfterCache:
LineRadiusSceneChecks.Run();
SpatialParityChecks.Run();
CameraProjectionChecks.Run();
SourcePoseAnchorChecks.Run();
await GoalFeedbackChecks.Run();
SendReleaseChecks.Run();
ReceiveOwnerHopChecks.Run();
TransportLookaheadChecks.Run();
TransportFenceChecks.Run();
PointHighlightChecks.Run();
await RecordingBrowserChecks.Run();
await LinkControlChecks.Run(); await WritebackControlChecks.Run(); await TeleopControlChecks.Run();
CategoricalChecks.Run();
await ConnectivityChecks.Run(Array.Empty<string>());
GeoChecks.Run(); PagingChecks.Run(); GraphChecks.Run(); TableChecks.Run(); await NavigationChecks.Run();
RasterCanvasSnapshotChecks.Run();
TensorChecks.Run();await LocalTensorChecks.Run();
VolumeChecks.Run();
PickChecks.Run();
PlacementChecks.Run();
SplatChecks.Run();
BlueprintChecks.Run();
MetadataTransferChecks.Run();
TransportContextChecks.Run();
ZstdChecks.Run();
ImageQueueChecks.Run();
M2WireChecks.Run();
ImageCompositionChecks.Run();
MeshMaterialChecks.Run();
MeshDrawChecks.Run();
PoseGeometryChecks.Run();
PlotChecks.Run();
RecordedPanelChecks.Run();
LivePointRingChecks.Run();
AdaptiveBudgetChecks.Run();
LiveChecks.Run();
DensityChecks.Run();
ClassRateChecks.Run();
TypedDepthChecks.Run();
VideoPlaybackChecks.Run();
GridMetadataChecks.Run();
WorldLabelChecks.Run();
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
Check(scene.Entities.ContainsKey(new PresentationKey(0,2)), "failed snapshot mutated scene"); scene.Apply(new SceneSnapshot()); Check(scene.Entities.Count == 0, "snapshot did not remove hidden entity");
scene.Apply(new SceneSnapshot { entities = new[] {
    new SceneEntity { entity_idx = 7, view_id = 1, blob_ids = new ulong[] { 44 } },
    new SceneEntity { entity_idx = 7, view_id = 2, blob_ids = new ulong[] { 44 } } } });
Check(scene.Entities.Count == 2 && scene.Entities[new PresentationKey(1,7)].blob_ids[0] == scene.Entities[new PresentationKey(2,7)].blob_ids[0], "view membership duplicated source identity or lost presentation");
Reject(() => scene.Apply(new SceneSnapshot { entities = new[] { new SceneEntity { entity_idx = 7, view_id = 1 }, new SceneEntity { entity_idx = 7, view_id = 1 } } }), "duplicate presentation accepted");
Check(scene.Entities.Count == 2, "failed multi-view replacement changed scene");
scene.Apply(new SceneSnapshot { entities = new[] { new SceneEntity {entity_idx=7,view_id=2,blob_ids=new ulong[]{44}} } });
Check(scene.Entities.Count==1 && scene.Entities.ContainsKey(new PresentationKey(2,7)), "removing one view removed peer presentation");
Console.WriteLine("PASS: per-view presentation identity, shared blob identity and atomic duplicate rejection");
var composite = new SceneEntity { entity_idx = 12, view_id = 3, kind = "points", blob_ids = new ulong[] { 1 }, attachments = new[] {new ScenePart { kind = "lines", blob_ids = new ulong[] { 2 } }} };
scene.Apply(new SceneSnapshot {entities = new[]{composite}});
Check(scene.Entities.Count==1 && scene.Representations.Count==2 && scene.Representations.All(e=>e.Key.Equals(composite.Key)), "attachment invented source identity");
var beforeParts=scene.Representations;
Reject(()=>scene.Apply(new SceneSnapshot {entities=new[]{new SceneEntity {entity_idx=12, attachments=new[]{new ScenePart {kind="points"}}}}}), "duplicate attachment kind accepted");
Check(ReferenceEquals(beforeParts,scene.Representations), "invalid attachments changed live representations");
scene.Apply(new SceneSnapshot()); Check(scene.Representations.Count==0,"clear retained attached representations");
scene.Apply(new SceneSnapshot {timeline="timestamp",t=1700000000000000001});
Check(scene.MatchesCursor("timestamp",1700000000000000001) && !scene.MatchesCursor("timestamp",1700000000000000002) && !scene.MatchesCursor("other",1700000000000000001), "scene cursor identity lost precision or accepted a different seek");
Reject(()=>scene.Apply(new SceneSnapshot {timeline="timestamp"}), "partial scene cursor accepted");
Check(scene.Cursor==1700000000000000001,"invalid cursor changed live snapshot");
scene.Apply(new SceneSnapshot()); Check(scene.MatchesCursor("legacy",10),"legacy scene compatibility lost");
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
var meshFixture = JObject.Parse(File.ReadAllText("tests/fixtures/meshes.json"));
var meshBytes = Convert.FromHexString((string)meshFixture["frame_hex"]!);
var meshTile = new MeshTile(meshBytes);
Check(meshTile.Vertices == 4 && meshTile.Indices == 6 && meshTile.Header.BlobId == 18446744073709551600UL, "MESH golden counts and identity");
Check(meshTile.Min.SequenceEqual(new float[]{0,0,0}) && meshTile.Max.SequenceEqual(new float[]{2,0,3}), "MESH golden bounds");
Check(meshBytes[24 + meshTile.ColoursOffset + 11] == 128, "MESH alpha byte");
for (var count = 0; count < meshBytes.Length; count++) Reject(() => new MeshTile(meshBytes[..count]), "truncated MESH accepted");
var badMesh = (byte[])meshBytes.Clone(); BitConverter.GetBytes(4u).CopyTo(badMesh, 24 + meshTile.IndicesOffset);
Reject(() => new MeshTile(badMesh), "out-of-range MESH index accepted");
badMesh = (byte[])meshBytes.Clone(); BitConverter.GetBytes(float.NaN).CopyTo(badMesh, 32);
Reject(() => new MeshTile(badMesh), "non-finite MESH accepted");
Console.WriteLine("PASS: independent MESH golden, bounds, alpha, truncation, invalid indices and non-finite positions");
var depthBytes = Convert.FromHexString((string)JObject.Parse(File.ReadAllText("tests/fixtures/depth.json"))["frame_hex"]!);
var depthTile = new DepthTile(depthBytes);
Check(depthTile.Width == 3 && depthTile.Height == 1 && depthTile.Meter == 1000 && depthTile.Value(0) == 0 && depthTile.Value(2) == 2500, "DPTH golden");
for (var count = 0; count < depthBytes.Length; count++) Reject(() => new DepthTile(depthBytes[..count]), "truncated DPTH accepted");
var badDepth = (byte[])depthBytes.Clone(); badDepth[^1] = 1; Reject(() => new DepthTile(badDepth), "nonzero DPTH padding accepted");
badDepth = (byte[])depthBytes.Clone(); BitConverter.GetBytes(float.NaN).CopyTo(badDepth,32); Reject(() => new DepthTile(badDepth), "invalid DPTH meter accepted");
var projectionJson = JObject.FromObject(new DepthProjection { intrinsics = new float[] {2,4,1,0}, root_from_rdf = new float[] {1,0,0,0,1,0,0,0,1,10,20,30}, bounds_min = new float[]{0,0,0}, bounds_max = new float[]{20,30,40}, depth_range = new float[]{0,3}, point_fill_ratio=1, colormap=5 });
Check(DepthProjection.Read(projectionJson).Backproject(depthTile,2).SequenceEqual(new float[]{11.25f,20,32.5f}), "depth units or camera affine");
projectionJson["intrinsics"]![0] = 0; Reject(() => DepthProjection.Read(projectionJson), "zero depth focal length accepted");
Console.WriteLine("PASS: DPTH golden, invalid padding/meter/truncation and calibrated depth back-projection");
var imageBytes = Convert.FromHexString((string)JObject.Parse(File.ReadAllText("tests/fixtures/images.json"))["frame_hex"]!);
var imageTile = new ImageTile(imageBytes);
Check(imageTile.Width == 2 && imageTile.Height == 2 && imageTile.Header.BlobId == 18446744073709551600UL && imageBytes[ImageTile.PixelsOffset+7] == 128, "IMG independent golden");
for (var count=0; count<imageBytes.Length; count++) Reject(() => new ImageTile(imageBytes[..count]), "truncated IMG accepted");
foreach (var at in new[]{24,26,28,29,30,31}) {var bad=(byte[])imageBytes.Clone(); bad[at]=at<28?(byte)0:(byte)99; Reject(() => new ImageTile(bad), "malformed IMG accepted");}
Console.WriteLine("PASS: IMG golden dimensions, alpha, u64 identity, truncation, format/colorspace and reserved bytes");
var encoded = JObject.Parse(File.ReadAllText("tests/fixtures/encoded-images.json"));
foreach (var (name, format) in new[] { ("jpeg_frame_hex", ImageTile.Jpeg), ("png_frame_hex", ImageTile.Png) })
{
    var encodedBytes = Convert.FromHexString((string)encoded[name]!);
    var encodedTile = new ImageTile(encodedBytes);
    Check(encodedTile.Width == 2 && encodedTile.Height == 2 && encodedTile.Format == format, name + " golden");
    for (var count = 0; count < encodedBytes.Length; count++) Reject(() => new ImageTile(encodedBytes[..count]), "truncated encoded IMG accepted");
    foreach (var at in new[] { 24, 26, 28, 29, 30, 31 }) { var bad = (byte[])encodedBytes.Clone(); bad[at] = at < 28 ? (byte)0 : (byte)99; Reject(() => new ImageTile(bad), "malformed encoded IMG accepted"); }
    var magic = (byte[])encodedBytes.Clone(); magic[ImageTile.PixelsOffset] ^= 0xFF; Reject(() => new ImageTile(magic), "encoded container magic accepted");
}
Console.WriteLine("PASS: JPEG and PNG IMG golden frames, truncation, header disagreement and container magic");
var range = new TimelineRange(1_700_000_000_000_000_001, 1_700_000_000_000_000_101);
Check(range.AtFraction(0) == range.Start && range.AtFraction(1) == range.End && range.AtFraction(.5) == range.Start + 50, "timeline fraction lost epoch precision");
Check(range.Step(range.Start, 1) == range.Start + 5 && range.Step(range.End, 1) == range.End, "timeline step or clamp");
Check(new TimelineRange(long.MinValue, long.MaxValue).AtFraction(.5) == -1, "full i64 timeline range overflow");
Reject(() => range.AtFraction(double.NaN), "invalid timeline fraction accepted"); Reject(() => new TimelineRange(2,1), "reversed range accepted");
Console.WriteLine("PASS: exact timeline endpoints, nanosecond scrubbing, full i64 span and invalid ranges");

if (args.Length >= 2)
{
    var robotics = args.Length >= 3 && args[2] == "robotics";
    var meshes = args.Length >= 3 && args[2] == "meshes";
    var images = args.Length >= 3 && args[2] == "images";
    var encodedImages = args.Length >= 3 && args[2] == "encoded";
    var sameCamera = args.Length >= 3 && args[2] == "samecamera";
    var cameraImages = args.Length >= 3 && (args[2] == "camera" || sameCamera);
    var depthFormats = args.Length >= 3 && args[2] == "depthformats";
    var rgbd = depthFormats || args.Length >= 3 && args[2] == "rgbd";
    var depth = args.Length >= 3 && args[2] == "depth";
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    using var session = new RerunXRSession { EnableTypedDepth = !(depth || rgbd) }; await session.ConnectAsync(new Uri(args[0]), args[1], deadline.Token);
    int points = 0; int lines = 0; bool frame20 = false;
    for (int received = 0; received < 100; received++)
    {
        var type = await session.ReceiveAsync(deadline.Token);
        if (type == "scene")
        {
            Check(session.Scene.Entities.Count == (sameCamera ? 4 : robotics || rgbd ? 6 : encodedImages ? 7 : meshes || depth || images || cameraImages ? 5 : 3), "fixture entity presence");
            var expected = frame20 ? 18 : 6;
            Check(session.Scene.Representations.Where(e => e.kind == "points").Sum(e => e.density.source) == expected, "latest-at fixture scene count");
            if (robotics)
            {
                Check(session.Scene.Representations.Count(e => e.kind == "lines") == 2, "box/line presence");
                Check(session.Scene.Representations.Single(e => e.kind == "unsupported").Parameters["reason"]!.ToString().Contains("TextDocument"), "unsupported entity reason missing");
                var a = session.Scene.Representations.Single(e => e.Parameters["entity_path"]?.ToString() == "/world/a");
                Check((a.Parameters["reason"]?.ToString().Contains("TextDocument") == true) == frame20, "additional archetype latest-at visibility");
            }
            if (meshes) Check(session.Scene.Representations.Count(e => e.kind == "mesh") == 2, "mesh entity presence");
            if (depth) Check(session.Scene.Representations.Count(e => e.kind == "depth") == 1 && session.Scene.Pinholes.Count == 1, "depth/pinhole presence");
            if (cameraImages) Check(session.Scene.Representations.Count(e => e.kind == "image") == 1 && session.Scene.Representations.Count(e => e.kind == "lines") == 1 && session.Scene.Representations.All(e => e.kind != "depth") && session.Scene.Pinholes.Count == 1, "camera image plane presence");
            if (rgbd) Check(session.Scene.Representations.Count(e => e.kind == "depth") == 1 && session.Scene.Representations.Count(e => e.kind == "image") == 1 && session.Scene.Pinholes.Count == 1, "rgbd presence");
        }
        if (type == "PNTS" || type == "LINE" || type == "MESH" || type == "DPTH" || type == "IMG ")
        {
            if (type == "PNTS") points++; else if (type == "LINE") lines++;
            var complete = session.Scene.Representations.SelectMany(e => e.blob_ids).All(id => session.Blobs.Get(id) != null);
            if (points == 3 && complete && (!robotics || lines == 2) && !frame20)
            {
                frame20 = true; points = 0;
                await session.SendAsync(new { type = "time_request", timeline = "frame", t = 20, mode = "paused" }, deadline.Token);
            }
            else if (points == 3 && complete && frame20)
            {
                Check(session.Timeline.Current.t == 20, "scrub time not applied");
                Check(session.Hello!["capabilities"]!["writeback"]!["available"]!.Value<bool>() == false, "robot capability falsely advertised");
                Console.WriteLine("PASS: authenticated Rust WebSocket → C# scene/blob requests, frame-20 scrub, explicit disabled writeback");
                break;
            }
        }
        if (received == 99) throw new Exception("Integration did not finish");
    }
    async Task FixtureScene(object command)
    {
        var request=JObject.FromObject(command);
        long? target=(string?)request["type"]=="time_request"?(long?)request["t"]:null;
        await session.SendAsync(command,deadline.Token);
        bool scene=false,timeFact=!target.HasValue;
        while(!scene||!timeFact){
            var kind=await session.ReceiveAsync(deadline.Token);
            scene|=kind=="scene"&&(!target.HasValue||session.Scene.Cursor==target);
            timeFact|=kind=="time"&&session.Timeline.Current.t==target;
        }
        while(session.Scene.Representations.SelectMany(e=>e.blob_ids).Any(id=>session.Blobs.Get(id)==null))await session.ReceiveAsync(deadline.Token);
    }
    if (images)
    {
        SceneEntity Color() => session.Scene.Representations.Single(e => (string?)e.Parameters["entity_path"] == "/images/color");
        Task ImageScene(object command)=>FixtureScene(command);
        Check(session.Scene.Representations.Count(e=>e.kind=="image")==2 && Color().rate.delivered_hz==10 && Color().rate.source_hz==30 && (long)Color().Parameters["sample_time"]! == 20, "image panel endpoint/rate metadata");
        var rgba = new ImageTile(session.Blobs.Get(Color().blob_ids[0])!);
        Check(rgba.Width==64 && rgba.Height==48 && rgba.Frame[ImageTile.PixelsOffset+1]==20, "original final frame20 image pixels");
        await ImageScene(new {type="time_request",t=19});
        Check((long)Color().Parameters["sample_time"]! == 18 && new ImageTile(session.Blobs.Get(Color().blob_ids[0])!).Frame[ImageTile.PixelsOffset+1]==18,"nonterminal image rate-grid pixels");
        await ImageScene(new { type="budget_request", budgets=new { max_image_px=768 }, rates=new { images=2 } });
        Check(Color().density.delivered==768 && Color().density.source==3072 && (long)Color().Parameters["sample_time"]! == 15 && Color().rate.delivered_hz==2, "image size/rate reduction");
        await ImageScene(new { type="time_request",t=4 });
        Check(session.Scene.Representations.Count(e=>e.kind=="image")==1,"clear retained stale image");
        await ImageScene(new { type="time_request",t=5 });
        Check((long)Color().Parameters["sample_time"]! == 5,"image restart delayed by rate grid");
        foreach(var bad in new object[]{new {type="budget_request",rates=new {images=11}},new {type="budget_request",budgets=new {max_image_px=0}},new {type="budget_request",budgets=new {max_texture_px=1}}})
        {
            await session.SendAsync(bad,deadline.Token); RejectControl(() => session.ReceiveAsync(deadline.Token).GetAwaiter().GetResult(), "invalid image budget accepted");
        }
        await ImageScene(new {type="time_request",t=20});
        Check(Color().density.delivered==768 && Color().rate.delivered_hz==2 && (long)Color().Parameters["sample_time"]! == 20,"invalid image budget mutated session or lost final source row");
        var imageRevision=session.SceneRevision; var imageRetained=Color().blob_ids[0];
        await session.SetViewsAsync(Array.Empty<uint>(),deadline.Token);
        while(await session.ReceiveAsync(deadline.Token)!="subscription") { }
        while(await session.ReceiveAsync(deadline.Token)!="time") { }
        await session.SendAsync(new {type="time_request",t=0},deadline.Token);
        while(await session.ReceiveAsync(deadline.Token)!="time") { }
        Check(session.SceneRevision==imageRevision && session.Blobs.Get(imageRetained)!=null,"hidden images did not retain cache");
        await ImageScene(new {type="subscribe_request",views=new uint[]{0}});
        Check((long)Color().Parameters["sample_time"]! == 0,"show image did not refresh cursor");
        Console.WriteLine("PASS: raw image pixels, 10 Hz sampling, box reduction, clear/restart, reverse scrub, transactional budgets and hide/reopen cache");
    }
    if (encodedImages)
    {
        SceneEntity Jpeg() => session.Scene.Representations.Single(e => (string?)e.Parameters["entity_path"] == "/images/jpeg");
        SceneEntity Wide() => session.Scene.Representations.Single(e => (string?)e.Parameters["entity_path"] == "/images/wide");
        Task EncodedScene(object command)=>FixtureScene(command);
        Check(session.Scene.Representations.Count(e => e.kind == "image") == 3 && Jpeg().rate.delivered_hz == 10 && Jpeg().rate.source_hz == 30 && (long)Jpeg().Parameters["sample_time"]! == 20, "encoded panel endpoint/rate metadata");
        Check((string?)Jpeg().Parameters["density_method"] == "encoded pass-through" && new ImageTile(session.Blobs.Get(Jpeg().blob_ids[0])!).Format == ImageTile.Jpeg, "JPEG pass-through");
        Check(new ImageTile(session.Blobs.Get(session.Scene.Representations.Single(e => (string?)e.Parameters["entity_path"] == "/images/png").blob_ids[0])!).Format == ImageTile.Png, "PNG pass-through");
        Check(session.Scene.Representations.Single(e => e.kind == "unsupported").Parameters["reason"]!.ToString().Contains("image/webp"), "unsupported encoded media type");
        await EncodedScene(new {type="time_request",t=19});
        Check((long)Jpeg().Parameters["sample_time"]! == 18,"nonterminal encoded image rate grid");
        await EncodedScene(new { type = "time_request", t = 4 });
        Check(session.Scene.Representations.Count(e => e.kind == "image") == 2, "clear retained stale encoded image");
        await EncodedScene(new { type = "time_request", t = 5 });
        Check((long)Jpeg().Parameters["sample_time"]! == 5, "encoded restart delayed by rate grid");
        await EncodedScene(new { type = "budget_request", budgets = new { max_image_px = 256 }, rates = new { images = 10 } });
        Check(Wide().density.delivered < Wide().density.source && Wide().Parameters["density_method"]!.ToString().Contains("fractional area premultiplied linear RGBA"), "encoded image was not re-encoded under the pixel budget");
        Check((string?)Jpeg().Parameters["density_method"] == "encoded pass-through", "in-budget JPEG was re-encoded");
        await session.SendAsync(new { type = "budget_request", budgets = new { max_image_px = 0 } }, deadline.Token);
        RejectControl(() => session.ReceiveAsync(deadline.Token).GetAwaiter().GetResult(), "invalid encoded image budget accepted");
        await EncodedScene(new { type = "time_request", t = 20 });
        Check(Wide().density.delivered < Wide().density.source && (long)Jpeg().Parameters["sample_time"]! == 20, "invalid encoded budget mutated session or lost final source row");
        var imageRevision = session.SceneRevision; var imageRetained = Jpeg().blob_ids[0];
        await session.SetViewsAsync(Array.Empty<uint>(), deadline.Token);
        while (await session.ReceiveAsync(deadline.Token) != "subscription") { }
        while (await session.ReceiveAsync(deadline.Token) != "time") { }
        await session.SendAsync(new { type = "time_request", t = 0 }, deadline.Token);
        while (await session.ReceiveAsync(deadline.Token) != "time") { }
        Check(session.SceneRevision == imageRevision && session.Blobs.Get(imageRetained) != null, "hidden encoded images did not retain cache");
        await EncodedScene(new { type = "subscribe_request", views = new uint[] { 0 } });
        Check((long)Jpeg().Parameters["sample_time"]! == 0, "show encoded image did not refresh cursor");
        Console.WriteLine("PASS: JPEG/PNG pass-through, 10 Hz sampling, re-encode, clear/restart, transactional budgets and hide/reopen cache");
    }
    if (cameraImages)
    {
        var image = session.Scene.Representations.Single(e => e.kind == "image");
        Check((string?)image.Parameters["camera_path"] == "/world/camera", "camera path");
        var plane = (JArray)image.Parameters["image_plane"]!;
        Check(plane.Count == 4 && plane.All(corner => corner is JArray xyz && xyz.Count == 3), "four image-plane corners");
        var linked = (JArray)session.Scene.Pinholes[0]!["image_entity_idx"]!;
        Check(linked.Count == 1 && (uint)linked[0]! == image.entity_idx, "pinhole image index");
        Check(session.Scene.Representations.All(e => e.kind != "depth") && new ImageTile(session.Blobs.Get(image.blob_ids[0])!).Format == ImageTile.Jpeg, "camera image fixture shape");
        if (sameCamera) {
            var source = session.Scene.Entities[image.Key];
            Check(source.kind == "image" && source.attachments.Length == 1 && source.attachments[0].kind == "lines", "same-entity camera lost image or frustum");
            Check(session.Scene.Representations.Count == 5 && session.Scene.Entities.Count == 4, "source identity duplicated by attachments");
            var attachedFrustum = session.Scene.Representations.Single(e=>e.kind=="lines");
            Check(attachedFrustum.Key.Equals(image.Key) && session.Blobs.Get(attachedFrustum.blob_ids[0]) != null, "attached frustum not requested/cached");
        }
        Console.WriteLine("PASS: camera image plane corners, shared source identity, frustum attachment and pinhole image index");
    }
    if (rgbd)
    {
        var depthEntity = session.Scene.Representations.Single(e => e.kind == "depth");
        var image = session.Scene.Representations.Single(e => e.kind == "image");
        Check((string?)depthEntity.Parameters["camera_path"] == "/world/camera" && (string?)image.Parameters["camera_path"] == "/world/camera", "rgbd camera path");
        Check((uint)depthEntity.Parameters["color_entity_idx"]! == image.entity_idx, "rgbd color index");
        var plane = (JArray)image.Parameters["image_plane"]!;
        Check(plane.Count == 4, "rgbd image plane corners");
        Check((int)depthEntity.Parameters["sample_stride"]! == 1 && (int)depthEntity.Parameters["source_resolution"]![0]! == 64, "rgbd source mapping");
        await session.SendAsync(new { type = "time_request", t = 4 }, deadline.Token);
        while (await session.ReceiveAsync(deadline.Token) != "scene") { }
        Check(session.Scene.Representations.All(e => e.kind != "depth") && session.Scene.Representations.Count(e => e.kind == "image") == 1, "cleared depth removed the cloud and kept the color image");
        Console.WriteLine("PASS: RGB-D color index, source-pixel mapping and clear");
    }
    if (depthFormats)
    {
        Task FormatScene(object command)=>FixtureScene(command);
        await FormatScene(new { type="budget_request", budgets=new {max_depth_px=768} });
        foreach (var cursor in new[]{3,19,20,11,5,0,19,20})
        {
            await FormatScene(new {type="time_request",t=cursor});
            var cloud=session.Scene.Representations.Single(e=>e.kind=="depth");
            var image=session.Scene.Representations.Single(e=>e.kind=="image");
            var formatTile=new DepthTile(session.Blobs.Get(cloud.blob_ids[0])!);
            Check(formatTile.Width==32 && formatTile.Height==24 && formatTile.Meter==1000,"depth format DPTH layout");
            Check((string?)cloud.Parameters["reduction_method"]=="lower-median-valid-block" && (double)cloud.Parameters["output_quantization_step"]! > 0,"depth format metadata");
            Check((int)cloud.Parameters["sample_stride"]! == 2 && cloud.Parameters["sample_origin"]==null,"top-left block anchors");
            Check((uint)cloud.Parameters["color_entity_idx"]! == image.entity_idx,"reduced RGB-D registration");
            if(cursor==3) Check((long)cloud.Parameters["sample_time"]! == 0 && (long)image.Parameters["sample_time"]! == 3,"independent rate grids");
            if(cursor==19) Check((long)cloud.Parameters["sample_time"]! == 18 && (string?)cloud.Parameters["source_format"]=="rvl-u16","nonterminal RVL replay routing");
            // The independently authored fixture cycles encodings by frame%5:
            // source18 is RVL, while the actual final source20 is PNG U16.
            if(cursor==20) Check((long)cloud.Parameters["sample_time"]! == 20 && (string?)cloud.Parameters["source_format"]=="png-u16","final original PNG depth replay routing");
        }
        Console.WriteLine("PASS: encoded depth formats, bounded U16 transport, median blocks, independent grids and reverse scrub");
    }
    if (depth)
    {
        SceneEntity Cloud() => session.Scene.Representations.Single(e => e.kind == "depth");
        Task DepthScene(object command)=>FixtureScene(command);
        Check((long)Cloud().Parameters["sample_time"]! == 20 && Cloud().rate.delivered_hz == 5 && Cloud().rate.source_hz == 30 && Cloud().Reduced, "depth endpoint/rate cap metadata");
        Check(new DepthTile(session.Blobs.Get(Cloud().blob_ids[0])!).Value(1) == 1410, "original final depth sample");
        await DepthScene(new {type="time_request",t=19});
        Check((long)Cloud().Parameters["sample_time"]! == 18 && new DepthTile(session.Blobs.Get(Cloud().blob_ids[0])!).Value(1)==1370,"nonterminal depth rate-grid sample");
        await DepthScene(new { type = "budget_request", budgets = new { max_depth_px = 768 }, rates = new { depth = 2 } });
        Check(Cloud().density.delivered == 768 && Cloud().density.source == 3072 && Cloud().rate.delivered_hz == 2 && (long)Cloud().Parameters["sample_time"]! == 15, "depth pixel/rate budget");
        Check(DepthProjection.Read(Cloud().Parameters).intrinsics.SequenceEqual(new float[]{24,24,16,12}), "reduced depth intrinsics");
        await DepthScene(new { type = "time_request", t = 4 });
        Check(session.Scene.Representations.All(e => e.kind != "depth") && session.Scene.Pinholes.Count == 1, "clear retained stale depth or hid camera");
        await DepthScene(new { type = "time_request", t = 5 });
        Check((long)Cloud().Parameters["sample_time"]! == 5, "post-clear depth missed its first row");
        var revisionBefore = session.SceneRevision;
        await session.SendAsync(new { type = "budget_request", rates = new { depth = 6 } }, deadline.Token);
        RejectControl(() => session.ReceiveAsync(deadline.Token).GetAwaiter().GetResult(), "invalid depth cap accepted");
        Check(session.SceneRevision == revisionBefore, "invalid depth rate changed scene");
        await DepthScene(new { type = "time_request", t = 20 });
        Check(Cloud().rate.delivered_hz == 2 && Cloud().density.delivered == 768 && (long)Cloud().Parameters["sample_time"]! == 20, "invalid request lost previous depth budgets or final source row");
        Console.WriteLine("PASS: depth/pinhole replay, source units, 5 Hz sampling, pixel/rate budgets, clears and rollback");
    }
    if (meshes)
    {
        void CheckMeshAt(float expectedHeight,long expectedSample,string phase)
        {
            var costmap=session.Scene.Representations.Single(e=>e.Parameters["entity_path"]?.ToString()=="/world/costmap");
            var costmapTile=new MeshTile(session.Blobs.Get(costmap.blob_ids[0])!);
            // The independently authored fixture has z=4+frame/20 and world z=30.
            // A nonterminal capped query at19 selects source frame10; endpoint20
            // must include its actual last row instead of retaining that earlier grid.
            var draw=costmap.Parameters["mesh_draws"]?.FirstOrDefault();
            if(draw!=null){
                Check(((JArray)draw["root_from_mesh"]!).Values<float>().SequenceEqual(new float[]{1,0,0,0,1,0,0,0,1,10,20,30}),"mesh world placement differs from source");
                Check(costmapTile.Max[2]==expectedHeight&&costmapTile.Max[2]+(float)draw["root_from_mesh"]![11]! ==expectedHeight+30,"canonical mesh "+phase+" geometry differs from source");
            }else Check(costmapTile.Max[2]==expectedHeight+30,"legacy mesh "+phase+" geometry differs from source");
            Check((long?)costmap.Parameters["sample_t"]==expectedSample,"mesh "+phase+" sample differs from source clock");
        }
        Task MeshSeek(long time)=>FixtureScene(new{type="time_request",t=time});
        CheckMeshAt(5,20,"endpoint");
        await MeshSeek(19);CheckMeshAt(4.5f,15,"nonterminal rate-grid");
        await MeshSeek(20);CheckMeshAt(5,20,"endpoint after reverse scrub");
        await MeshSeek(19);CheckMeshAt(4.5f,15,"budget-admission nonterminal");
        var accepted=session.Scene.Representations;
        foreach(var triangles in new[]{2,1}) {
            await session.SendAsync(new { type = "budget_request", budgets = new { max_triangles = triangles } }, deadline.Token);
            try{
                // Time facts and in-flight immutable blobs are not budget acknowledgements.
                while(await session.ReceiveAsync(deadline.Token)!="scene"){}
                throw new Exception("Topology/presence budget that removes a boundary was accepted");
            }catch(ControlRequestException error)when(error.Code=="request_failed"){}
            Check(ReferenceEquals(accepted,session.Scene.Representations),"Rejected mesh budget replaced visible source geometry");
        }
        await session.SendAsync(new { type = "budget_request", budgets = new { max_triangles = 3 } }, deadline.Token);
        while (await session.ReceiveAsync(deadline.Token) != "scene") { }
        Check(session.Scene.Representations.Where(e=>e.kind=="mesh").Sum(e=>e.density.delivered)==3,"Valid mesh budget lost a source partition");
        Check(session.Scene.Representations.Where(e=>e.kind=="mesh").All(e=>e.rate.delivered_hz==2 && e.rate.source_hz==3), "mesh rate reduction not reported");
        await MeshSeek(20);CheckMeshAt(5,20,"endpoint after budget rollback");
        Console.WriteLine("PASS: changed mesh on scrub, complete source surfaces, topology/presence budget rejection and atomic rollback");
    }
    var revision = session.SceneRevision; var retained = session.Scene.Entities;
    var id = retained.Values.First(e => e.kind == "points").blob_ids[0]; var cached = session.Blobs.Get(id);
    await session.SetViewsAsync(Array.Empty<uint>(), deadline.Token);
    while (await session.ReceiveAsync(deadline.Token) != "subscription") { }
    Check(session.SubscribedViews.Count == 0 && session.SceneRevision == revision && ReferenceEquals(session.Scene.Entities, retained), "hide replaced the scene");
    await session.SendAsync(new { type = "time_request", t = 0 }, deadline.Token);
    // The hide response contains a time fact before the cursor command response.
    do { await session.ReceiveAsync(deadline.Token); } while (session.Timeline.Current.t != 0);
    Check(session.SceneRevision == revision && ReferenceEquals(session.Blobs.Get(id), cached), "hidden scrub cleared the scene/cache");
    await session.SendAsync(new { type = "subscribe_request", views = new uint[] { 0 } }, deadline.Token);
    while (await session.ReceiveAsync(deadline.Token) != "scene") { }
    Check(session.SubscribedViews.SequenceEqual(new uint[] { 0 }) && session.SceneRevision == revision + 1, "show did not refresh the scene");
    Check(session.Scene.Representations.Where(e => e.kind == "points").Sum(e => e.density.source) == 6, "show used stale time");
    Console.WriteLine("PASS: hide/scrub/show preserves scene/cache while hidden and refreshes at the authoritative cursor");
}
