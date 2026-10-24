#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Packages;
using RerunXR.Client.Replay;

namespace RerunXR.Client
{
    public sealed partial class RerunXRSession
    {
        IPackageStore? localStore;
        LocalReplayBackend? localBackend;
        PreparedLocalFrame? presentedLocalFrame;
        LocalReplayClock? localClock;
        readonly Dictionary<string, uint> localDirectories = new Dictionary<string, uint>();
        readonly HashSet<uint> localViews = new HashSet<uint>();
        HashSet<string> localExtensions = new HashSet<string>();
        uint[]? candidateViews;
        bool localPlayingIntent, localPreparing, localSuspended;
        bool localPlaybackCandidate, localUnderrun, localCandidateStaged;
        public long PresentationSceneRevision => IsLocal?PresentedRevision:SceneRevision;
        public void MarkLocalCandidateStaged(long revision){if(revision!=SceneRevision||PendingLocalFrame==null)throw new InvalidOperationException("Obsolete staged candidate");localCandidateStaged=true;}
        long localCandidateCursor;
        public bool LocalCandidateDue => !localPlaybackCandidate || localUnderrun || localClock?.Cursor>=localCandidateCursor;
        /// <summary>Advance clock facts without publishing uncommitted scene resources.</summary>
        public void PumpLocalClock()
        {
            if(!IsLocal||localClock==null)return;
            ApplyLocalTime();
        }
        double localSpeed = 1;
        /// <summary>The displayed state covers the continuous clock until the next indexed change.</summary>
        public bool LocalPresentationCoversCursor => IsLocal && presentedLocalFrame != null
            && Timeline.Current.timeline == presentedLocalFrame.Timeline
            && Timeline.Current.t >= presentedLocalFrame.Cursor
            && (!presentedLocalFrame.NextCursor.HasValue || Timeline.Current.t < presentedLocalFrame.NextCursor.Value);
        public bool LocalSuspended => localSuspended;
        /// <summary>Freeze monotonic elapsed time across app pause/focus loss, preserving play intent.</summary>
        public void SetLocalSuspended(bool suspended)
        {
            if(!IsLocal||localSuspended==suspended)return;
            if(suspended)
            {
                PumpLocalClock();
                if(presentedLocalFrame!=null&&!LocalPresentationCoversCursor)localClock?.BufferAt(presentedLocalFrame.Cursor);
                localClock?.Suspend();localSuspended=true;
                CancelLocalPlotRequests();CancelLocalTextRequests();CancelLocalBarRequests();CancelLocalTableRequests();localTensorControlCancellation?.Cancel();
            }
            else
            {
                localSuspended=false;
                if(localClock!=null&&!LocalBuffering)localClock.SetPlaying(localPlayingIntent);
            }
            ApplyLocalTime();if(!suspended)RefreshLocalBarRequests();
        }
        public bool LocalPlayingIntent => localPlayingIntent;
        public bool IsLocal => localStore != null;
        public bool LocalBuffering => localUnderrun || (!localPlaybackCandidate && (localPreparing || PendingLocalFrame != null));
        public JObject LocalReplayDiagnostics => new JObject { ["query_generation"] = QueryGeneration, ["play_intent"] = localPlayingIntent, ["suspended"] = localSuspended, ["clock_cursor"] = localClock?.Cursor, ["buffering"] = LocalBuffering, ["candidate_cursor"] = PendingLocalFrame?.Cursor, ["presented_cursor"] = presentedLocalFrame?.Cursor, ["cached_state_bytes"]=localBackend?.CachedStateBytes,["cached_index_bytes"]=localBackend?.CachedIndexBytes, ["retained_framed_bytes"] = localBackend?.RetainedFramedBytes };
        public long SourceGeneration { get; private set; }
        public long QueryGeneration { get; private set; }
        public long PresentedRevision { get; private set; }
        public long AssetRevision { get; private set; }
        public long BlobBudgetBytes => blobBudget;
        /// <summary>Borrowed candidate; presentation must stage all resources before CommitLocalPresentation.</summary>
        public PreparedLocalFrame? PendingLocalFrame { get; private set; }
        public bool SupportsDynamicBudgets => !IsLocal;
        public bool SupportsDataFeature(string feature) => IsLocal ? localExtensions.Contains(feature) : (Hello?["extensions"] as JArray)?.Values<string>().Contains(feature) == true;
        public JObject? FixedReplayProfile => localStore?.Manifest.Metadata["profile"] as JObject;
        public event Action<long>? LocalCandidateReady;
        public event Action? LocalCandidateChanging;

