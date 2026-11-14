#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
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
    public sealed partial class RerunXRSession : IDisposable
    {
        public event Action<string?,long?,long>? SceneAccepted;
        public const string Protocol = "rerun-xr/1";
        public GeoPanels Maps{get;}=new GeoPanels();
        public Task SetGeoViewportAsync(uint view,double[] center,double zoom,ulong requestId,bool reset,CancellationToken cancellation){if((Hello?["extensions"]as JArray)?.Values<string>().Contains("geo_maps")!=true)throw new InvalidOperationException("Geo maps were not negotiated");if(center==null||center.Length!=2||center.Any(v=>double.IsNaN(v)||double.IsInfinity(v))||center[0]<-90||center[0]>90||double.IsNaN(zoom)||double.IsInfinity(zoom)||zoom<0||zoom>19)throw new ArgumentException("Invalid geographic viewport");return SendAsync(new{type="geo_view_request",view_id=view,center,zoom,request_id=requestId,reset},cancellation);}
        int maxPoints=8000000;
        public int MaxPoints {get=>maxPoints;set{BeforeConnection();if(value<1||value>8000000)throw new ArgumentOutOfRangeException(nameof(value));maxPoints=value;}}
        readonly Replay.WebSocketReplayTransport hostTransport = new Replay.WebSocketReplayTransport();
        bool connectionStarted;
        double? maxBitrateMbps=120;
        /// <summary>Normal app default120Mbps. Null is an explicit uncapped local/test profile.</summary>
        public double? MaxBitrateMbps {get=>maxBitrateMbps;set{BeforeConnection();ValidateNetworkLimit(value);maxBitrateMbps=value;}}
        static void ValidateNetworkLimit(double? value){if(value.HasValue&&(double.IsNaN(value.Value)||double.IsInfinity(value.Value)||value<1||value>1024))throw new ArgumentOutOfRangeException(nameof(value));}
        public bool NetworkNegotiated=>(Hello?["extensions"]as JArray)?.Values<string>().Contains("network_budget")==true;
        public JObject? NetworkStatus {get;private set;}
        readonly NetworkRateWindow networkRate=new NetworkRateWindow();
        public double? NetworkMegabitsPerSecond=>networkRate.MegabitsPerSecond;
        ulong networkRequestId,pendingNetworkRequest;
        public bool NetworkBudgetPending=>pendingNetworkRequest!=0;
        public ulong LastNetworkRequestId=>networkRequestId;
        public async Task SetNetworkBudgetAsync(double? mbps,CancellationToken cancellation){ValidateNetworkLimit(mbps);if(!NetworkNegotiated)throw new InvalidOperationException("Network budgets were not negotiated");if(NetworkBudgetPending)throw new InvalidOperationException("A network budget is awaiting transactional admission");var id=checked(++networkRequestId);pendingNetworkRequest=id;try{await SendAsync(new{type="network_budget_request",request_id=id,max_bitrate_mbps=mbps},cancellation);}catch{if(pendingNetworkRequest==id)pendingNetworkRequest=0;throw;}}
        public Task UpdateNetworkPoseAsync(object[] views,CancellationToken cancellation){if(!NetworkNegotiated)return Task.CompletedTask;if(views==null||views.Length>8)throw new ArgumentException("At most8 active spatial view poses");return SendAsync(new{type="client_pose",views},cancellation);}
        readonly NetworkSegments networkSegments=new NetworkSegments();
        readonly Dictionary<ulong,double> deferredBlobs=new Dictionary<ulong,double>();
        int disposed;
        readonly CancellationTokenSource connectionLifetime=new CancellationTokenSource();
        Connectivity.ConnectionCredentials? verifiedConnection;
        public Connectivity.ConnectionCredentials? VerifiedConnection=>verifiedConnection;
        string clientDevice="local_development";
        public string ClientDevice{get=>clientDevice;set{BeforeConnection();if(string.IsNullOrEmpty(value)||Encoding.UTF8.GetByteCount(value)>64||value.Any(char.IsControl))throw new ArgumentException("Invalid client device name");clientDevice=value;}}
        public async Task ConnectAsync(Connectivity.ConnectionCredentials credentials,CancellationToken cancellation)
        {
            if(credentials==null)throw new ArgumentNullException(nameof(credentials));
            BeforeConnection();credentials=await credentials.ResolveBootstrapAsync(cancellation);BeforeConnection();verifiedConnection=credentials;
            await ConnectAsync(credentials.Endpoint,credentials.Token,cancellation);
        }
        bool enableTypedDepth=true;
        /// <summary>Set before connecting to explicitly exercise legacy U16 depth peers/fixtures.</summary>
        public bool EnableSplats{get;set;}
        public int MaxSplats{get;set;}=1000000;public int MaxSplatShDegree{get;set;}
        public int MaxSplatGpuBytes{get;set;}=256*1024*1024;
        public bool EnableAudio {get;set;}=true;
        public AudioExtent? AudioNavigation{get;private set;}
        public event Action<AudioTarget,long>? AudioTargetReceived;
        public event Action? AudioStopped;
        readonly Dictionary<PresentationKey,(AudioTarget Target,long Ticks)> audioTargets=new Dictionary<PresentationKey,(AudioTarget,long)>();
        public IReadOnlyDictionary<PresentationKey,(AudioTarget Target,long Ticks)> AudioTargets=>audioTargets;
        public Task RequestAudioWindowAsync(PresentationKey key,long first,long end,CancellationToken cancellation)=>SendAsync(new{type="audio_window_request",view_id=key.ViewId,entity_idx=key.EntityIndex,first_frame=first,end_frame=end},cancellation);
        void StopAudio(){audioTargets.Clear();AudioNavigation=null;AudioStopped?.Invoke();}
        public bool EnableVolumes {get;set;}
        public SourceReplayState? ReplayState {get;private set;}
        public int MaxVolumeVoxels {get;set;}=16777216;
        public int MaxVolumeEdge {get;set;}=2048;
        public int MaxVolumeGpuBytes {get;set;}=128*1024*1024;
        public int VolumeStorageBytesPerVoxel {get;set;}=4;
        public bool EnableTypedDepth
        {
            get => enableTypedDepth;
            set { if(connectionStarted||hostTransport.State!=WebSocketState.None)throw new InvalidOperationException("Set depth negotiation before connecting");enableTypedDepth=value; }
        }
        string[] videoDecoderCodecs=Array.Empty<string>();
        int maxVideoStreams=2,maxVideoPixels=921600;
        void BeforeConnection(){if(disposed!=0)throw new ObjectDisposedException(nameof(RerunXRSession));if(connectionStarted||hostTransport.State!=WebSocketState.None)throw new InvalidOperationException("Configure session before connecting");}
        public string[] VideoDecoderCodecs
        {
            get=>(string[])videoDecoderCodecs.Clone();
            set { BeforeConnection();if(value==null || value.Length>5 || value.Distinct().Count()!=value.Length || value.Any(codec=>codec!="h264"&&codec!="h265"&&codec!="av1"&&codec!="vp8"&&codec!="vp9"))throw new ArgumentException("Invalid video decoder codecs");videoDecoderCodecs=(string[])value.Clone(); }
        }
        public int MaxVideoStreams {get=>maxVideoStreams;set{BeforeConnection();if(value<0||value>8)throw new ArgumentOutOfRangeException(nameof(value));maxVideoStreams=value;}}
        public int MaxVideoPixels {get=>maxVideoPixels;set{BeforeConnection();if(value<1||value>2_304_000)throw new ArgumentOutOfRangeException(nameof(value));maxVideoPixels=value;}}
        public VideoPlayback Videos {get;}=new VideoPlayback();
        public event Action<VideoStreamConfiguration>? VideoConfigured;
        public event Action<uint>? VideoSampleAvailable;
        public event Action<uint>? VideoEnded;
        public event Action<uint>? VideoStopped;
        public event Action<uint,long>? VideoTargetChanged;
        readonly ConcurrentQueue<(uint StreamId,ulong SampleId)> videoAcks=new ConcurrentQueue<(uint,ulong)>();
        void RequireVideoNegotiation()
        {
            if((int?)Hello?["minor"]!=1 || (Hello?["extensions"] as JArray)?.Values<string>().Contains("video_streams")!=true || videoDecoderCodecs.Length==0)throw new InvalidDataException("Video delivery was not negotiated");
        }
        void StopVideos()
        {
            var ids=Videos.Configurations.Select(config=>config.StreamId).ToArray();Videos.StopAll();
            while(videoAcks.TryDequeue(out _)){}
            foreach(var id in ids)VideoStopped?.Invoke(id);
        }
        /// <summary>May be called by a decoder worker after its input copy is consumed.
        /// The owner must pump FlushVideoAcksAsync even when paused.</summary>
        public void AcknowledgeVideoSample(uint streamId,ulong sampleId)=>videoAcks.Enqueue((streamId,sampleId));
        /// <summary>Report a current decoder failure on the session owner. The server
        /// replaces this source with a marked JPEG fallback; cancelled epochs are ignored.</summary>
        public Task ReportVideoFailureAsync(uint streamId,string reason,CancellationToken cancellation)
        {
            var config=Videos.Get(streamId);if(config==null)return Task.CompletedTask;
            if(string.IsNullOrEmpty(reason)||Encoding.UTF8.GetByteCount(reason)>2048)throw new ArgumentException("Invalid video decoder failure reason",nameof(reason));
            return SendAsync(new{type="video_failed",stream_id=streamId,entity_idx=config.EntityIdx,reason},cancellation);
        }
        public async Task FlushVideoAcksAsync(CancellationToken cancellation)
        {
            PumpResourceRequestSends();
            if(deferredBlobs.Any(pair=>pair.Value<=Now)){foreach(var id in deferredBlobs.Where(pair=>pair.Value<=Now).Select(pair=>pair.Key).ToArray())deferredBlobs.Remove(id);await RequestMissingAsync(cancellation);}
            while(videoAcks.TryDequeue(out var ack))
                if(Videos.Acknowledge(ack.StreamId,ack.SampleId))
                    await SendAsync(new{type="video_ack",stream_id=ack.StreamId,sample_id=ack.SampleId},cancellation);
        }
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly HashSet<ulong> outstandingBlobs = new HashSet<ulong>();
        readonly BoundedPrefetch boundedPrefetch=new BoundedPrefetch();
        readonly double epoch = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        readonly Dictionary<string,TimelineDensity> densities = new Dictionary<string,TimelineDensity>();
        public IReadOnlyDictionary<string,TimelineDensity> Densities => densities;
        public long DensityRevision { get; private set; }
        public SceneState Scene { get; private set; } = new SceneState();
        public BlobCache Blobs { get; private set; }
        public TimelineView Timeline { get; } = new TimelineView();
        public LiveSourceCatalog LiveSources {get;}=new LiveSourceCatalog();
        public ulong LiveRecordingRevision {get;private set;}
        public Task SetFollowLiveAsync(bool enabled,CancellationToken cancellation)=>SendAsync(LiveSourceCatalog.FollowRequest(Hello,enabled),cancellation);
        public event Action<uint,string>? CategoricalViewAcknowledged;
        public Task RequestCategoricalViewAsync(uint view,string epoch,JObject controls,CancellationToken cancellation){
            if(!SubscribedViews.Contains(view)||epoch.Length>128||epoch.Length==0)throw new ArgumentException("Invalid categorical view request");
            var entity=Scene.Representations.FirstOrDefault(e=>e.view_id==view&&(e.kind=="states"||e.kind=="bars"));if(entity==null)throw new InvalidOperationException("Categorical view is not presented");
            if(IsLocal&&entity.kind=="bars")return RequestLocalBarAsync(view,epoch,controls,cancellation);
            string extension=entity.kind=="states"?"state_timelines":"bar_charts";if((Hello?["extensions"]as JArray)?.Values<string>().Contains(extension)!=true)throw new InvalidOperationException("Categorical provider was not negotiated");
            return SendAsync(new{type="categorical_view_request",view_id=view,epoch,controls},cancellation);
        }
        readonly Dictionary<uint,(ulong Request,string Epoch)> tableRequests=new Dictionary<uint,(ulong,string)>();
        public ulong TableRequestSequence(uint view)=>tableRequests.TryGetValue(view,out var value)?value.Request:0;
        public event Action<TablePage>? TableReceived;
        public event Action<uint,ulong,string>? TableFailed;
        public async Task RequestTableAsync(uint view,ulong request,string epoch,JObject window,JObject? controls,CancellationToken cancellation)
        {
            if(!SupportsDataFeature("table_panels"))throw new InvalidOperationException("Table panels were not negotiated");
            if(!SubscribedViews.Contains(view)||request==0||string.IsNullOrEmpty(epoch)||epoch.Length>64)throw new ArgumentException("Invalid table request");
            if(tableRequests.TryGetValue(view,out var previous)&&request<=previous.Request)throw new ArgumentException("Table request IDs must increase");
            if(tableRequests.Count>=64&&!tableRequests.ContainsKey(view)){var obsolete=tableRequests.Keys.Where(id=>!SubscribedViews.Contains(id)).ToArray();foreach(var id in obsolete)tableRequests.Remove(id);if(tableRequests.Count>=64)throw new InvalidOperationException("Table request identity admission exceeded");}
            tableRequests[view]=(request,epoch);
            if(IsLocal){await RequestLocalTableAsync(view,request,epoch,window,controls,cancellation);return;}
            await SendAsync(new{type="table_request",view_id=view,request_id=request,epoch,window,controls},cancellation);
        }
        readonly Dictionary<uint,ulong> logRequests=new Dictionary<uint,ulong>();
        public event Action<RecordedLogPage>? TextLogReceived;
        public ulong TextLogRequestSequence(uint view)=>logRequests.TryGetValue(view,out var request)?request:0;
        public async Task RequestTextLogsAsync(uint viewId,ulong requestId,string severity,string search,JObject? before,JObject? after,CancellationToken cancellation)
        {
            if(!SupportsDataFeature("rich_series"))throw new InvalidOperationException("Rich panels were not negotiated");
            if(before!=null&&after!=null || PanelJson.Utf8Size(search)>256 || PanelJson.Utf8Size(severity)>64)throw new ArgumentException("Invalid log page request");
            if(!SubscribedViews.Contains(viewId))throw new InvalidOperationException("Log panel is hidden");
            if(logRequests.TryGetValue(viewId,out var previous)&&requestId<=previous)throw new ArgumentException("Log request IDs must increase");
            if(logRequests.Count>=64&&!logRequests.ContainsKey(viewId))throw new InvalidOperationException("Too many log views");
            logRequests[viewId]=requestId;
            if(IsLocal){await RequestLocalTextLogsAsync(viewId,requestId,severity,search,before,after,cancellation);return;}
            await SendAsync(new{type="textlog_request",view_id=viewId,request_id=requestId,store_id=(string?)Recording?["store_id"],timeline=Timeline.Current.timeline,t=Timeline.Current.t,limit=128,levels=severity=="ALL"?Array.Empty<string>():new[]{severity},filter=search,before,after},cancellation);
        }
        public bool EnableSelection{get;set;}=true;
        public SourceSelection? Selection{get;private set;}
        public event Action<SourceSelection>? SelectionReceived;
        public event Action<string,ulong,string>? SelectionControlRejected;
        public event Action<ulong,uint,EntityRate>? EntityRateReceived;
        PresentationKey expectedSelection;string? expectedPath,expectedOrigin,expectedRateClass,expectedInspectionClass;long expectedSelectionTime;ulong expectedOffer;uint expectedRateEntity;uint? expectedRateHz;
        ulong selectionRequest,selectionReserved,rateRequest;
        public void InvalidatePendingSelection()=>selectionReserved=checked(Math.Max(selectionReserved,selectionRequest)+1);
        public ulong ReserveSelectionRequestId()=>selectionReserved=checked(Math.Max(selectionReserved,selectionRequest)+1);JObject? pendingRate;
        public Task SelectAsync(PickResult hit,CancellationToken cancellation){if(hit.Kind==PickPrimitiveKind.Instance&&(Hello?["extensions"]as JArray)?.Values<string>().Contains("instance_picking")!=true)throw new InvalidOperationException("Instance picking was not negotiated");if((Hello?["extensions"]as JArray)?.Values<string>().Contains("selection")!=true)throw new InvalidOperationException("Selection was not negotiated");if(hit.OfferId==0)throw new ArgumentException("Captured selection epoch is unavailable");if(hit.RequestId<=selectionRequest)throw new ArgumentException("Selection request IDs must increase");expectedOffer=hit.OfferId;expectedInspectionClass=null;expectedSelection=hit.Key;expectedPath=hit.EntityPath;expectedOrigin=hit.SpaceOrigin;expectedSelectionTime=hit.SampleTime;selectionReserved=Math.Max(selectionReserved,hit.RequestId);selectionRequest=hit.RequestId;return SendAsync(hit.SelectionRequest(),cancellation);}
        public Task InspectAsync(ulong requestId,PresentationKey key,string path,long time,CancellationToken cancellation,string? rateClass=null){if((Hello?["extensions"]as JArray)?.Values<string>().Contains("selection")!=true)throw new InvalidOperationException("Selection was not negotiated");if(rateClass!=null&&!EntityRate.Classes.Contains(rateClass))throw new ArgumentException("Invalid inspection rate class");if(requestId<=selectionRequest)throw new ArgumentException("Selection request IDs must increase");expectedOffer=0;expectedInspectionClass=rateClass;expectedSelection=key;expectedPath=path;expectedOrigin=null;expectedSelectionTime=time;selectionReserved=Math.Max(selectionReserved,requestId);selectionRequest=requestId;return SendAsync(new{type="select_request",request_id=requestId,view_id=key.ViewId,entity_idx=key.EntityIndex,entity_path=path,sample_time=time,rate_class=rateClass,hit=(object?)null},cancellation);}
        public Task SetEntityRateAsync(ulong requestId,uint entityIndex,string rateClass,uint? hz,CancellationToken cancellation){if((Hello?["extensions"]as JArray)?.Values<string>().Contains("selection")!=true)throw new InvalidOperationException("Entity rates were not negotiated");if(requestId<=rateRequest||!EntityRate.Classes.Contains(rateClass)||hz.HasValue&&(hz<1||hz>30))throw new ArgumentException("Invalid entity rate request");expectedRateEntity=entityIndex;expectedRateClass=rateClass;expectedRateHz=hz;rateRequest=requestId;return SendAsync(new{type="rate_request",request_id=requestId,entity_idx=entityIndex,rate_class=rateClass,hz},cancellation);}
        public event Action<ulong>? BlobUnavailable;
        public string? PlaybackDiagnostic { get; private set; }
        public JObject? Hello { get; private set; }
        public JObject? Recording { get; private set; }
        public JObject? Blueprint { get; private set; }
        public BlueprintLayout? Layout { get; private set; }
        public long BlueprintRevision { get; private set; }
        public JArray Recordings { get; private set; } = new JArray();
        public RecordingBrowser RecordingBrowser {get;}=new RecordingBrowser();
        public IReadOnlyList<TimelineDefinition> Timelines { get; private set; } = Array.Empty<TimelineDefinition>();
        public IReadOnlyList<uint> SubscribedViews { get; private set; } = new uint[] { 0 };
        public long SceneRevision { get; private set; }
        public TimelineDefinition? ActiveTimeline => Timelines.FirstOrDefault(t => t.name == Timeline.Current.timeline);
        public double Now => epoch + clock.Elapsed.TotalSeconds;
        public WritebackCommands Writeback {get;}
        public Go2DemoSession Go2Demo {get;}
        public LinkCommands Links {get;}
        public event Action? LocalNavigationRequested;
        public async Task StopControlsAsync(CancellationToken cancellation)
        {
            if(Go2Demo.Enabled){try{await Go2Demo.StopAsync(cancellation);}catch(Exception error)when(error is OperationCanceledException||error is InvalidOperationException||error is IOException){}return;}
            if(!Writeback.Supports("stop"))return;
            try {await Writeback.StopAsync(cancellation);}catch(Exception error)when(error is OperationCanceledException||error is InvalidOperationException||error is IOException){}
        }
        readonly long blobBudget;
        public RerunXRSession(long blobBudget = 256 * 1024 * 1024) { this.blobBudget=blobBudget;Blobs = new BlobCache(blobBudget);Writeback=new WritebackCommands(SendAsync);Go2Demo=new Go2DemoSession(SendAsync,()=>Now);Links=new LinkCommands(SendAsync); }
        public async Task ConnectAsync(Uri endpoint, string token, CancellationToken cancellation)
        {
            if (endpoint.Scheme != "ws" && endpoint.Scheme != "wss") throw new ArgumentException("Expected WebSocket URI");
            if(endpoint.UserInfo.Length!=0||endpoint.Query.Length!=0||endpoint.Fragment.Length!=0)throw new ArgumentException("WebSocket credentials must be sent in the authenticated hello");
            if(endpoint.Scheme=="ws"&&!endpoint.IsLoopback)throw new ArgumentException("Remote hosts require secure pairing or a verified QR code");
            if(verifiedConnection!=null&&(endpoint!=verifiedConnection.Endpoint||!Connectivity.ConnectionCredentials.ConstantEqual(token,verifiedConnection.Token)))throw new ArgumentException("Connection does not match the paired host");
            cacheOrigin = endpoint.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped);
            BeforeConnection();connectionStarted=true;SourceGeneration++;
            using var connecting=CancellationTokenSource.CreateLinkedTokenSource(cancellation,connectionLifetime.Token);
            await hostTransport.ConnectAsync(endpoint, verifiedConnection, connecting.Token);
            if(Volatile.Read(ref disposed)!=0){hostTransport.Dispose();throw new ObjectDisposedException(nameof(RerunXRSession));}
            await SendAsync(new { type = "hello_request", protocol = Protocol, max_minor = 1, token, host_identity=verifiedConnection==null?null:new {server_id=verifiedConnection.ServerId,source_id=verifiedConnection.SourceId,certificate_sha256=verifiedConnection.CertificateSha256}, ts_client = Now,
                client = new { device = ClientDevice, app_version = "0.1.0", renderer = "unity" },
                extensions = new[] { "go2_demo", "network_budget", "geo_maps", "retained_placements", "state_timelines", "bar_charts", "component_mappings", "entity_attachments", "multi_view", "table_panels", "graph_panels", "tensor_slices", "recorded_blueprint", "metadata_chunks", "timeline_density", "paged_replay", "replay_prefetch", "live", "instance_poses", "capsule_dimensions", "transform_axes", "line_radii", "arrow_radii", "instance_picking", "rich_series" }.Concat(EnableZstd?new[]{"zstd"}:Array.Empty<string>()).Concat(EnableAudio?new[]{"audio_pcm"}:Array.Empty<string>()).Concat(EnableSelection?new[]{"selection"}:Array.Empty<string>()).Concat(EnableSplats?new[]{"splats"}:Array.Empty<string>()).Concat(EnableVolumes?new[]{"volumes","volume_f16"}:Array.Empty<string>()).Concat(EnableTypedDepth?new[]{"typed_depth"}:Array.Empty<string>()).Concat(videoDecoderCodecs.Length>0?new[]{"video_streams"}:Array.Empty<string>()).ToArray(), rates = new { points = 10 }, min_rates = 1, budgets = new { max_bitrate_mbps=MaxBitrateMbps, max_points = MaxPoints,max_video_streams=maxVideoStreams,max_video_px=maxVideoPixels, max_splats=MaxSplats,max_splat_sh_degree=MaxSplatShDegree,max_splat_gpu_bytes=MaxSplatGpuBytes,max_volume_voxels=MaxVolumeVoxels,max_volume_edge=MaxVolumeEdge,max_volume_gpu_bytes=MaxVolumeGpuBytes,volume_storage_bytes_per_voxel=VolumeStorageBytesPerVoxel }, decoders = videoDecoderCodecs }, cancellation);
        }
        long sourceControlGeneration;
        string? go2LiveAdmissionStore;
        ulong go2LiveAdmissionGeneration;
        bool Go2Negotiated=>Hello?["extensions"] is JArray values&&values.Values<string>().Contains("go2_demo");
        async Task AdmitGo2LiveAsync(CancellationToken cancellation)
        {
            // This is initial display-clock admission, not a replayed robot command.
            // Bind both endpoints' reported source and exact active native timeline.
            if(IsLocal||!Go2Negotiated||!LiveSourceCatalog.Negotiated(Hello)||!Go2Demo.Ready)return;
            var store=(string?)Recording?["store_id"];var source=(string?)Recording?["source_id"];var timeline=Go2Demo.Timeline;
            if(string.IsNullOrEmpty(store)||string.IsNullOrEmpty(source)||store!=Go2Demo.StoreId||string.IsNullOrEmpty(timeline)||Timeline.Current.timeline!=timeline||!Timelines.Any(t=>t.name==timeline&&!t.IsNavigation))return;
            var generation=Go2Demo.SourceGeneration;
            if(generation==0||go2LiveAdmissionStore==store&&go2LiveAdmissionGeneration==generation)return;
            // Stamp before awaiting transport; repeated/reordered state cannot replay admission.
            go2LiveAdmissionStore=store;go2LiveAdmissionGeneration=generation;
            if(Timeline.Current.mode=="follow_live")return;
            await SendControlWireAsync(LiveSourceCatalog.FollowRequest(Hello,true),sourceControlGeneration,cancellation);
        }
        public void InvalidateSourceControls(){sourceControlGeneration++;LocalNavigationRequested?.Invoke();Writeback.SourceChanged();Go2Demo.Invalidate("Recording changed");}
        static bool SourceControl(string? type)=>type=="time_request"||type=="step_request"||type=="subscribe_request"||type=="select_request"||type=="rate_request"||type=="plot_window_request"||type=="tensor_slice_request"||type=="table_request"||type=="categorical_view_request"||type=="graph_request"||type=="geo_view_request"||type=="client_pose"||type=="splat_view_request"||type=="textlog_request"||type=="audio_window_request";
        public async Task SendAsync(object message, CancellationToken cancellation)
        {
            if(IsLocal)throw new NotSupportedException("Use typed replay controls for a local package");
            var control=message as JObject??JObject.FromObject(message);
            var controlType=(string?)control["type"];var sourceGeneration=sourceControlGeneration;
            if(controlType=="recording_request"||controlType=="time_request"||controlType=="step_request"||controlType=="subscribe_request")
            {
                LocalNavigationRequested?.Invoke();Writeback.SourceChanged();Go2Demo.Invalidate("Recording changed");
                // Go2 view intents retire only this controller at the host, before scene work.
                // A passive subscribe/seek must never become a global Emergency Stop.
                if(!Go2Negotiated)await StopControlsAsync(cancellation);
            }
            await SendControlWireAsync(control,sourceGeneration,cancellation);
        }
        async Task SendControlWireAsync(JObject control,long sourceGeneration,CancellationToken cancellation)
        {
            var controlType=(string?)control["type"];
            var bytes = Encoding.UTF8.GetBytes(control.ToString(Formatting.None) + "\n");
            await hostTransport.SendAsync(bytes, () => {
                if(SourceControl(controlType)&&sourceGeneration!=sourceControlGeneration)throw new OperationCanceledException("Recording source changed before the control was sent");
            }, cancellation).ConfigureAwait(false);
        }
        Task<(WebSocketMessageType Kind, byte[] Bytes)> ReadFrameAsync(CancellationToken cancellation) => hostTransport.ReadFrameAsync(cancellation);
        readonly struct ReplayTransportFrame
        {
            public readonly WebSocketMessageType Kind;
            public readonly byte[] Bytes;
            public readonly long Serial;
            public readonly ulong TransferFence;
            public readonly bool PartialTransfer;
            public readonly TaskCompletionSource<bool>? Consumed;
            public readonly bool Pumped;
            public ReplayTransportFrame(WebSocketMessageType kind,byte[] bytes,long serial,ulong fence,bool partial,TaskCompletionSource<bool>? consumed=null,bool pumped=false)
            {Kind=kind;Bytes=bytes;Serial=serial;TransferFence=fence;PartialTransfer=partial;Consumed=consumed;Pumped=pumped;}
            public ReplayTransportFrame ForPump(TaskCompletionSource<bool>? consumed)=>new ReplayTransportFrame(Kind,Bytes,Serial,TransferFence,PartialTransfer,consumed,true);
        }
        const int MaximumReadyTransportFrames=32,MaximumQueuedTransportBytes=1024*1024;
        const int SmallTransportBinaryBytes=64*1024;
        long transportSerial;
        readonly object transportLookaheadGate=new object();
        readonly Queue<ReplayTransportFrame> readyTransportFrames=new Queue<ReplayTransportFrame>();
        Task? transportPump;
        Exception? transportPumpFailure;
        long queuedTransportBytes,borrowedTransportBytes;
        int borrowedTransportFrames;
        TaskCompletionSource<bool> transportChanged=NewTransportSignal();
        TaskCompletionSource<bool>? transportBarrier;
        int completedReceiveBurst;
        long currentFrameTransferFence;
        static TaskCompletionSource<bool> NewTransportSignal()=>new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void PulseTransportLocked(){var previous=transportChanged;transportChanged=NewTransportSignal();previous.TrySetResult(true);}
        void CheckReceiveLifetime(CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if(Volatile.Read(ref disposed)!=0)throw new ObjectDisposedException(nameof(RerunXRSession));
        }
        static void ObserveTransportFault(Task task)
        {
            _=task.ContinueWith(done=>{_ = done.Exception;},CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }
        void ClearTransportLookahead()
        {
            lock(transportLookaheadGate){
                foreach(var frame in readyTransportFrames)frame.Consumed?.TrySetCanceled();
                readyTransportFrames.Clear();queuedTransportBytes=borrowedTransportBytes=0;borrowedTransportFrames=0;
                transportBarrier?.TrySetCanceled();PulseTransportLocked();
            }
            var current=Interlocked.Exchange(ref resourceTransportRead,null);
            if(current!=null)ObserveTransportFault(current);
            resourceTransport.Consumed?.TrySetCanceled();resourceTransport=default;
        }
        async Task<ReplayTransportFrame> ReadTransportAsync(CancellationToken cancellation)
        {
            // Hello is consumed and negotiated on owner before any background read-ahead.
            if(Hello==null)return await ReadTransportCoreAsync(cancellation,NetworkNegotiated,ZstdNegotiated).ConfigureAwait(false);
            var negotiated=NetworkNegotiated;var compressed=ZstdNegotiated;
            lock(transportLookaheadGate){
                CheckReceiveLifetime(cancellation);
                if(transportPump==null){transportPump=Task.Run(()=>PumpTransportAsync(connectionLifetime.Token,negotiated,compressed));ObserveTransportFault(transportPump);}
            }
            while(true){
                Task changed;
                lock(transportLookaheadGate){
                    CheckReceiveLifetime(cancellation);
                    if(readyTransportFrames.Count!=0){var frame=readyTransportFrames.Dequeue();queuedTransportBytes-=frame.Bytes.LongLength;borrowedTransportBytes+=frame.Bytes.LongLength;borrowedTransportFrames++;return frame;}
                    if(transportPumpFailure!=null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(transportPumpFailure).Throw();
                    changed=transportChanged.Task;
                }
                await changed.ConfigureAwait(false);
            }
        }
        void ReleaseTransportFrame(ReplayTransportFrame frame)
        {
            if(!frame.Pumped)return;
            lock(transportLookaheadGate){
                if(Volatile.Read(ref disposed)==0){borrowedTransportFrames--;borrowedTransportBytes-=frame.Bytes.LongLength;}
                frame.Consumed?.TrySetResult(true);PulseTransportLocked();
            }
        }
        async Task PumpTransportAsync(CancellationToken cancellation,bool negotiated,bool compressed)
        {
            try{
                while(true){
                    // Reserve a frame slot before reading. One in-flight canonical frame is
                    // still bounded by the existing wire/decompression limits.
                    while(true){Task changed;lock(transportLookaheadGate){CheckReceiveLifetime(cancellation);if(readyTransportFrames.Count+borrowedTransportFrames<MaximumReadyTransportFrames&&queuedTransportBytes+borrowedTransportBytes<MaximumQueuedTransportBytes)break;changed=transportChanged.Task;}await changed.ConfigureAwait(false);}
                    var frame=await ReadTransportCoreAsync(cancellation,negotiated,compressed).ConfigureAwait(false);
                    bool barrier=frame.PartialTransfer||frame.Bytes.Length>MaximumQueuedTransportBytes||frame.Kind==WebSocketMessageType.Binary&&frame.Bytes.Length>SmallTransportBinaryBytes;
                    TaskCompletionSource<bool>? consumed=barrier?NewTransportSignal():null;
                    frame=frame.ForPump(consumed);
                    while(true){
                        Task changed;
                        lock(transportLookaheadGate){
                            CheckReceiveLifetime(cancellation);
                            // A frame larger than the queue budget gets exclusive admission,
                            // followed by an owner-consumption barrier, never a second large read.
                            bool fits=frame.Bytes.Length>MaximumQueuedTransportBytes?readyTransportFrames.Count+borrowedTransportFrames==0:queuedTransportBytes+borrowedTransportBytes+frame.Bytes.LongLength<=MaximumQueuedTransportBytes;
                            if(fits&&readyTransportFrames.Count+borrowedTransportFrames<MaximumReadyTransportFrames){
                                readyTransportFrames.Enqueue(frame);queuedTransportBytes+=frame.Bytes.LongLength;transportBarrier=consumed;PulseTransportLocked();break;
                            }
                            changed=transportChanged.Task;
                        }
                        await changed.ConfigureAwait(false);
                    }
                    if(consumed!=null){await consumed.Task.ConfigureAwait(false);lock(transportLookaheadGate){if(ReferenceEquals(transportBarrier,consumed))transportBarrier=null;}}
                }
            }catch(Exception error){lock(transportLookaheadGate){transportPumpFailure=error;PulseTransportLocked();}}
        }
        async Task<ReplayTransportFrame> ReadTransportCoreAsync(CancellationToken cancellation,bool negotiated,bool compressed)
        {
            try {
                while(true){var frame=await ReadFrameAsync(cancellation).ConfigureAwait(false);
                    if(frame.Kind==WebSocketMessageType.Binary&&NetworkSegments.IsSegment(frame.Bytes)){
                        NetworkFrame? complete;
                        lock(networkSegments){if(Volatile.Read(ref disposed)!=0)throw new ObjectDisposedException(nameof(RerunXRSession));complete=networkSegments.Accept(frame.Bytes,negotiated);}
                        if(!complete.HasValue)continue;
                        frame=(complete.Value.Text?WebSocketMessageType.Text:WebSocketMessageType.Binary,complete.Value.Bytes);
                    }
                    long serial=Interlocked.Increment(ref transportSerial);
                    ReplayTrace.Record(ReplayStage.WireFrame,SourceGeneration,QueryGeneration,serial,value:frame.Bytes.Length);
                    // Immutable decompression belongs to the bounded transport worker. Returning to
                    // Unity between socket completion and decompression adds an owner frame per blob.
                    if(frame.Kind==WebSocketMessageType.Binary){
                        ReplayTrace.Record(ReplayStage.InflateStart,SourceGeneration,QueryGeneration,serial);
                        using(var timing=new ReplayTrace.Scope(ReplayStage.InflateEnd,SourceGeneration,QueryGeneration,serial))frame=(frame.Kind,await BinaryFrameCompression.DecodeAsync(frame.Bytes,compressed,cancellation).ConfigureAwait(false));
                    }
                    // Capture this logical frame's fence before the pump can read a successor.
                    // Owner cancellation validation must never use a future queued transfer's ID.
                    lock(networkSegments)return new ReplayTransportFrame(frame.Kind,frame.Bytes,serial,networkSegments.LatestKnownTransferId,networkSegments.ActiveCount!=0);
                }
            }catch{lock(networkSegments)networkSegments.Clear();throw;}
        }
        bool enableZstd=true;
        public bool EnableZstd {get=>enableZstd;set{BeforeConnection();enableZstd=value;}}
        public bool ZstdNegotiated => enableZstd && ((int?)Hello?["minor"]??0)>=1 && (Hello?["extensions"] as JArray)?.Values<string>().Contains("zstd")==true;
        public async Task<string> ReceiveAsync(CancellationToken cancellation)
        {
            CheckReceiveLifetime(cancellation);
            PumpResourceRequestSends();
            // Keep the transport/cache race and typed publication in this one owner-context method.
            // Completing a nested async wrapper must not consume another Unity frame per message.
            resourceTransportRead ??= ReadTransportAsync(connectionLifetime.Token);
            if(resourceTransportRead.IsCompleted){if(++completedReceiveBurst>=MaximumReadyTransportFrames){completedReceiveBurst=0;await Task.Yield();}}
            else completedReceiveBurst=0;
            while (true) {
                CheckReceiveLifetime(cancellation);
                PumpResourceRequestSends();
                var currentRead=resourceTransportRead??throw new ObjectDisposedException(nameof(RerunXRSession));
                if (currentRead.IsCompleted) {
                    var complete=await currentRead;
                    CheckReceiveLifetime(cancellation);
                    resourceTransport=complete;
                    resourceTransportRead = null;
                    break;
                }
                var published = await CompleteResourceLookupsAsync(cancellation);
                CheckReceiveLifetime(cancellation);
                if (published != null) return published;
                var canceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (cancellation.Register(() => canceled.TrySetCanceled())) {
                    var waits = resourceLookups.Values.Cast<Task>().Concat(new Task[] { currentRead, canceled.Task });
                    if(resourceRequestSend!=null)waits=waits.Append(resourceRequestSend);
                    await Task.WhenAny(waits);
                }
            }
            CheckReceiveLifetime(cancellation);
            var frame = TakeResourceTransport();
            try{
            var bytes = frame.Bytes;
            ReplayTrace.Record(ReplayStage.ReceiveStart,SourceGeneration,QueryGeneration,frame.Serial,value:bytes.Length);
            using var receiveTiming=new ReplayTrace.Scope(ReplayStage.ReceiveEnd,SourceGeneration,QueryGeneration,frame.Serial);
            if (frame.Kind == WebSocketMessageType.Binary)
            {
                CheckReceiveLifetime(cancellation);
                var header = BinaryHeader.Read(bytes);
                if (header.FourCC == "VSMP") {
                        RequireVideoNegotiation();
                        if(bytes.Length>VideoPlayback.WindowBytes)throw new InvalidDataException("Video sample exceeds negotiated input window");
                        var videoSample=new VideoSample(bytes);
                        CheckReceiveLifetime(cancellation);
                        if(Videos.Receive(videoSample))VideoSampleAvailable?.Invoke(videoSample.StreamId);
                        return "VSMP";
                }
                ValidateResourceFrame(header, bytes);
                CheckReceiveLifetime(cancellation);
                PublishResourceFrame(header, bytes);
                RememberResource(header, bytes);
                await RequestMissingAsync(cancellation);
                return header.FourCC;
            }
            if (bytes.Length > 4 * 1024 * 1024) throw new InvalidDataException("Control frame exceeds session limit");
            var text = new UTF8Encoding(false, true).GetString(bytes);
            if (!text.EndsWith("\n", StringComparison.Ordinal)) throw new InvalidDataException("Control frame is missing newline");
            var receivedMessage=StrictJson.ControlObject(text);var receivedType=(string?)receivedMessage["type"]??throw new InvalidDataException("Control frame has no type");
            if(receivedType.StartsWith("metadata_",StringComparison.Ordinal)&&(Hello?["extensions"] as JArray)?.Values<string>().Contains("metadata_chunks")!=true)throw new InvalidDataException("Catalog chunks were not negotiated");
            CheckReceiveLifetime(cancellation);
            var message=metadataTransfer.Accept(receivedMessage);if(message==null)return receivedType;
            var type=(string?)message["type"]??throw new InvalidDataException("Control frame has no type");
            switch (type)
            {
                case "network_cancel":
                    if(!NetworkNegotiated)throw new InvalidDataException("Network cancellation was not negotiated");
                    var cancelledFrame=new NetworkCancellation(message);
                    if(cancelledFrame.Started){
                        if(cancelledFrame.TransferId>unchecked((ulong)Interlocked.Read(ref currentFrameTransferFence)))throw new InvalidDataException("Cancellation references a future network transfer");
                        lock(networkSegments)networkSegments.Cancel(cancelledFrame.TransferId);
                    }
                    if(cancelledFrame.BlobId.HasValue){var cancelled=cancelledFrame.BlobId.Value;outstandingBlobs.Remove(cancelled);if(deferredBlobs.Count<256||deferredBlobs.ContainsKey(cancelled))deferredBlobs[cancelled]=Now+.25;}
                    break;
                case "blob_deferred":
                    if(!NetworkNegotiated)throw new InvalidDataException("Network deferral was not negotiated");
                    var deferred=StrictJson.Unsigned64(message["blob_id"]);var retry=(int?)message["retry_after_ms"];
                    if(retry!=250||!outstandingBlobs.Remove(deferred)||deferredBlobs.Count>=256&&!deferredBlobs.ContainsKey(deferred))throw new InvalidDataException("Invalid blob deferral");
                    deferredBlobs[deferred]=Now+.25;break;
                case "network_status":
                    if(!NetworkNegotiated)throw new InvalidDataException("Network telemetry was not negotiated");
                    foreach(var key in new[]{"wire_bytes","messages","segments","queued_bytes","peak_queue_bytes"})_ = StrictJson.Unsigned64(message[key]);
                    if(message["budget"]?.Type!=JTokenType.Object||message["ts_server"]?.Type!=JTokenType.Float&&message["ts_server"]?.Type!=JTokenType.Integer)throw new InvalidDataException("Invalid network telemetry");
                    if(message["budget"]?["request_id"]?.Type==JTokenType.Integer){var networkAck=StrictJson.Unsigned64(message["budget"]!["request_id"]);if(networkAck>networkRequestId)throw new InvalidDataException("Unknown network acknowledgement");}
                    var measuredNetwork=new NetworkTelemetry(message);networkRate.Apply(measuredNetwork);NetworkStatus=message;
                    if(message["budget"]?["request_id"]?.Type==JTokenType.Integer&&StrictJson.Unsigned64(message["budget"]!["request_id"])==pendingNetworkRequest)pendingNetworkRequest=0;break;
                case "network_budget_ack":
                    if(!NetworkNegotiated||StrictJson.Unsigned64(message["request_id"])==0||StrictJson.Unsigned64(message["request_id"])>networkRequestId)throw new InvalidDataException("Unknown network transaction");break;
                case "go2_state":Go2Demo.ReceiveState(message);break;
                case "go2_result":Go2Demo.ReceiveResult(message);break;
                case "writeback":Writeback.Receive(message);break;
                case "navigation_pose":Writeback.ReceivePose(message);break;
                case "link_result":Links.ReceiveResult(message);break;
                case "link_revoked":Links.Revoke((string?)message["reason"]??"Link revoked");break;
                case "link_update":
                    if(!Links.ReceiveFrame(message))break;
                    // An imported explicit navigation also revoked the server actor lease.
                    // Clear held local input so the next UI frame cannot resume old motion.
                    LocalNavigationRequested?.Invoke();Writeback.SourceChanged();Go2Demo.Invalidate("Recording changed");break;
                case "capabilities":
                    if(message["capabilities"] is JObject changes){if(changes["writeback"] is JObject robot)Writeback.Configure(robot);if(changes["viewer_sync"] is JObject link)Links.Configure(link);}break;
                case "hello":
                    verifiedConnection?.ValidateHello(message);
                    Hello = message;
                    Go2Demo.Negotiate(message);Writeback.Configure(message["capabilities"]?["writeback"] as JObject);Links.Configure(message["capabilities"]?["viewer_sync"] as JObject);
                    var sync = message["time_sync"] ?? throw new InvalidDataException("Missing clock sync");
                    Timeline.Synchronize((double)sync["ts_client"]!, (double)sync["ts_server"]!, Now); break;
                case "replay_state":
                    if((int?)Hello?["minor"]!=1 || (Hello?["extensions"] as JArray)?.Values<string>().Contains("paged_replay")!=true)throw new InvalidDataException("Paged replay progress was not negotiated");
                    ReplayState=SourceReplayState.Read(message);break;
                case "prefetch":
                    if((int?)Hello?["minor"]!=1 || (Hello?["extensions"] as JArray)?.Values<string>().Contains("replay_prefetch")!=true)throw new InvalidDataException("Replay prefetch was not negotiated");
                    var future=ReplayPrefetchNotice.Read(message);
                    if(future.Matches(Recording,Scene)){boundedPrefetch.SetHints(future.Resources);await RequestMissingAsync(cancellation);}
                    break;
                case "audio_extent":
                    if((Hello?["extensions"]as JArray)?.Values<string>().Contains("audio_pcm")!=true)throw new InvalidDataException("Audio extent was not negotiated");
                    var audioExtent=new AudioExtent(message);var audioClock=Timelines.FirstOrDefault(t=>t.name==audioExtent.Timeline)??throw new InvalidDataException("Unknown audio clock");if(audioClock.IsNavigation||audioClock.Bounds.Start!=audioExtent.NativeStart||audioClock.Bounds.End!=audioExtent.NativeEnd)throw new InvalidDataException("Derived audio extent differs from original clock");AudioNavigation=audioExtent;break;
                case "audio_target":
                    if((Hello?["extensions"]as JArray)?.Values<string>().Contains("audio_pcm")!=true)throw new InvalidDataException("Audio target was not negotiated");
                    var audioTarget=new AudioTarget(message);var audioSource=Scene.Representations.FirstOrDefault(v=>v.kind=="audio"&&v.Key.Equals(audioTarget.Key));if(audioSource==null)break;var typedAudio=new RecordedAudio(audioSource.view_id,audioSource.entity_idx,audioSource.Parameters["audio"]as JObject??throw new InvalidDataException("Missing audio metadata"));if(audioTarget.Epoch!=typedAudio.Epoch)break;if(audioTargets.TryGetValue(audioTarget.Key,out var priorAudio)&&priorAudio.Target.Epoch==audioTarget.Epoch&&priorAudio.Target.Sequence>=audioTarget.Sequence)break;long targetTicks=Stopwatch.GetTimestamp();audioTargets[audioTarget.Key]=(audioTarget,targetTicks);AudioTargetReceived?.Invoke(audioTarget,targetTicks);break;
                case "recordings":
                    var recordingCatalog=message["recordings"] as JArray??throw new InvalidDataException("Invalid recording catalog");
                    RecordingBrowser.ApplyCatalog(recordingCatalog);Recordings=(JArray)recordingCatalog.DeepClone();break;
                case "recording":
                    if(message["store_id"]?.Type!=JTokenType.String||string.IsNullOrWhiteSpace((string?)message["store_id"])||((string)message["store_id"]!).Length>2048||((string)message["store_id"]!).Any(char.IsControl))throw new InvalidDataException("Invalid recording identity");
                    foreach(var definition in (message["timelines"] as JArray)??throw new InvalidDataException("Missing timeline metadata"))TimelineDefinition.ValidateNavigationToken(definition);
                    var timelines = message["timelines"]?.ToObject<TimelineDefinition[]>() ?? throw new InvalidDataException("Missing timeline metadata");
                    if (timelines.Length == 0 || timelines.Any(t => string.IsNullOrEmpty(t.name)) || timelines.Select(t => t.name).Distinct().Count() != timelines.Length)
                        throw new InvalidDataException("Invalid timeline catalog");
                    foreach (var definition in timelines) _ = definition.Bounds;
                    if(timelines.Any(d=>d.IsNavigation)&&timelines.Length!=1)throw new InvalidDataException("Static navigation cannot masquerade as a recorded source clock");
                    sourceControlGeneration++;Selection=null;selectionRequest=selectionReserved=rateRequest=0;pendingRate=null;
                    Maps.Clear();
                    presentationLoans.Clear(); outstandingBlobs.Clear(); deferredBlobs.Clear();boundedPrefetch.Clear();
                    densities.Clear(); DensityRevision++; logRequests.Clear(); tableRequests.Clear();
                    StopVideos();StopAudio();
                    Scene.Reset();Blobs.SetRequired(Array.Empty<ulong>());Blueprint=null;Layout=null;BlueprintRevision++;SubscribedViews=Array.Empty<uint>();SceneRevision++;
                    ResetResourceLookups(message);
                    Recording = message; Timelines = timelines; LiveRecordingRevision=0; RecordingBrowser.ObserveRecording((string?)message["store_id"]??throw new InvalidDataException("Missing recording identity"));break;
                case "source_state":
                    if(!LiveSourceCatalog.Negotiated(Hello))throw new InvalidDataException("Live source state was not negotiated");
                    LiveSources.Apply(message);break;
                case "recording_update":
                    if(!LiveSourceCatalog.Negotiated(Hello)||Recording==null)throw new InvalidDataException("Live recording update was not negotiated/activated");
                    var delta=LiveRecordingDelta.Read(Recording,message);
                    if(delta.Revision<LiveRecordingRevision)break;
                    if(delta.Revision==LiveRecordingRevision&&LiveRecordingRevision!=0){if(!JToken.DeepEquals(delta.Recording,Recording))throw new InvalidDataException("Conflicting live recording revision");break;}
                    foreach(var oldDensity in densities.Keys.ToArray()) {
                        var nextDefinition=delta.Timelines.FirstOrDefault(value=>value.name==oldDensity);
                        if(nextDefinition==null||densities[oldDensity].Bounds.Start!=nextDefinition.Bounds.Start||densities[oldDensity].Bounds.End!=nextDefinition.Bounds.End){densities.Remove(oldDensity);DensityRevision++;}
                    }
                    Recording=delta.Recording;Timelines=delta.Timelines;LiveRecordingRevision=delta.Revision;break;
                case "subscription":
                    var views = message["views"]?.ToObject<uint[]>() ?? throw new InvalidDataException("Missing subscription views");
                    if (views.Distinct().Count() != views.Length || views.Any(v => (Blueprint?["views"] as JArray)?.Any(view => (uint?)view["view_id"] == v) != true)) throw new InvalidDataException("Unknown subscription view");
                    SubscribedViews = views; Maps.RetainViews(views.Where(view=>Scene.Representations.Any(e=>e.kind=="geo"&&e.view_id==view)));break;
                case "timeline_density":
                    if((Hello?["extensions"] as JArray)?.Values<string>().Contains("timeline_density")!=true)throw new InvalidDataException("Timeline density was not negotiated");
                    var densityName=(string?)message["timeline"];
                    var densityDefinition=Timelines.FirstOrDefault(value=>value.name==densityName) ?? throw new InvalidDataException("Unknown density timeline");
                    var density=TimelineDensity.Read(message,densityDefinition);
                    densities[density.Timeline]=density;
                    densityDefinition.range=new[]{density.Bounds.Start,density.Bounds.End};
                    DensityRevision++;
                    break;
                case "video_stream":
                    RequireVideoNegotiation();
                    var videoConfig=VideoStreamConfiguration.Read(message);
                    var videoCodec=videoConfig.Codec.ToString().ToLowerInvariant();
                    if(!videoDecoderCodecs.Contains(videoCodec) || (long)videoConfig.Width*videoConfig.Height>maxVideoPixels)throw new InvalidDataException("Video decoder/pixel limit exceeded");
                    var replaced=Videos.Configure(videoConfig,maxVideoStreams);
                    if(replaced.HasValue)VideoStopped?.Invoke(replaced.Value);
                    VideoConfigured?.Invoke(videoConfig);
                    break;
                case "video_target":
                    RequireVideoNegotiation();
                    var targetStream=VideoStreamConfiguration.UInt(message["stream_id"]);
                    var targetPts=VideoStreamConfiguration.Signed(message["target_pts"]);
                    if(Videos.Get(targetStream)!=null){Videos.SetTarget(targetStream,targetPts);VideoTargetChanged?.Invoke(targetStream,targetPts);}
                    break;
                case "video_end":
                    RequireVideoNegotiation();
                    var ended=VideoStreamConfiguration.UInt(message["stream_id"]);
                    if(Videos.End(ended))VideoEnded?.Invoke(ended);
                    break;
                case "video_stop":
                    RequireVideoNegotiation();
                    var stopped=VideoStreamConfiguration.UInt(message["stream_id"]);
                    if(Videos.Stop(stopped))VideoStopped?.Invoke(stopped);
                    break;
                case "categorical_view_ack":
                    CategoricalViewAcknowledged?.Invoke(PanelJson.UInt(message["view_id"]),PanelJson.Text(message["epoch"],128));break;
                case "table_page":
                    if((Hello?["extensions"]as JArray)?.Values<string>().Contains("table_panels")!=true)throw new InvalidDataException("Tables were not negotiated");
                    PublishTablePage(TablePage.Read(message));
                    break;
                case "table_error":
                    if((Hello?["extensions"]as JArray)?.Values<string>().Contains("table_panels")!=true)throw new InvalidDataException("Tables were not negotiated");
                    var tableView=TablePanel.UInt(message["view_id"],"view");var tableId=StrictJson.Unsigned64(message["request_id"]);var tableEpoch=TablePanel.Text(message["epoch"],64,"epoch");var tableError=TablePanel.Text(message["message"],4096,"error");
                    if(tableRequests.TryGetValue(tableView,out var tableRejected)&&tableRejected.Request==tableId&&tableRejected.Epoch==tableEpoch&&SubscribedViews.Contains(tableView))TableFailed?.Invoke(tableView,tableId,tableError);
                    break;
                case "textlog":
                    if((Hello?["extensions"] as JArray)?.Values<string>().Contains("rich_series")!=true)throw new InvalidDataException("Rich panels were not negotiated");
                    if((string?)message["store_id"]!=(string?)Recording?["store_id"]||(string?)message["timeline"]!=Timeline.Current.timeline)break;
                    var logPage=RecordedLogPage.Read(message);
                    if(logRequests.TryGetValue(logPage.ViewId,out var expected)&&expected==logPage.RequestId&&SubscribedViews.Contains(logPage.ViewId))TextLogReceived?.Invoke(logPage);
                    break;
                case "selection":
                    if((Hello?["extensions"]as JArray)?.Values<string>().Contains("selection")!=true)throw new InvalidDataException("Selection was not negotiated");
                    if((string?)(message["hit"] as JObject)?["kind"]=="instance"&&(Hello?["extensions"]as JArray)?.Values<string>().Contains("instance_picking")!=true)throw new InvalidDataException("Instance picking was not negotiated");var selected=new SourceSelection(message);if(selected.RequestId==selectionRequest&&selected.RequestId==selectionReserved){if(!selected.Key.Equals(expectedSelection)||selected.Path!=expectedPath||expectedOrigin!=null&&selected.SpaceOrigin!=expectedOrigin||selected.Time!=expectedSelectionTime||expectedOffer!=0&&selected.OfferId!=expectedOffer||expectedInspectionClass!=null&&selected.Rate?.Class!=expectedInspectionClass)throw new InvalidDataException("Selection response differs from requested source/view/frame");Selection=selected;SelectionReceived?.Invoke(selected);}break;
                case "rate":
                    if((Hello?["extensions"]as JArray)?.Values<string>().Contains("selection")!=true)throw new InvalidDataException("Entity rates were not negotiated");
                    var acknowledgedRate=new EntityRate(message);if(StrictJson.Unsigned64(message["request_id"])==rateRequest){if(StrictJson.Unsigned64(message["entity_idx"])!=expectedRateEntity||acknowledgedRate.Class!=expectedRateClass||acknowledgedRate.Desired!=expectedRateHz)throw new InvalidDataException("Entity rate acknowledgement differs from request");pendingRate=(JObject)message.DeepClone();}break;
                case "blueprint":
                    var layout=BlueprintLayout.Read(message);
                    Blueprint=message; Layout=layout; BlueprintRevision++; break;
                case "time":
                    var authoritativeTime=message.ToObject<TimeSnapshot>()??throw new InvalidDataException("Invalid time");
                    if(Timelines.Any(d=>d.IsNavigation)&&(Timelines[0].name!=authoritativeTime.timeline||(authoritativeTime.t!=0||authoritativeTime.mode!="paused"||authoritativeTime.speed!=1)))throw new InvalidDataException("Derived static navigation received temporal playback");
                    Timeline.Apply(authoritativeTime);if(Recording?["store_id"] is JToken source)Links.SetSource((string)source!,authoritativeTime.timeline);break;
                case "geo":
                    if((int?)Hello?["minor"]!=1||(Hello?["extensions"]as JArray)?.Values<string>().Contains("geo_maps")!=true)throw new InvalidDataException("Geo maps were not negotiated");
                    Maps.Apply(message,(string?)Recording?["store_id"]??throw new InvalidDataException("Geo arrived before recording"));
                    Blobs.SetRequired(Scene.Representations.SelectMany(e=>e.blob_ids.Concat(e.resource_blob_ids)).Concat(presentationResources).Concat(Maps.RequiredBlobIds));
                    await RequestMissingAsync(cancellation);break;
                case "scene":
                    foreach(var name in new[]{"splat_gpu_bytes","max_splats","max_splat_sh_degree"})if(message[name]!=null&&message[name]!.Type!=JTokenType.Integer)throw new InvalidDataException("Splat budget must be an integer");
                    if(message["volume_gpu_bytes"]!=null&&message["volume_gpu_bytes"]!.Type!=JTokenType.Integer)throw new InvalidDataException("Volume GPU budget must be an integer");
                    foreach(var index in message.SelectTokens("entities[*].labels[*].pose_index").Concat(message.SelectTokens("entities[*].attachments[*].labels[*].pose_index")))
                        if(StrictJson.Unsigned64(index)>uint.MaxValue)throw new InvalidDataException("Label pose index exceeds source range");
                    if(message.SelectTokens("entities[*].kind").Concat(message.SelectTokens("entities[*].attachments[*].kind")).Any(kind=>(string?)kind=="text_log"||(string?)kind=="text_document"||(string?)kind=="panel_diagnostic")&&(Hello?["extensions"] as JArray)?.Values<string>().Contains("rich_series")!=true)throw new InvalidDataException("Rich panels were not negotiated");
                    var snapshot = message.ToObject<SceneSnapshot>() ?? throw new InvalidDataException("Invalid scene");
                    if(snapshot.entities==null || snapshot.entities.Any(entity=>entity==null))throw new InvalidDataException("Invalid scene entities");
                    if (snapshot.entities.Any(e => e.attachments != null && e.attachments.Length > 0) &&
                        (Hello?["extensions"] as JArray)?.Values<string>().Contains("entity_attachments") != true)
                        throw new InvalidDataException("Entity attachments were not negotiated");
                    if(snapshot.entities.Any(entity=>entity!=null&&(entity.kind=="depth_panel"||entity.attachments?.Any(part=>part!=null&&part.kind=="depth_panel")==true)) &&
                        ((int?)Hello?["minor"]!=1 || (Hello?["extensions"] as JArray)?.Values<string>().Contains("typed_depth")!=true))throw new InvalidDataException("Depth panels were not negotiated");
                    if((Hello?["extensions"] as JArray)?.Values<string>().Contains("instance_poses")!=true && snapshot.entities.SelectMany(entity=>new ScenePart[]{entity}.Concat(entity.attachments??Array.Empty<ScenePart>())).Any(part=>part.Parameters?["pose_blob_id"]!=null||(part.Parameters?["mesh_draws"] as JArray)?.OfType<JObject>().Any(draw=>draw["pose_blob_id"]!=null)==true))throw new InvalidDataException("Pose presentation was not negotiated");
                    foreach(var tensor in snapshot.entities.SelectMany(entity=>new ScenePart[]{entity}.Concat(entity.attachments??Array.Empty<ScenePart>())).Where(part=>part.kind=="tensor_panel")) {
                        if((Hello?["extensions"] as JArray)?.Values<string>().Contains("tensor_slices")!=true)throw new InvalidDataException("Tensor panels were not negotiated");
                        _=new TensorParameters(tensor.Parameters);
                    }
                    if(snapshot.entities.SelectMany(entity=>new ScenePart[]{entity}.Concat(entity.attachments??Array.Empty<ScenePart>())).Any(part=>part.kind=="volume")&&(Hello?["extensions"] as JArray)?.Values<string>().Contains("volumes")!=true)throw new InvalidDataException("Volumes were not negotiated");
                    if(snapshot.entities.SelectMany(entity=>new ScenePart[]{entity}.Concat(entity.attachments??Array.Empty<ScenePart>())).Any(part=>part.kind=="splats")&&(Hello?["extensions"]as JArray)?.Values<string>().Contains("splats")!=true)throw new InvalidDataException("Splats were not negotiated");
                    var tableViews=new HashSet<uint>();
                    foreach(var tableEntity in snapshot.entities){foreach(var part in new ScenePart[]{tableEntity}.Concat(tableEntity.attachments??Array.Empty<ScenePart>()).Where(p=>p.kind=="table")){
                        if((Hello?["extensions"]as JArray)?.Values<string>().Contains("table_panels")!=true)throw new InvalidDataException("Tables were not negotiated");
                        if(!tableViews.Add(tableEntity.view_id)||tableViews.Count>8)throw new InvalidDataException("Table panel admission exceeded");
                        _=TablePanel.Read(tableEntity.view_id,tableEntity.entity_idx,part.Parameters["table"]as JObject);
                    }}
                    var audioCount=0;foreach(var entity in snapshot.entities)foreach(var part in new ScenePart[]{entity}.Concat(entity.attachments??Array.Empty<ScenePart>()).Where(p=>p.kind=="audio")){if((Hello?["extensions"]as JArray)?.Values<string>().Contains("audio_pcm")!=true||++audioCount>8)throw new InvalidDataException("Audio voice admission/negotiation invalid");_=new RecordedAudio(entity.view_id,entity.entity_idx,part.Parameters["audio"]as JObject??throw new InvalidDataException("Missing audio source"));}
                    var graphCount=0;var graphBytes=0;var graphViews=new HashSet<uint>();
                    foreach(var entity in snapshot.entities){foreach(var part in new ScenePart[]{entity}.Concat(entity.attachments??Array.Empty<ScenePart>()).Where(p=>p.kind=="graph")){
                        if((Hello?["extensions"] as JArray)?.Values<string>().Contains("graph_panels")!=true)throw new InvalidDataException("Graphs were not negotiated");
                        if(++graphCount>16||!graphViews.Add(entity.view_id))throw new InvalidDataException("Graph panel admission exceeded");
                        var graphValue=part.Parameters?["graph"] as JObject;graphBytes+=System.Text.Encoding.UTF8.GetByteCount(graphValue?.ToString(Formatting.None)??"");if(graphBytes>2*1024*1024)throw new InvalidDataException("Aggregate graph metadata exceeds2MiB");
                        _=GraphPanel.Parse(entity.view_id,entity.entity_idx,graphValue);
                    }}
                    foreach(var entity in snapshot.entities)foreach(var part in new ScenePart[]{entity}.Concat(entity.attachments??Array.Empty<ScenePart>()).Where(p=>p.kind=="states"||p.kind=="bars")){
                        string extension=part.kind=="states"?"state_timelines":"bar_charts";if((Hello?["extensions"]as JArray)?.Values<string>().Contains(extension)!=true)throw new InvalidDataException("Categorical provider was not negotiated");
                        if(ComponentMappingJson.RequiresNegotiation(part.Parameters?["categorical"])&&(Hello?["extensions"]as JArray)?.Values<string>().Contains("component_mappings")!=true)throw new InvalidDataException("Component mappings were not negotiated");
                    }
                    var prefetchHints=BoundedPrefetch.Read(message["prefetch_sizes"],snapshot.prefetch);
                    foreach(var geo in snapshot.entities.SelectMany(e=>new ScenePart[]{e}.Concat(e.attachments??Array.Empty<ScenePart>())).Where(p=>p.kind=="geo")){if((Hello?["extensions"]as JArray)?.Values<string>().Contains("geo_maps")!=true)throw new InvalidDataException("Geo maps were not negotiated");}
                    if((Hello?["extensions"]as JArray)?.Values<string>().Contains("transform_axes")!=true&&snapshot.entities.SelectMany(entity=>new ScenePart[]{entity}.Concat(entity.attachments??Array.Empty<ScenePart>())).Any(part=>part.kind=="lines"&&(part.Parameters?["axes_draws"]!=null||(part.Parameters?["archetypes"]as JArray)?.Values<string>().Contains("rerun.archetypes.TransformAxes3D")==true)))throw new InvalidDataException("Transform axes frame placements were not negotiated");
                    Scene.Apply(snapshot,Blobs);
                    Maps.Expect(Scene.Representations.Where(e=>e.kind=="geo").Select(e=>new KeyValuePair<uint,ulong>(e.view_id,StrictJson.Unsigned64(e.Parameters["geo_revision"]))));
                    SceneRevision++;ReplayTrace.Record(ReplayStage.Scene,SourceGeneration,QueryGeneration,cursor:Scene.Cursor??0,value:SceneRevision);
                    foreach(var image in Scene.Representations.Where(e=>e.kind=="image"))foreach(var id in image.blob_ids)ReplayTrace.Record(ReplayStage.ImageDemand,SourceGeneration,QueryGeneration,cursor:Scene.Cursor??0,resource:id,value:image.view_id);
                    var audioKeys=new HashSet<PresentationKey>(Scene.Representations.Where(v=>v.kind=="audio").Select(v=>v.Key));foreach(var oldAudio in audioTargets.Keys.Where(k=>!audioKeys.Contains(k)).ToArray())audioTargets.Remove(oldAudio);
                    if(pendingRate!=null){var ack=pendingRate;pendingRate=null;var entity=StrictJson.Unsigned64(ack["entity_idx"]);if(entity>uint.MaxValue)throw new InvalidDataException("Invalid rate source identity");EntityRateReceived?.Invoke(StrictJson.Unsigned64(ack["request_id"]),(uint)entity,new EntityRate(ack));}
                    Blobs.SetRequired(Scene.Representations.SelectMany(e => e.blob_ids.Concat(e.resource_blob_ids)).Concat(presentationResources).Concat(Maps.RequiredBlobIds));
                    boundedPrefetch.SetHints(prefetchHints);
                    SceneAccepted?.Invoke(Scene.Timeline,Scene.Cursor,SceneRevision);
                    await RequestMissingAsync(cancellation);
                    break;
                case "error":
                    if (message["blob_id"]?.Type == JTokenType.Integer) {
                        var unavailable = StrictJson.Unsigned64(message["blob_id"]);
                        outstandingBlobs.Remove(unavailable);boundedPrefetch.Unavailable(unavailable);
                        if((string?)message["code"]=="blob_unavailable") BlobUnavailable?.Invoke(unavailable);
                    }
                    if ((string?)message["code"] == "playback_paused") { PlaybackDiagnostic = (string?)message["message"]; break; }
                    if ((string?)message["code"] == "blob_unavailable" && message["blob_id"]?.Type == JTokenType.Integer &&
                        !Scene.Representations.SelectMany(entity => entity.blob_ids.Concat(entity.resource_blob_ids)).Concat(Maps.RequiredBlobIds).Contains(StrictJson.Unsigned64(message["blob_id"]))) { await RequestMissingAsync(cancellation); break; }
                    var errorCode=(string?)message["code"]??"";
                    if(errorCode=="network_budget_failed"){var failedNetwork=StrictJson.Unsigned64(message["request_id"]);if(failedNetwork>networkRequestId)throw new InvalidDataException("Unknown failed network request");if(failedNetwork==pendingNetworkRequest){pendingNetworkRequest=0;throw new ControlRequestException(errorCode,(string?)message["message"]??"");}break;}
                    if(errorCode=="selection_request_failed"||errorCode=="rate_request_failed"){var failed=StrictJson.Unsigned64(message["request_id"]);SelectionControlRejected?.Invoke(errorCode,failed,(string?)message["message"]??"");throw new ControlRequestException(errorCode,(string?)message["message"]??"");}
                    if(errorCode=="audio_memory_pending"||errorCode=="audio_scene_pending"||errorCode=="geo_view_failed"||errorCode=="geo_tiles_failed"||errorCode=="network_budget_unsatisfiable"||errorCode=="request_failed"||errorCode=="textlog_request_failed"||errorCode=="application_memory_limit"||errorCode=="live_delivery_pending"||errorCode=="live_memory_pending")throw new ControlRequestException(errorCode,(string?)message["message"]??"");
                    throw new InvalidDataException(errorCode + ": " + (string?)message["message"]);
            }
            if(type=="hello"||type=="recording"||type=="recording_update"||type=="time"||type=="go2_state")await AdmitGo2LiveAsync(cancellation);
            return type;
            }finally{ReleaseTransportFrame(frame);}
        }
        readonly MetadataTransfer metadataTransfer=new MetadataTransfer();
        readonly PresentationResourceLoans presentationLoans = new PresentationResourceLoans();
        IEnumerable<ulong> presentationResources => presentationLoans.Ids;
        public void RetainPresentationResources(IEnumerable<ulong> ids) => RetainPresentationResources("legacy", ids);
        public void RetainPresentationResources(string owner, IEnumerable<ulong> ids)
        {
            presentationLoans.Set(owner, ids);
            localBackend?.RetainResources("presentation",presentationLoans.Ids);
            Blobs.SetRequired(Scene.Representations.SelectMany(e => e.blob_ids.Concat(e.resource_blob_ids)).Concat(presentationResources).Concat(Maps.RequiredBlobIds));
        }
        public void ReleasePresentationResources(string owner) => RetainPresentationResources(owner, Array.Empty<ulong>());
        bool SupportsResourceFeature(string feature) => (Hello?["extensions"] as JArray)?.Values<string>().Contains(feature) == true;
        void ValidateResourceFrame(BinaryHeader header, byte[] bytes) =>
            BlobValidator.Validate(header, bytes, (int?)Hello?["minor"] ?? 0, SupportsResourceFeature, Scene, Blobs);
        void PublishResourceFrame(BinaryHeader header, byte[] bytes)
        {
                var wasRequested=outstandingBlobs.Remove(header.BlobId);
                var requiredNow=Scene.Representations.Any(entity=>entity.blob_ids.Contains(header.BlobId)||entity.resource_blob_ids.Contains(header.BlobId))||presentationResources.Contains(header.BlobId)||Maps.RequiredBlobIds.Contains(header.BlobId);
                var speculative=boundedPrefetch.IsSpeculative(header.BlobId);
                if(boundedPrefetch.Complete(header.BlobId,bytes.Length,requiredNow)&&(wasRequested||requiredNow)){
                    if(speculative&&!requiredNow)Blobs.TryAddPrefetch(header.BlobId,bytes);else Blobs.Add(header.BlobId,bytes);
                    ReplayTrace.Record(ReplayStage.Blob,SourceGeneration,QueryGeneration,resource:header.BlobId,value:bytes.Length);
                    if(header.FourCC=="IMG ")ReplayTrace.Record(ReplayStage.ImageReceived,SourceGeneration,QueryGeneration,resource:header.BlobId,value:bytes.Length);
                }
        }
        Task RequestMissingAsync(CancellationToken cancellation)
        {
            CheckReceiveLifetime(cancellation);PumpResourceRequestSends();
            var available = 256 - outstandingBlobs.Count;
            if (available <= 0 || (outstandingBlobs.Count > 0 && available < 16)) return Task.CompletedTask;
            var required=new HashSet<ulong>(Scene.Representations.SelectMany(entity=>entity.resource_blob_ids.Concat(entity.blob_ids)).Concat(presentationResources).Concat(Maps.RequiredBlobIds));
            var missing = Scene.Representations.OrderBy(entity => entity.kind == "image" ? 0 : entity.kind == "series" ? 1 : 2)
                .SelectMany(entity => entity.resource_blob_ids.Concat(entity.blob_ids)).Concat(presentationResources).Concat(Maps.RequiredBlobIds).Distinct()
                .Where(id => !outstandingBlobs.Contains(id) && !deferredBlobs.ContainsKey(id) && Blobs.Get(id) == null).Take(available).ToArray();
            if(missing.Length==0)missing=boundedPrefetch.Take(required,outstandingBlobs,id=>Blobs.Get(id)!=null,available);
            if (missing.Length == 0) return Task.CompletedTask;
            missing = QueueResourceLookups(missing);
            outstandingBlobs.UnionWith(missing);
            if (missing.Length != 0) {
                foreach(var id in missing)ReplayTrace.Record(ReplayStage.ResourceRequest,SourceGeneration,QueryGeneration,resource:id);
                QueueResourceRequests(missing);
            }
            return Task.CompletedTask;
        }
        public void Dispose() { if(Interlocked.Exchange(ref disposed,1)!=0)return;SourceGeneration++;connectionLifetime.Cancel();DisposeLocalReplay();ClearTransportLookahead();ResetResourceLookups(null);Go2Demo.Dispose();Writeback.Dispose();Links.Dispose();metadataTransfer.Clear();lock(networkSegments)networkSegments.Clear();deferredBlobs.Clear(); StopVideos(); StopAudio(); hostTransport.Dispose();connectionLifetime.Dispose(); }
        public System.Threading.Tasks.Task UpdateSplatViewAsync(float[] viewFromRoot,float[] focal,float[] tanHalfFov,System.Threading.CancellationToken cancellation=default)
        {
            if(!EnableSplats)throw new InvalidOperationException("Splats are disabled");if(viewFromRoot.Length!=16||focal.Length!=2||tanHalfFov.Length!=2)throw new ArgumentException("Invalid splat view dimensions");return SendAsync(new{type="splat_view_request",view_from_root=viewFromRoot,focal=focal,tan_half_fov=tanHalfFov},cancellation);
        }

    }
}