        /// <summary>The store is borrowed; its owner closes it after this session and its jobs retire.
        /// Opening stages a candidate, without fabricating host hello/time-sync messages.</summary>
        public async Task OpenLocalAsync(IPackageStore store, CancellationToken cancellation, IReplayTimeSource? timeSource = null, bool allowDiagnostics = false)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (!store.Manifest.Complete && !allowDiagnostics) throw new InvalidDataException("Package is an incomplete development export");
            BeforeConnection(); connectionStarted = true; SourceGeneration++;
            localStore = store;localSuspended=false;
            using var opening = CancellationTokenSource.CreateLinkedTokenSource(cancellation, connectionLifetime.Token);
            long source = SourceGeneration;
            try
            {
                localBackend = await LocalReplayBackend.OpenAsync(store, blobBudget, opening.Token);
                var metadata = store.Manifest.Files.Values.SingleOrDefault(f => f.Path == "metadata/recording.json") ?? throw new InvalidDataException("Missing original recording metadata");
                if (metadata.Length > PackageManifest.MaximumJsonBytes) throw new InvalidDataException("Recording metadata exceeds bound");
                var recording = PackageManifest.ParseObject(await store.ReadAsync(metadata.Id, 0, (int)metadata.Length, opening.Token));
                if ((string?)recording["store_id"] != store.Manifest.StoreId || (string?)recording["application_id"] != store.Manifest.ApplicationId) throw new InvalidDataException("Package/source identity mismatch");
                var definitions = new List<TimelineDefinition>();
                foreach (string name in store.Manifest.Timelines)
                {
                    int index = store.Manifest.Timelines.ToList().IndexOf(name);
                    string path = "timelines/" + index.ToString("D4", System.Globalization.CultureInfo.InvariantCulture) + "/directory.json";
                    var file = store.Manifest.Files.Values.SingleOrDefault(f => f.Path == path) ?? throw new InvalidDataException("Missing timeline directory");
                    var timeline = await PackageTimelineReader.OpenAsync(store, file.Id, opening.Token);
                    if (timeline.TimelineId != name) throw new InvalidDataException("Package timeline identity mismatch");
                    var original = PackageManifest.Array(recording["timelines"]).SingleOrDefault(d => (string?)d["name"] == name) ?? throw new InvalidDataException("Missing original timeline definition");
                    var definition = original.ToObject<TimelineDefinition>() ?? throw new InvalidDataException("Invalid timeline definition");
                    definition.range = new[] { timeline.Bounds.Start, timeline.Bounds.End }; _ = definition.Bounds;
                    definitions.Add(definition); localDirectories.Add(name, file.Id);
                }
                opening.Token.ThrowIfCancellationRequested();
                if (source != SourceGeneration) throw new OperationCanceledException(opening.Token);
                localExtensions = new HashSet<string>(PackageManifest.Array(store.Manifest.Metadata["extensions"]).Select(v => PackageManifest.Text(v, 256)));
                recording["source_timelines"] = recording["timelines"]?.DeepClone();
                recording["timelines"] = JArray.FromObject(definitions);
                Recording = recording; Timelines = definitions;
                RecordingBrowser.ObserveRecording(store.Manifest.StoreId);
                Recordings = new JArray(new JObject { ["store_id"] = store.Manifest.StoreId, ["name"] = store.Manifest.ApplicationId });
                var active = definitions.Single(d => d.name == store.Manifest.DefaultTimeline);
                localTimeSource = timeSource ?? new MonotonicReplayTimeSource();
                localClock = new LocalReplayClock(active, localTimeSource);
                await PrepareLocalAsync(active.name, active.Bounds.Start, null, opening.Token, false);
                var exportedViews = store.Manifest.Metadata["profile"]?["selected_views"];
                if (exportedViews is JArray selected) foreach (var view in selected) localViews.Add(PackageManifest.UInt(view));
                else foreach (var view in PackageManifest.Array(PendingLocalFrame!.Blueprint["views"])) localViews.Add(PackageManifest.UInt(view["view_id"]));
                candidateViews = localViews.OrderBy(v => v).ToArray();
                LocalCandidateReady?.Invoke(SceneRevision);
            }
            catch { DisposeLocalReplay(); throw; }
        }

        async Task PrepareLocalAsync(string name, long cursor, uint[]? views, CancellationToken cancellation, bool notify = true, bool playback = false)
        {
            var backend = localBackend ?? throw new InvalidOperationException("No local source opened");
            var definition = Timelines.SingleOrDefault(d => d.name == name) ?? throw new ArgumentException("Unknown timeline", nameof(name));
            if (cursor < definition.Bounds.Start || cursor > definition.Bounds.End) throw new ArgumentOutOfRangeException(nameof(cursor));
            if(!playback){CancelLocalTextRequests(true);CancelLocalBarRequests(true);CancelLocalTableRequests(true);}
            long source = SourceGeneration, query = checked(++QueryGeneration);
            LocalCandidateChanging?.Invoke();
            PendingLocalFrame?.Dispose(); PendingLocalFrame = null;
            localPlaybackCandidate=playback;localCandidateCursor=cursor;localUnderrun=playback&&localUnderrun;localCandidateStaged=false;
            if(!playback)localClock?.BufferAt(presentedLocalFrame?.Cursor??definition.Bounds.Start);
            localPreparing = true; ApplyLocalTime();
            ReplayTrace.Record(ReplayStage.LocalPrepareStart,SourceGeneration,query,cursor:cursor);
            using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellation, connectionLifetime.Token);
            try
            {
                PreparedLocalFrame? frame = await backend.PrepareAsync(name, cursor, request.Token, views);
                try
                {
                    await ApplyLocalTensorFramesAsync(frame,views,request.Token);
                    if (source != SourceGeneration || query != QueryGeneration || !backend.IsCurrent(frame)) throw new OperationCanceledException(request.Token);
                    PendingLocalFrame = frame;candidateViews = views;frame=null;
                    ReplayTrace.Record(ReplayStage.LocalPrepareEnd,SourceGeneration,query,cursor:cursor);
                    SceneRevision++; AssetRevision++;
                    if (notify) LocalCandidateReady?.Invoke(SceneRevision);
                }
                finally{frame?.Dispose();}
            }
            finally { if (query == QueryGeneration) localPreparing = false; }
        }

        /// <summary>Owner-thread commit after every renderer has staged this revision and atomically
        /// changed its visible epoch. Old frame leases retire here, after presentation releases them.</summary>
        public void CommitLocalPresentation(long revision)
        {
            var frame = PendingLocalFrame ?? throw new InvalidOperationException("No prepared local candidate");
            if(!LocalCandidateDue)throw new InvalidOperationException("Local candidate is not due");
            if (revision != SceneRevision || localBackend?.IsCurrent(frame) != true) throw new InvalidOperationException("Obsolete local presentation");
            var layout = BlueprintLayout.Read(frame.Blueprint);
            var old = presentedLocalFrame;
            Scene = frame.Scene; Blobs = frame.Blobs; Blueprint = frame.Blueprint; Layout = layout; BlueprintRevision++;
            SubscribedViews = candidateViews ?? localViews.OrderBy(v => v).ToArray();
            CancelHiddenLocalTableRequests();
            presentedLocalFrame = frame; PendingLocalFrame = null;
            var definition = Timelines.Single(d => d.name == frame.Timeline);
            if (localClock == null || Timeline.Current.timeline != frame.Timeline) localClock = new LocalReplayClock(definition, localTimeSource ?? new MonotonicReplayTimeSource());
            if(!localPlaybackCandidate||localUnderrun){localClock.Seek(frame.Cursor);localClock.SetSpeed(localSpeed);localClock.SetPlaying(localPlayingIntent&&!localSuspended);}
            localPlaybackCandidate=localUnderrun=false;
            if(!localSuspended)localPlayingIntent = localClock.Playing;
            ApplyLocalTime(); PresentedRevision = revision;
            SceneAccepted?.Invoke(Scene.Timeline,Scene.Cursor,revision);
            RecordingBrowser.ObserveScene(frame.Timeline,frame.Cursor);
            RefreshLocalBarRequests();
            old?.Dispose();
        }
        IReplayTimeSource? localTimeSource;
        void ApplyLocalTime()
        {
            if (localClock == null || presentedLocalFrame == null) return;
            // Sample once: another clock read after testing the admission deadline can
            // cross a boundary during a frame stall and publish an uncovered cursor.
            localClock.Sample(out long cursor,out bool clockPlaying);
            long? deadline=localPlaybackCandidate&&localCandidateStaged?PendingLocalFrame?.NextCursor:presentedLocalFrame.NextCursor;
            if(localPlayingIntent&&!localUnderrun&&deadline.HasValue&&cursor>=deadline.Value)
            {
                localUnderrun=true;localClock.BufferAt(presentedLocalFrame.Cursor);
                cursor=presentedLocalFrame.Cursor;clockPlaying=false;
            }
            // The owner may observe this paused snapshot before AdvanceLocalAsync.
            // Publish exhausted intent with it so the next Play means restart, not
            // Pause. Buffering, staging and suspension still preserve their intent.
            if(localPlayingIntent&&!localSuspended&&!localPreparing&&PendingLocalFrame==null&&!localUnderrun&&
                !clockPlaying&&cursor>=localClock.Bounds.End)
                localPlayingIntent=false;
            Timeline.Apply(new TimeSnapshot { timeline = presentedLocalFrame.Timeline, t = cursor, mode = clockPlaying ? "playing" : "paused", speed = localSpeed, ts_server = Now });
        }
        public void MarkPresented(long revision)
        {
            if (revision > SceneRevision || revision < PresentedRevision) throw new ArgumentOutOfRangeException(nameof(revision));
            if (IsLocal && PendingLocalFrame != null) CommitLocalPresentation(revision);
            else PresentedRevision = revision;
        }

        public async Task SeekAsync(string name, long cursor, CancellationToken cancellation, bool? playing = null)
        {
            if (!IsLocal) { await SendAsync(new { type = "time_request", timeline = name, t = cursor, mode = (playing ?? Timeline.Current.mode == "playing") ? "playing" : "paused" }, cancellation); return; }
            var definition = Timelines.SingleOrDefault(d => d.name == name) ?? throw new ArgumentException("Unknown timeline", nameof(name));
            if (cursor < definition.Bounds.Start || cursor > definition.Bounds.End) throw new ArgumentOutOfRangeException(nameof(cursor));
            if (playing == true && definition.IsNavigation) throw new InvalidOperationException("Static navigation cannot play");
            if (playing.HasValue) localPlayingIntent = playing.Value;
            await PrepareLocalAsync(name, cursor, SubscribedViews.Count == 0 && presentedLocalFrame == null ? null : SubscribedViews.ToArray(), cancellation);
        }
        public async Task SetPlayingAsync(bool playing, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var definition = ActiveTimeline;
            if (playing && definition != null && !definition.IsNavigation && Timeline.Current.mode != "follow_live" && Timeline.Current.t >= definition.Bounds.End)
            {
                // One typed seek owns restart admission, cancellation and coherent presentation.
                // Never start the exhausted clock before the first frame has been staged.
                await SeekAsync(definition.name, definition.Bounds.Start, cancellation, true);
                return;
            }
            if (!IsLocal) { await SendAsync(new { type = "time_request", mode = playing ? "playing" : "paused" }, cancellation); return; }
            if (localClock == null) throw new InvalidOperationException("Local source is not open");
            if (playing && Timelines.Single(d => d.name == (PendingLocalFrame?.Timeline ?? Timeline.Current.timeline)).IsNavigation) throw new InvalidOperationException("Static navigation cannot play");
            localPlayingIntent = playing;
            if (!LocalBuffering && !localSuspended) localClock.SetPlaying(playing);
            ApplyLocalTime();
        }
        public async Task SetSpeedAsync(double speed, CancellationToken cancellation)
        {
            if (speed != .5 && speed != 1 && speed != 2) throw new ArgumentOutOfRangeException(nameof(speed));
            if (!IsLocal) { await SendAsync(new { type = "time_request", speed }, cancellation); return; }
            cancellation.ThrowIfCancellationRequested();
            if (localClock == null) throw new InvalidOperationException("Local source is not open");
            localClock.SetSpeed(speed); localSpeed = speed; ApplyLocalTime();
        }
        public async Task StepAsync(int direction, CancellationToken cancellation)
        {
            if (direction != -1 && direction != 1) throw new ArgumentOutOfRangeException(nameof(direction));
            if (!IsLocal) { await SendAsync(new { type = "step_request", direction }, cancellation); return; }
            string name = presentedLocalFrame?.Timeline ?? PendingLocalFrame?.Timeline ?? throw new InvalidOperationException("No active timeline");
            long source = SourceGeneration, query = QueryGeneration, cursor = localClock!.Cursor;
            var reader = await PackageTimelineReader.OpenAsync(localStore!, localDirectories[name], cancellation);
            long? next = await reader.NeighborAsync(cursor, direction, cancellation);
            if (source != SourceGeneration || query != QueryGeneration) throw new OperationCanceledException(cancellation);
            if (next.HasValue) await SeekAsync(name, next.Value, cancellation, false);
            else await SetPlayingAsync(false, cancellation);
        }
        /// <summary>One admitted lookahead at the next actual state boundary; sparse intervals only move the clock.</summary>
        public async Task AdvanceLocalAsync(CancellationToken cancellation)
        {
            if(!IsLocal||localClock==null||presentedLocalFrame==null)return;
            PumpLocalClock();
            if(localSuspended||localPreparing||PendingLocalFrame!=null||!localPlayingIntent)return;
            if(presentedLocalFrame.NextCursor.HasValue)
                await PrepareLocalAsync(presentedLocalFrame.Timeline,presentedLocalFrame.NextCursor.Value,SubscribedViews.ToArray(),cancellation,playback:true);
            else if(!localClock.Playing)localPlayingIntent=false;
        }
        public Task SelectTimelineAsync(string name, CancellationToken cancellation)
        {
            var definition = Timelines.SingleOrDefault(d => d.name == name) ?? throw new ArgumentException("Unknown timeline", nameof(name));
            return SeekAsync(name, definition.Bounds.Start, cancellation, false);
        }
        public async Task SetViewsAsync(IEnumerable<uint> views, CancellationToken cancellation, IReadOnlyDictionary<uint,int>? activeTabs = null, IReadOnlyDictionary<uint,bool>? visibility = null)
        {
            var selected = views?.ToArray() ?? throw new ArgumentNullException(nameof(views));
            if (selected.Distinct().Count() != selected.Length) throw new ArgumentException("Duplicate view subscription");
            if (!IsLocal) {
                var request = new JObject { ["type"] = "subscribe_request", ["views"] = JArray.FromObject(selected) };
                if (activeTabs != null) request["active_tabs"] = JObject.FromObject(activeTabs);
                if (visibility != null) request["visibility"] = JObject.FromObject(visibility);
                await SendAsync(request, cancellation); return;
            }
            if (selected.Any(v => !localViews.Contains(v))) throw new ArgumentException("Unknown package view");
            if (activeTabs != null && activeTabs.Any(p => Layout == null || !Layout.Containers.TryGetValue(p.Key, out var container) || container.Kind != "Tabs" || p.Value < 0 || p.Value >= container.Children.Length)) throw new ArgumentException("Invalid active tab override");
            if (visibility != null && visibility.Keys.Any(v => Layout == null || !Layout.Views.ContainsKey(v))) throw new ArgumentException("Invalid visibility override");
            _ = Layout?.Resolve(activeTabs, visibility);
            string name = presentedLocalFrame?.Timeline ?? PendingLocalFrame?.Timeline ?? throw new InvalidOperationException("No active timeline");
            await PrepareLocalAsync(name, localClock!.Cursor, selected, cancellation);
        }
        void DisposeLocalReplay()
        {
            DisposeLocalPlotQueries();DisposeLocalTextQueries();DisposeLocalBarQueries();DisposeLocalTableQueries();DisposeLocalTensorQueries();
            LocalCandidateChanging?.Invoke();
            localBackend?.Dispose(); PendingLocalFrame?.Dispose(); PendingLocalFrame = null;
            presentedLocalFrame?.Dispose(); presentedLocalFrame = null;
        }
    }
}
