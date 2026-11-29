using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.XR;

namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter : MonoBehaviour
    {
        public Camera view;
        public PointRenderer points;
        public RoboticsLineRenderer lines;
        public RoboticsMeshRenderer meshes;
        public InstanceRenderer instances;
        public SelectionBoundsRenderer selection;
        public MapBaseRenderer MapBase { get; private set; }
        public WorkspaceManipulator Manipulator { get; private set; }
        public bool DominantRight { get; private set; }
        public PresentationKey? SelectedEntity { get; private set; }
        public bool ReducedMotion { get; private set; }
        public string PresentationError { get; private set; }
        public Exception ConnectionFailure { get; private set; }
        public ReplayWorkspacePanels WorkspacePanels { get; private set; }
        public RecordedCanvasRenderer RecordedCanvases {get;private set;}
        public IEnumerable<SeriesPanelRenderer> PlotPanels => plotPanels.Values;
        readonly Dictionary<uint, SeriesPanelRenderer> plotPanels = new Dictionary<uint, SeriesPanelRenderer>();
        public DepthCloudRenderer depths;
        public VolumeRenderer volumes;
        public ComputeShader volumeUpload;
        public int LastVolumeUploadBytes {get;private set;}
        public long VolumeGpuBytes=128L*1024*1024;
        public DepthPanelRenderer depthPanels;
        public ImagePanelRenderer images;
        public VideoPanelRenderer videos;
        public VoxelBrickRenderer voxels;
        public GridMapSurfaceRenderer grids;
        public LabelPresenter labels;
        public int LastVideoUploadBytes {get;private set;}
        Task videoAckTask;
        Action<uint,ulong> videoConsumedHandler;
        readonly HashSet<uint> failedVideoStreams = new HashSet<uint>();
        public MotionSystem motion;
        public RerunTheme theme;
        public string endpoint = "ws://127.0.0.1:9880/rerun-xr";
        public bool ConnectOnLaunch {get;set;}
        public string Status { get; private set; } = "Connect to a local RerunXRServer";
        public bool Ready { get; private set; }
        public RerunXRSession Session { get; private set; }
        CancellationTokenSource lifetime;
        public TimelinePanel Timeline { get; private set; }
        bool VideoPending
        {
            get {
                if(Session==null||videos==null)return false;
                var playing=Session.Timeline.Current.mode=="playing";
                foreach(var entity in Session.Scene.Representations) {
                    if(entity.kind=="unsupported"&&entity.Parameters["preparing"]?.Value<bool>()==true)return true;
                    if(entity.kind!="video")continue;
                    var configuration=Session.Videos.Configurations.FirstOrDefault(value=>value.EntityIdx==entity.entity_idx);
                    if(configuration==null)return true;
                    var presented=videos.PresentedPts(configuration.StreamId);
                    if(!presented.HasValue)return true;
                    if(!playing) {
                        var expected=(long)entity.Parameters["target_pts"];
                        if(configuration.TargetPts!=expected||presented.Value!=expected)return true;
                    }
                }
                return false;
            }
        }
        public bool TimelineRevealComplete=>panelMotion!=null&&panelMotion.Visibility==WorkspaceVisibility.Shown;
        float openingStableSeconds;
        public bool OpeningComplete=>openingStableSeconds>=.2f&&!motion.TutorialPanelsHeld;
        bool OpeningSurfacesReady=>motion.PanelsReady&&(!motion.TimelineRequired||TimelineRevealComplete)&&PanelWindowController.Windows.Where(w=>!w.Standalone&&w.Target!=null&&w.Target.gameObject.activeInHierarchy&&!w.Closed&&!w.Minimized).All(w=>w.Target.GetComponent<MotionSystem>()?.Visibility!=WorkspaceVisibility.Opening);
        public bool Loading => Session?.LocalBuffering==true || (Session != null && Session.SubscribedViews.Count > 0 && Session.Timeline.Current.mode != "playing" && !(Session.IsLocal ? Session.LocalPresentationCoversCursor : Session.Scene.MatchesCursor(Session.Timeline.Current.timeline, Session.Timeline.Current.t))) || dirty || (Session != null && Session.PresentationSceneRevision != appliedSceneRevision) || VideoPending;
        long appliedSceneRevision;
        long meshSceneRevision=-1;
        bool meshMembershipDirty=true;
        CanvasGroup panel;
        Canvas panelCanvas;
        MotionSystem panelMotion;
        PanelGrabAnchor timelineGrab;
        float sceneHalfHeight, fittedExtent;
        Bounds sourceBounds, workspaceBounds;
        bool haveSourceBounds, haveWorkspaceBounds, selectedSourceVisible;
        long selectionRevision = -1;
        long qualityControlsRevision = -1;
        bool dirty, fitted, hasFittedGeometry;
        float lastScrub;
        PresentationPreferences presentationPreferences;
        long? pendingTime;
        string pendingTimeline;
        bool subscriptionRequested = true;
        void Start()
        {
            Status=UiLocalization.Text(Status);
            // Discard legacy saved credential-bearing endpoints.
            RemoveLegacyEndpoint();
            var launchEndpoint=Environment.GetEnvironmentVariable("RERUN_XR_URL");
            if(!string.IsNullOrWhiteSpace(launchEndpoint)){endpoint=launchEndpoint;ConnectOnLaunch=true;}
            var arguments = Environment.GetCommandLineArgs();
            for (var i = 0; i + 1 < arguments.Length; i++)
            {
                if (arguments[i] == "--rerun-xr-url"){endpoint = arguments[++i];ConnectOnLaunch=true;}
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
            using (var intent = activity.Call<AndroidJavaObject>("getIntent"))
            {
                var launchUrl=intent.Call<string>("getStringExtra", "rerun_xr_url");
                if(!string.IsNullOrWhiteSpace(launchUrl)){endpoint=launchUrl;ConnectOnLaunch=true;}
            }
#endif
            if (instances == null) instances = points.gameObject.AddComponent<InstanceRenderer>();
            instances.points = points; instances.motion = motion;
            InitializeSplats();
            if(volumes!=null){volumes.points=points;volumes.motion=motion;}
            if (depthPanels == null) depthPanels = gameObject.AddComponent<DepthPanelRenderer>();
            depthPanels.points = points; depthPanels.motion = motion; depthPanels.theme = theme;
            if (depths != null) depths.InterpolationOwner = this;
            depthPanels.CameraAvailable=CameraAvailable;depthPanels.CameraRequested+=LookThroughCamera;depthPanels.FocusRequested += FocusEntity; depthPanels.SelectionRequested += key => SetSelection(key);
            if(videos==null)videos=gameObject.AddComponent<VideoPanelRenderer>();
            videos.motion=motion;videos.theme=theme;videos.Images=images;videos.points=points;
            videos.CameraAvailable=CameraAvailable;videos.CameraRequested+=LookThroughCamera;videos.FocusRequested+=FocusEntity;videos.SelectionRequested+=key=>SetSelection(key);
            if(voxels==null)voxels=points.gameObject.AddComponent<VoxelBrickRenderer>();
            voxels.points=points;voxels.motion=motion;
            if(grids==null)grids=points.gameObject.AddComponent<GridMapSurfaceRenderer>();
            grids.points=points;grids.motion=motion;
            if(labels==null)labels=points.gameObject.AddComponent<LabelPresenter>();
            labels.points=points;labels.motion=motion;labels.theme=theme;labels.view=view;
            BuildPanel();
            InitializePicking();InitializeTeleop();InitializeLinks();
            var baseRoot = new GameObject("Map base"); baseRoot.transform.SetParent(transform, false);
            MapBase = baseRoot.AddComponent<MapBaseRenderer>(); MapBase.Configure(motion, theme);
            if (selection == null) selection = gameObject.AddComponent<SelectionBoundsRenderer>();
            gameObject.AddComponent<MriLayerGuidance>().Initialize(this);
            selection.Initialize(this);
            Manipulator = GetComponent<WorkspaceManipulator>(); Manipulator.mapBase = MapBase;
            SetDominantHand(PlayerPrefs.GetInt("rerunxr.dominantRight", 1) != 0, false);
            Manipulator.Released += SaveMapPresentationScale;
            SetReducedMotion(false, false);
            images.CameraAvailable=CameraAvailable;images.CameraRequested += LookThroughCamera;images.FocusRequested += FocusEntity;
            images.SelectionRequested += key => SetSelection(key);
            InitializeConnectivity();
            InitializeAssistantNarrator();
            if (ConnectOnLaunch&&pairedConnection==null&&Onboarding?.Running!=true) Connect();
        }
        public void Connect() => StartTransportRecovery(false);
        async Task RunConnectionAttempt(RecoveryAttempt attempt)
        {
            if(!attempt.IsCurrent)return;
            stoppingRecovery=false;
            var connecting=connectionCompletion;points.SpatialViews?.CloseLookThrough();ResetNetworkDelivery();
            if(videos!=null&&videoConsumedHandler!=null)videos.SampleConsumed-=videoConsumedHandler;
            videoAckTask=null;
            StopTeleop();
            if(Session!=null)Session.Dispose();
            PanelMotion.SetPreferenceViews(null);presentationPreferences=null;restoreSavedPlaybackSpeed=false;
            lifetime?.Cancel(); Session?.Dispose(); lifetime?.Dispose();
            lifetime = CancellationTokenSource.CreateLinkedTokenSource(attempt.Cancellation); var cancellation = lifetime.Token;
            currentRecoveryAttempt=attempt;
            activeSourceResume=resumePoint==null?null:new SourceResume(resumePoint);
            if(activeSourceResume!=null)attempt.RequireSourceRestore();
            recoveryPanelsApplied=false;recoveryRecordingResetDone=false;recoveryPanelSkips=0;recoveryFinishTask=null;recoveryPresentationFailure=null;
            var session = ConfigureSourceSession();
            try
            {
                Status = "Connecting…";
                var uri = new Uri(endpoint);
                if(pairedConnection!=null)await session.ConnectAsync(pairedConnection,cancellation);else await session.ConnectAsync(uri, "", cancellation);
                cancellation.ThrowIfCancellationRequested();if(!attempt.IsCurrent)return;attempt.TransportConnected();
                while (!cancellation.IsCancellationRequested)
                {
                    string type;
                    try { type=await session.ReceiveAsync(cancellation); }
                    catch(ControlRequestException error){RejectRecoveryQuery(error.Message);if(activeSourceResume!=null&&!activeSourceResume.Completed&&error.Code=="request_failed")throw new SourceResumeException(error.Message);if(session.RecordingBrowser.Pending&&error.Code=="request_failed"){session.RecordingBrowser.Fail(error.Message);ShowRecordings();}Status=error.Message;LoadRequestRejected(error.Code);NetworkRequestRejected(error.Code,error.Message);continue;}
                    if(!attempt.IsCurrent||Session!=session)return;
                    if(type=="hello"){attempt.HelloReceived();connecting?.TrySetResult(true);}
                    if(activeSourceResume!=null)await activeSourceResume.ObserveAsync(session,type,cancellation);
                    if(!attempt.IsCurrent||Session!=session)return;
                    if (type == "error" && session.PlaybackDiagnostic != null) Status = "Playback paused: " + session.PlaybackDiagnostic;
                    if(type=="recordings")ObserveRecordingCatalog();
                    if (type == "blueprint")
                    {
                        PanelMotion.SetPreferenceViews(PresentationBlueprint,activeExample?.PrimaryViewId);
                        var spatial=(session.Blueprint["views"] as JArray)?.FirstOrDefault(value=>(string)value["class"]=="Spatial3D"&&value["view_coordinates"]!=null);
                        var coordinates = (string)spatial?["view_coordinates"]??"RDF";
                        points.wireToUnity = Axes(coordinates);
                    }
                    if (type == "recording")
                    {
                        ResetLoadGovernor();
                        ResetRecordingPresentation();ConfigureApplicationSettings();
                        if(activeSourceResume!=null)restoreSavedPlaybackSpeed=false;
                        recoveryPanelsApplied=false;
                        subscriptionRequested=true;subscriptionPending=subscriptionSending=false;subscriptionSignature=null;
                        WorkspacePanels?.Apply(null,session.Recording,Array.Empty<SceneEntity>());
                        recoveryRecordingResetDone=true;
                        _=RestoreRecordingCursor(session,cancellation);
                    }
                    if (type == "PCM " || type == "geo" || type == "scene" || type == "PNTS" || type == "LINE" || type == "MESH" || type == "DPTH" || type == "IMG " || type == "INST" || type == "SERS" || type == "VOLM") dirty = true;
                    if (type == "scene" && !Ready)
                    {
                        Ready = AdmitRecordingScene();
                    }
                }
            }
            catch(Exception)when(recoveryPresentationFailure!=null){throw recoveryPresentationFailure;}
            finally
            {
                if(Session==session)
                {
                    if(gracefulStopSession==session&&gracefulStopTask!=null)await gracefulStopTask;
                    CaptureTransportResume(session);
                    RevokeTransportControls();
                    session.Dispose();Session=null;Ready=false;motion.ContentReady=false;
                }
            }
        }

        RerunXRSession ConfigureSourceSession()
        {
            VolumeGpuBytes=128L*1024*1024;
            var session = new RerunXRSession{LocalPredictiveLookahead=!PresentationTime.Capturing};session.SceneAccepted += (timeline,cursor,revision) => {if(Session==session){seekRequests.ObserveAccepted(timeline,cursor,revision);pointAcceptance.Observe(timeline,cursor,revision);}};session.LocalBarChanged += view => {if(Session==session){categoryRevision=-1;dirty=true;}};session.LocalPlotChanged += view => { if(Session==session){dirty=true;PresentLocalPlot(view);} };session.ResourceCache=EnsurePersistentResources();session.MaxBitrateMbps=selectedNetworkLimit;networkDiagnostic=null;session.ClientDevice=Application.isEditor?"Unity Editor":Application.platform==RuntimePlatform.Android?"PICO headset":"Unity client";
            ConfigureSplats(session);
            ConfigurePicking(session);
            session.EnableVolumes=volumes!=null&&volumeUpload!=null&&VolumeResidency.GetStorageBytesPerVoxel(VolumeTile.F16)>0;session.MaxVolumeEdge=Math.Max(1,Math.Min(16384,SystemInfo.maxTexture3DSize));session.VolumeStorageBytesPerVoxel=session.EnableVolumes?VolumeResidency.GetStorageBytesPerVoxel(VolumeTile.F16):4;session.MaxVolumeGpuBytes=(int)VolumeGpuBytes; session.BlobUnavailable += CancelUnavailableTensor; session.BlobUnavailable += images.CancelUnavailable; if(volumes!=null)session.BlobUnavailable+=volumes.CancelUnavailable; session.BlobUnavailable += depths.CancelUnavailable; session.BlobUnavailable += voxels.CancelUnavailable; session.BlobUnavailable += grids.CancelUnavailable; Session = session;ConfigureTeleop(session);ConfigureLinks(session); ConfigureRecordedTextPanels(session); ConfigureTables(session); ConfigureAudio(session); Ready = fitted = hasFittedGeometry = false;
            ResetAudio(); ResetMaps(); ResetPicking(); ResetCategories(); ResetTables(); ResetGraphs(); ResetTensors(); ResetSplats(); ReleasePointPresentation(); points.PoseResources?.Clear(); points.SetScene(Array.Empty<SceneEntity>()); RecordedCanvases?.ResetScene(); depths.ResetScene(); volumes?.ResetScene(); points.Residency?.Volumes?.Clear(); depthPanels.ResetScene(); labels.ResetScene(); grids.ResetScene(); voxels.ResetScene(); images.ResetScene(); videos.ResetScene();failedVideoStreams.Clear();
            session.VideoDecoderCodecs=VideoDecoderCapabilities.GetSupportedCodecs();session.MaxVideoStreams=2;
            var arguments=Environment.GetCommandLineArgs();
            for(var i=0;i+1<arguments.Length;i++)if(arguments[i]=="--rerun-xr-max-video-px"&&int.TryParse(arguments[i+1],out var pixels))session.MaxVideoPixels=pixels;
            for(var i=0;i+1<arguments.Length;i++)if(arguments[i]=="--rerun-xr-max-points"&&int.TryParse(arguments[i+1],out var cap))session.MaxPoints=cap;
            videos.MaxVideoPixels=session.MaxVideoPixels;
            session.VideoConfigured+=configuration=>{
                try{videos.Configure(configuration);}catch(Exception error){ReportVideoFailure(configuration.StreamId,configuration.EntityIdx,error.Message);}
            };
            session.VideoStopped+=videos.Stop;session.VideoTargetChanged+=videos.SetTarget;
            videoConsumedHandler=session.AcknowledgeVideoSample;videos.SampleConsumed+=videoConsumedHandler;
            SetSelection(null); haveSourceBounds = haveWorkspaceBounds = false; PresentationError = null; ConnectionFailure = null;
            ResetTimelineSeek(); subscriptionRequested = true; subscriptionPending=subscriptionSending=false;subscriptionSignature=null; sceneHalfHeight = fittedExtent = 0;
            appliedSceneRevision = 0; meshSceneRevision=-1; meshMembershipDirty=true;
            motion.ContentReady = false; Show();if(resumePoint!=null&&!resumeWorkspaceRequested)motion.requested=false;panelMotion.requested = false;
            return session;
        }

        public static Matrix4x4 Axes(string xyz)
        {
            if (xyz == null || xyz.Length != 3) throw new InvalidOperationException("Missing or unsupported recording ViewCoordinates");
            var matrix = Matrix4x4.identity;
            for (var axis = 0; axis < 3; axis++)
            {
                var direction = xyz[axis] switch { 'R' => Vector3.right, 'L' => Vector3.left, 'U' => Vector3.up, 'D' => Vector3.down,
                    'F' => Vector3.forward, 'B' => Vector3.back, _ => throw new InvalidOperationException("Unknown recording axis " + xyz[axis]) };
                matrix.SetColumn(axis, new Vector4(direction.x, direction.y, direction.z, 0));
            }
            if (Mathf.Abs(matrix.determinant) < .9f) throw new InvalidOperationException("Recording axes are not orthogonal");
            return matrix;
        }
        public void DiscardMenuPlaybackResume(){menuResume=false;}
        object menuSource;bool menuPaused,menuResume;
        void Update()
        {
            bool menuOpen=ConnectionWizard?.PresentationOpen==true;
            if(!ReferenceEquals(menuSource,Session?.Recording)){menuSource=Session?.Recording;menuPaused=false;menuResume=false;}
            if(menuOpen&&!menuPaused&&Ready){EndSettingsGrabs();motion.SpatialPresentation?.ClearPreview();if(MapBase!=null)MapBase.ScaleGatePreview=0;menuPaused=true;menuResume=TimelinePlayingIntent;if(menuResume)TogglePlayback();}
            if(!menuOpen&&menuPaused){menuPaused=false;if(menuResume&&Ready&&!TimelinePlayingIntent)TogglePlayback();menuResume=false;}
            motion.MenuSuspended=menuOpen&&Ready;
            if(panelMotion!=null){if(motion.MenuSuspended||panelMotion.MenuSuspended)panelMotion.TransitionSpeed=2;else if(panelMotion.Visibility==WorkspaceVisibility.Shown)panelMotion.TransitionSpeed=1;panelMotion.MenuSuspended=motion.MenuSuspended;}
            motion.TutorialPanelsHeld=Onboarding?.HoldTutorialPanels??false;motion.TimelineRequired=Onboarding?.TimelineEligible??true;
            UpdateLocalReplay();
            points.Motion.Update(this);
            UpdateTransportRecovery();
            UpdateRecordingBrowser();
            UpdateTeleop();
            if (Onboarding?.Restricted!=true&&Keyboard.current?.spaceKey.wasPressedThisFrame == true) { AssistantNarrator?.UserInteraction(); Toggle(); }

            if (Onboarding?.Restricted!=true&&Keyboard.current?.leftArrowKey.wasPressedThisFrame == true) { AssistantNarrator?.UserInteraction(); Scrub(-1); }
            if (Onboarding?.Restricted!=true&&Keyboard.current?.rightArrowKey.wasPressedThisFrame == true) { AssistantNarrator?.UserInteraction(); Scrub(1); }
            ObserveTimelineLoop();
            FlushTimeRequest();
            UpdateReplayPreparation();
            if(Session!=null)videos.Playing=Session.Timeline.Current.mode=="playing";
            PumpVideo();
            UpdateSplatPlayback();
            if(volumes!=null&&Session!=null){volumes.Playing=Session.Timeline.Current.mode=="playing"||Session.Timeline.Current.mode=="follow_live";volumes.Manipulating=motion.manipulating;}
            if(Session!=null) { images.Playing = !Session.IsLocal && Session.Timeline.Current.mode == "playing"; depths.Playing = !Session.IsLocal && Session.Timeline.Current.mode == "playing"; grids.Playing=Session.Timeline.Current.mode=="playing"; voxels.Playing=Session.Timeline.Current.mode=="playing"; }
            if (Ready && fitted)
            {
                if (motion.requested && !subscriptionRequested) SetSubscription(true);
                else if (!motion.OpeningHeld && motion.Visibility == WorkspaceVisibility.Hidden && subscriptionRequested) SetSubscription(false);
            }
            FlushSubscription();
            ObserveSourceGeometryLifetimes();
            // Local staging retains the complete front plus its pending replacement.
            // Reapplying only the front here cancels pending image decodes/uploads
            // and evicts staged GPU resources whenever a plot/control marks us dirty.
            if (Session != null && Ready && Loading && !LocalPresentationPending && (!Session.IsLocal || dirty || Session.PresentationSceneRevision != appliedSceneRevision))
            {
                WorkspacePanels?.Apply(PresentationBlueprint, Session.Recording, PresentationEntities());
                RestoreRecoveryPanels(Session);
                if (PresentationBlueprint?["views"] is JArray layoutViews && WorkspacePanels != null)
                    foreach (var layoutView in layoutViews.OfType<JObject>())
                        if (WorkspacePanels.TryGetViewRect(layoutView["view_id"].Value<uint>(), out var layoutRect)) {
                            images.SetViewRect(layoutView["view_id"].Value<uint>(), layoutRect);
                            depthPanels.SetViewRect(layoutView["view_id"].Value<uint>(), layoutRect);
                            videos.SetViewRect(layoutView["view_id"].Value<uint>(), layoutRect);
                        }
                var representations = PresentationEntities().Where(SourceGeometryAvailable).Where(e => WorkspacePanels == null || ActionableEntityDescriptor.SourceIds(e).Any(WorkspacePanels.RetainSourcePresentation)).Select(VisibleImageOverlays).ToArray();
                if(rendererChangeOwner!=Session||meshMembershipDirty) {rendererChanges=new SceneChanges();rendererChangeOwner=Session;rendererChangeRevision=-1;}
                if(rendererChangeRevision!=Session.PresentationSceneRevision) {rendererChanges.Apply(representations);rendererChangeRevision=Session.PresentationSceneRevision;}
                var pointSceneReady = PreparePointPresentation(representations);
                var ids = (pointSceneReady ? representations : Array.Empty<SceneEntity>()).Where(e => e.kind == "points").SelectMany(e => e.blob_ids).Concat(picking!=null?picking.RetainedPointIds:Array.Empty<ulong>()).Distinct().ToArray();
                var lineIds = representations.Where(e => (e.kind == "lines" || e.kind == "skeleton")).SelectMany(e => e.blob_ids).Concat(picking!=null?picking.RetainedLineIds:Array.Empty<ulong>()).Distinct().ToArray();
                var plainMeshIds = rendererChanges.Resources("mesh");
                var voxelEntities=representations.Where(e=>e.kind=="voxel_grid").ToArray();
                var gridEntities=representations.Where(e=>e.kind=="grid_map").ToArray();
                if(rendererChanges.Changed("voxel_grid")&&voxels.Revision!=Session.PresentationSceneRevision)voxels.SetScene(voxelEntities,Session.PresentationSceneRevision);
                if(rendererChanges.Changed("grid_map")&&grids.Revision!=Session.PresentationSceneRevision)grids.SetScene(gridEntities,Session.PresentationSceneRevision);
                grids.ApplyTextures(images);
                if(labels.Revision!=Session.PresentationSceneRevision)labels.SetScene(representations,Session.PresentationSceneRevision,Session.Scene.MaximumLabels);
                var meshIds=plainMeshIds.Concat(voxelEntities.SelectMany(e=>e.blob_ids)).Concat(voxels.BlobIds).Distinct().ToArray();
                var depthEntities = representations.Where(e => e.kind == "depth").ToArray();
                var depthPanelEntities = representations.Where(e => e.kind == "depth_panel").ToArray();
                var depthIds = depthEntities.Concat(depthPanelEntities).SelectMany(e => e.blob_ids).Concat(depths.PendingDepthBlobIds).Concat(depths.RetainedDepthBlobIds).Concat(picking!=null?picking.RetainedDepthIds:Array.Empty<ulong>()).Distinct().ToArray();
                PrepareSplats(representations);
                RetainTransparentResources();RetainPickResources();
                var splatEntities=representations.Where(e=>e.kind=="splats").ToArray();
                var volumeEntities=representations.Where(e=>e.kind=="volume").ToArray();
                if(volumes!=null&&(volumeEntities.Length>0||volumes.Residency!=null)){EnsureLocalVolumeResidency(Session,Session.Scene.VolumeGpuBytes);volumes.SetScene(volumeEntities,Session.PresentationSceneRevision);Session.RetainPresentationResources("volume",volumes.RequiredBlobIds);}
                var imageEntities = representations.Where(e => e.kind == "image" || e.kind == "image_overlay_panel").ToArray();
                var poseIds = representations.SelectMany(PoseResourceIds).Concat(points.RequiredPointPoseIds).Distinct().ToArray();
                var imageIds = imageEntities.SelectMany(e => e.blob_ids).Concat(representations.SelectMany(e => e.resource_blob_ids).Except(poseIds)).Concat(depths.RetainedColorBlobIds).Concat(gridEntities.SelectMany(e=>e.blob_ids)).Concat(grids.ImageBlobIds).Concat(GeoImageIds).Distinct().ToArray();
                var instanceIds = rendererChanges.Resources("instances").Concat(picking!=null?picking.RetainedInstanceIds:Array.Empty<ulong>()).Distinct().ToArray();
                var geometry = ids.Concat(lineIds).Concat(meshIds).Concat(depthIds).Concat(instanceIds).Concat(gridEntities.SelectMany(e=>e.blob_ids)).Concat(volumeEntities.SelectMany(e=>e.blob_ids)).Concat(splatEntities.SelectMany(e=>e.blob_ids)).ToArray();
                try
                {
                    var presentationChanged=meshSceneRevision!=Session.PresentationSceneRevision || meshMembershipDirty;
                    if(presentationChanged){
                        lines.SetScene(representations);instances.SetScene(representations);instances.EnablePicking=(Session.Hello?["extensions"] as JArray)?.Values<string>().Contains("instance_picking")==true;
                        if(points.SpatialViews==null){var spatial=gameObject.AddComponent<SpatialViewPresentation>();spatial.Initialize(this);points.SpatialViews=spatial;}
                        points.SpatialViews.SetScene(Session.Layout,representations);
                        if(RecordedCanvases==null){RecordedCanvases=gameObject.AddComponent<RecordedCanvasRenderer>();RecordedCanvases.Initialize(this);RecordedCanvases.CameraAvailable=CameraAvailable;RecordedCanvases.CameraRequested+=LookThroughCamera;RecordedCanvases.FocusRequested+=FocusEntity;RecordedCanvases.SelectionRequested+=key=>SetSelection(key);}
                        RecordedCanvases.SetScene(arkitPosePlot!=null?BlueprintLayout.Read(PresentationBlueprint):Session.Layout,representations);
                        // Release previous material loans before admitting replacement textures.
                        meshes.SetScene(representations,images);meshSceneRevision=Session.PresentationSceneRevision;
                    }
                    // Aggregate normal allowance is 6 MiB; manipulation stays below 2 MiB.
                    // The point allowance also fits a maximum minor-1 radius tile atomically.
                    var uploadRemaining=(motion.manipulating?2:6)*1024*1024-LastVideoUploadBytes;
                    int Allow(int requested)=>Math.Min(Math.Max(0,uploadRemaining),requested);
                    void Charge(int used){uploadRemaining=Math.Max(0,uploadRemaining-used);}
                    var posesReady = points.PoseResources.Apply(poseIds, Session.Blobs, Allow(motion.manipulating ? 64*1024 : 256*1024));
                    Charge(points.PoseResources.LastUploadedBytes);
                    points.SetLiveMode(Session.Timeline.Current.mode == "follow_live");
                    var pointsReady = points.Apply(ids, Session.Blobs, Allow(motion.manipulating ? 512 * 1024 : 1024 * 1024));
                    Charge(points.Residency.LastUploadBytes);
                    Session.RetainPresentationResources("points",points.RetainedPointResources);
                    var instancesReady = instances.Apply(instanceIds, Session.Blobs, Allow(motion.manipulating ? 64 * 1024 : 256 * 1024));
                    Charge(instances.LastUploadBytes);
                    instances.Visible.Clear(); instances.Visible.AddRange(instanceIds);
                    var linesReady = points.Residency.ApplyLines(lineIds, Session.Blobs, Allow(motion.manipulating ? 64 * 1024 : 256 * 1024));
                    Charge(points.Residency.LastUploadBytes);
                    var meshesReady = points.Residency.ApplyMeshes(meshIds, Session.Blobs, Allow(motion.manipulating ? 64 * 1024 : 256 * 1024));
                    Charge(points.Residency.LastUploadBytes);
                    var depthsReady = points.Residency.ApplyDepth(depthIds, Session.Blobs, Allow(motion.manipulating ? 128 * 1024 : 256 * 1024));
                    Charge(points.Residency.LastUploadBytes);
                    var imageAllowance=Math.Min(uploadRemaining,motion.manipulating?1024*1024:4*1024*1024);
                    images.UpdateImageDemands(imageEntities,Session.PresentationSceneRevision);
                    Session.RetainPresentationResources("images",images.RetainedBlobIds);
                    var imagesReady = images.Apply(imageIds, Session.Blobs,imageAllowance);
                    uploadRemaining=Math.Max(0,uploadRemaining-images.LastUploadBytes);
                    ApplyTransparentUploads(representations,ref uploadRemaining);
                    var splatsReady=splats==null||!splats.Loading;
                    var volumesReady=volumes==null||!volumes.Loading;
                    ApplyGraphs(Session.Scene.Representations);
                    ApplyCategories(Session.Scene.Representations);
                    ApplyMaps(Session.Scene.Representations);
                    ApplyTables(Session.Scene.Representations);
                    var audioReady=ApplyAudio(Session.Scene.Representations);
                    var tensorsReady=!TensorsLoading;
                    if (((rendererChanges.Changed("image")||rendererChanges.Changed("image_overlay_panel")) && images.Revision != Session.PresentationSceneRevision) || meshMembershipDirty) images.SetScene(imageEntities, Session.PresentationSceneRevision);
                    Session.RetainPresentationResources("images",images.RetainedBlobIds);
                    if ((rendererChanges.Changed("depth") && depths.Revision != Session.PresentationSceneRevision) || meshMembershipDirty) depths.SetScene(depthEntities, Session.PresentationSceneRevision);
                    if ((rendererChanges.Changed("depth_panel") && depthPanels.Revision != Session.PresentationSceneRevision) || meshMembershipDirty) depthPanels.SetScene(depthPanelEntities, Session.PresentationSceneRevision);
                    if ((rendererChanges.Changed("video") && videos.Revision != Session.PresentationSceneRevision) || meshMembershipDirty) videos.SetScene(representations.Where(e=>e.kind=="video"),Session.PresentationSceneRevision);
                    depths.ApplyColor(Session.Scene.Representations, images);
                    grids.ApplyTextures(images);voxels.ApplyResources();
                    lines.Visible.Clear(); lines.Visible.AddRange(lineIds);
                    if(presentationChanged){meshMembershipDirty=false;MembershipRevision++;}
                    meshes.Visible.Clear(); meshes.Visible.AddRange(plainMeshIds); dirty = !posesReady || !pointsReady || !linesReady || !meshesReady || !depthsReady || !imagesReady || !instancesReady || !volumesReady || !tensorsReady || !splatsReady;
                    var plotsReady = ApplyPlots(representations);
                    dirty |= !plotsReady || !audioReady;
                                        if (geometry.Length > 0 && pointsReady && linesReady && meshesReady && depthsReady && instancesReady && imagesReady && posesReady && volumesReady && splatsReady && geometry.All(id => Session.Blobs.Get(id) != null))
                    {
                        var bounds = new Bounds(); var first = true;
                        void Include(float[] min, float[] max)
                        {
                            var lo = new Vector3(min[0], min[1], min[2]); var hi = new Vector3(max[0], max[1], max[2]);
                            if (first) { bounds = new Bounds(lo, Vector3.zero); first = false; }
                            bounds.Encapsulate(lo); bounds.Encapsulate(hi);
                        }
                        foreach (var id in lineIds)
                        {
                            var bytes = Session.Blobs.Get(id); float[] min, max;
                            if (BinaryHeader.Read(bytes).FourCC == "PNTS") { var tile = PointTile.ReadImmutable(bytes); min = tile.Min; max = tile.Max; }
                            else if (BinaryHeader.Read(bytes).FourCC == "LINE") { continue; }
                            else { var tile = MeshTile.ReadImmutable(bytes); min = tile.Min; max = tile.Max; }
                            Include(min, max);
                        }
                        foreach(var splat in splatEntities)if(splat.Parameters["fit_bounds_min"] is JArray slo&&splat.Parameters["fit_bounds_max"] is JArray shi)Include(slo.Values<float>().ToArray(),shi.Values<float>().ToArray());
                        foreach(var volume in volumeEntities)if(volume.Parameters["bounds_min"] is JArray lo&&volume.Parameters["bounds_max"] is JArray hi)Include(lo.Values<float>().ToArray(),hi.Values<float>().ToArray());
                        if(lines.TryRootBounds(null,out var lineBounds))Include(new[]{lineBounds.min.x,lineBounds.min.y,lineBounds.min.z},new[]{lineBounds.max.x,lineBounds.max.y,lineBounds.max.z});
                        if(points.TryRootBounds(out var pointMin,out var pointMax))Include(new[]{pointMin.x,pointMin.y,pointMin.z},new[]{pointMax.x,pointMax.y,pointMax.z});
                        if(instances.TryRootBounds(null,out var instanceBounds))Include(new[]{instanceBounds.min.x,instanceBounds.min.y,instanceBounds.min.z},new[]{instanceBounds.max.x,instanceBounds.max.y,instanceBounds.max.z});
                        if(meshes.TryRootBounds(out var meshMin,out var meshMax))Include(new[]{meshMin.x,meshMin.y,meshMin.z},new[]{meshMax.x,meshMax.y,meshMax.z});
                        if(voxels.TryRootBounds(out var voxelBounds))Include(new[]{voxelBounds.min.x,voxelBounds.min.y,voxelBounds.min.z},new[]{voxelBounds.max.x,voxelBounds.max.y,voxelBounds.max.z});
                        if(grids.TryRootBounds(out var gridBounds))Include(new[]{gridBounds.min.x,gridBounds.min.y,gridBounds.min.z},new[]{gridBounds.max.x,gridBounds.max.y,gridBounds.max.z});
                        foreach (var cloud in depths.Visible) Include(cloud.Projection.bounds_min, cloud.Projection.bounds_max);
                        foreach (var entity in imageEntities)
                        {
                            if (entity.Parameters["image_plane"] is not JArray corners) continue;
                            foreach (var corner in corners)
                            {
                                var xyz = (JArray)corner;
                                var point = new[] { xyz[0].Value<float>(), xyz[1].Value<float>(), xyz[2].Value<float>() };
                                Include(point, point);
                            }
                        }
                        if (!first) {
                        // Visibility is a user/tutorial choice, not a fitting input. A
                        // source-bound initial fit retains the same opening transform
                        // when its prior map is hidden before the first renderer frame.
                        var fitBounds=activeExample?.InitialSpatialFit??bounds;
                        var presentationCenter=activeExample?.SpatialFit?.center??fitBounds.center;
                        sourceBounds = fitBounds; haveSourceBounds = true;
                        var extent = Mathf.Max(.01f,FitExtent(fitBounds));
                        // Calibration/markers can precede the map. Expand the initial fit when
                        // substantial spatial data arrives, without resetting ordinary updates.
                        if (!hasFittedGeometry || (!motion.manipulating && SpatialPresentation?.HasAcceptedInteraction!=true && extent > fittedExtent * 1.5f)) {
                            workspaceBounds = fitBounds; haveWorkspaceBounds = true;
                            points.recordingCenter = presentationCenter;
                            sceneHalfHeight = Mathf.Abs(points.wireToUnity.MultiplyVector(fitBounds.size).y) * .5f;
                            motion.PanelAnchorReferenceScale=Mathf.Min(1,.6f/extent);
                            motion.SetInitialScale(Mathf.Min(1, .6f / extent)*InitialExampleScale);
                            fittedExtent = extent; fitted = hasFittedGeometry = true; InitializeSpatialPresentation();Show(); motion.PrepareContentReveal();
                        }
                        }
                    }
                    if (!fitted && (geometry.Length == 0 || !haveSourceBounds)) { fitted = true; InitializeSpatialPresentation();Show(); }
                    if (!dirty) { appliedSceneRevision = Session.PresentationSceneRevision; if(!Session.IsLocal)Session.MarkPresented(appliedSceneRevision); ObserveTimelinePresentation(); motion.ContentReady = true; }
                    var reductions = Session.Scene.Representations.Where(e => e.Reduced).Select(e =>
                        $"#{e.entity_idx}: {e.rate.delivered_hz:0.#}/{e.rate.source_hz:0.#} Hz · {e.density.delivered}/{e.density.source} {e.density.unit}");
                    Status = $"{Session.Scene.Entities.Count} entities · {Session.Timeline.Current.timeline}: {Session.Timeline.Current.t}\n" +
                        string.Join("\n", reductions) + "\n" + string.Join("\n", images.Diagnostics(imageEntities)) + string.Concat((volumes?.Diagnostics??Enumerable.Empty<string>()).Concat(tensorDiagnostics.Values).Select(reason=>"\n"+reason)) + (dirty ? "\nLoading visible tiles…" : "") +
                        string.Join("", Session.Scene.Representations.Where(e => e.Parameters["reason"]?.Type == JTokenType.String).Select(e => "\n" + (string)e.Parameters["entity_path"] + ": " + (string)e.Parameters["reason"]));
                }
                catch (Exception error) { AudioRenderer?.MuteImmediately(); PresentationError = Status = error.Message; dirty = false; }
            }
            if (Session != null) foreach (var plot in plotPanels.Values)
            {
                plot.SetCursor(Session.Timeline.Current.t);UpdatePlotFollow(plot);
                plot.GetComponent<CanvasGroup>().alpha = motion.Opacity;
                var index = plotPanels.Keys.OrderBy(v => v).ToList().IndexOf(plot.ViewId);
                var position = new Vector3(.6f, .25f + index * .32f, 0);
                var plotScale = .000625f * theme.xrScale;
                if (WorkspacePanels != null && WorkspacePanels.TryGetViewRect(plot.ViewId, out var rectangle))
                {
                    position = new Vector3((rectangle.center.x-.5f)*1.6f, .35f+(.5f-rectangle.center.y)*.9f, 0);
                    plotScale = Mathf.Min(rectangle.width*1.6f/640,rectangle.height*.9f/280)*.94f;
                }
                PanelMotion.ResolveSlot(motion, position, out var panelPosition, out var panelRotation);
                var plotMotion = PanelMotion.Apply(plot.transform, motion, panelPosition, panelRotation, plotScale, motion.requested && (WorkspacePanels == null || WorkspacePanels.VisibleViews.Contains(plot.ViewId)), index);
                plot.GetComponent<CanvasGroup>().alpha = plotMotion.Opacity;
                PanelWindowController.PresentCanvas(plot.GetComponent<Canvas>(),plotMotion);
            }
            UpdateAssistantPlotPresentation();UpdateRecordedTextPanels();
            UpdateTensorPanels(); UpdateGraphPanels(); UpdateTablePanels(); UpdateCategoryPanels(); UpdateAudioPanels(); UpdateMaps();
            UpdateLoadGovernor(); UpdateNetworkDelivery();
            if (WorkspacePanels != null) WorkspacePanels.gameObject.SetActive((Ready||NetworkRecovery)&&(motion.Visibility != WorkspaceVisibility.Hidden||NetworkRecovery));
            if (panel != null)
            {
                if(NetworkRecovery)panelMotion.requested=true;
                else if (Ready && fitted)
                {
                    panelMotion.requested = motion.PanelsReady&&!motion.TutorialPanelsHeld&&motion.TimelineRequired;
                    panelMotion.ConfigureChoreography(MotionRole.Timeline, 0, PanelMotion.ActivePanelCount(motion));
                }
                else panelMotion.requested=false;
                panel.alpha = panelMotion.Opacity;
                PanelWindowController.PresentCanvas(panelCanvas,panelMotion,Ready||NetworkRecovery);
            }
            UpdatePresentation();
            ObserveExampleLoading();
            UpdateRecordedSubjectPin();
            openingStableSeconds=OpeningSurfacesReady?openingStableSeconds+PresentationTime.DeltaTime:0;EnsureRecordedSubjectAnnotations();ObserveOpeningPlayback();
            if(Session?.IsLocal==true)localSceneApply?.RetainCpuInputs(Session);
            UpdateSavedSettings();
        }
        SceneChanges rendererChanges;
        RerunXRSession rendererChangeOwner;
        long rendererChangeRevision=-1;

        public WorkspaceSpatialPresentation SpatialPresentation=>motion?.SpatialPresentation;
        public void Show()
        {
            var forward = Vector3.ProjectOnPlane(view.transform.forward, Vector3.up).normalized;
            if (forward.sqrMagnitude < .1f) forward = Vector3.forward;
            if(SpatialPresentation?.Initialized==true)motion.Place(SpatialPresentation.PlatformCenter,SpatialPresentation.PlatformYaw);
            else motion.Place(view.transform.position + forward * .9f - Vector3.up * (.45f - sceneHalfHeight * motion.targetScale), Quaternion.LookRotation(forward).eulerAngles.y);
            if(motion.PanelAnchorReferenceScale<=0)motion.PanelAnchorReferenceScale=motion.targetScale;
            PanelMotion.ResetFacing(motion);
            motion.requested = true;
        }
        public void Toggle() { if (!motion.requested) Show(); else motion.requested = false; }
        public void Scrub(int direction)
        {
            if (!Ready || Session == null || Time.unscaledTime - lastScrub < .1f) return;
            lastScrub = Time.unscaledTime; AudioRenderer?.SuspendForSeek();
            var definition = Session.ActiveTimeline; if (definition == null || definition.IsNavigation) return;
            CancelObsoleteTensors(); splats?.CancelObsoletePlayback(); volumes?.CancelObsoletePlayback(); depths.CancelObsoletePlayback(); grids.CancelObsoletePlayback(); voxels.CancelObsoletePlayback();
            ResetTimelineSeek();CancelPointPresentation();CancelMapPresentation();
            ExecuteReplayControl((session,cancellation)=>session.StepAsync(direction < 0 ? -1 : 1,cancellation));
        }
        void PumpVideo()
        {
            LastVideoUploadBytes=0;
            if(Session==null||lifetime==null||videos==null)return;
            videos.MaxUploadBytesPerFrame=motion.manipulating?1536*1024:4*1024*1024;
            try {
                foreach(var configuration in Session.Videos.Configurations.ToArray()) {
                    if(!videos.HasStream(configuration.StreamId))continue;
                    var error=videos.DecoderError(configuration.StreamId);
                    if(error!=null){ReportVideoFailure(configuration.StreamId,configuration.EntityIdx,error);continue;}
                    while(Session.Videos.TryPeek(configuration.StreamId,out var sample)&&videos.Enqueue(sample))Session.Videos.TryTake(configuration.StreamId,out _);
                    if(Session.Videos.IsEnded(configuration.StreamId)&&Session.Videos.IsDrained(configuration.StreamId))videos.End(configuration.StreamId);
                }
                LastVideoUploadBytes=videos.Pump();
                if(videoAckTask==null||videoAckTask.IsCompleted) {
                    if(videoAckTask?.IsFaulted==true)throw videoAckTask.Exception.GetBaseException();
                    videoAckTask=Session.FlushVideoAcksAsync(lifetime.Token);
                }
            }catch(OperationCanceledException){}catch(Exception error){Status="Video: "+error.Message;}
        }
        void ReportVideoFailure(uint streamId,uint entityIdx,string reason)
        {
            if(!failedVideoStreams.Add(streamId))return;
            videos.Stop(streamId);
            SendReplayControl(new {type="video_failed",stream_id=streamId,entity_idx=entityIdx,reason=reason.Length>512?reason.Substring(0,512):reason});
        }
        LiveSourceFacts ActiveLiveSource
        {
            get {var sourceId=(string)Session?.Recording?["source_id"]??"live";return Session!=null&&Session.LiveSources.Sources.TryGetValue(sourceId,out var source)?source:null;}
        }
        string LiveSourceError=>ActiveLiveSource?.Phase==LiveSourcePhase.Failed||ActiveLiveSource?.Phase==LiveSourcePhase.ResyncRequired
            ?(ActiveLiveSource.Reason??(ActiveLiveSource.Phase==LiveSourcePhase.ResyncRequired?UiLocalization.Text("Source needs resync"):UiLocalization.Text("Source failed"))):null;
        public string LiveStatusText
        {
            get {
                var source=ActiveLiveSource;if(source==null)return ReplayStatusText;
                var status=source.Phase switch {LiveSourcePhase.Connecting=>UiLocalization.Text("Source connecting"),LiveSourcePhase.Streaming=>Session.Timeline.Current.mode=="follow_live"?UiLocalization.Text("Live"):UiLocalization.Text("Source streaming"),LiveSourcePhase.Reconnecting=>UiLocalization.Text("Source reconnecting"),LiveSourcePhase.Closed=>UiLocalization.Text("Source closed"),LiveSourcePhase.Failed=>UiLocalization.Text("Source failed"),_=>UiLocalization.Text("Source needs resync")};
                return status+((bool?)Session.Recording?["history_truncated"]==true?" · history truncated":source.UpstreamHistoryComplete==null?" · prior history unknown":"");
            }
        }
        public void ToggleFollowLive()
        {
            if(!Ready||Session==null||!LiveSourceCatalog.Negotiated(Session.Hello))return;
            ResetTimelineSeek();
            CancelObsoleteTensors(); splats?.CancelObsoletePlayback(); volumes?.CancelObsoletePlayback(); depths.CancelObsoletePlayback();grids.CancelObsoletePlayback();voxels.CancelObsoletePlayback();
            SendReplayControl(LiveSourceCatalog.FollowRequest(Session.Hello,Session.Timeline.Current.mode!="follow_live"));
        }
        long automaticPlaybackSource=-1;RerunXRSession automaticPlaybackOwner;bool automaticPlaybackIssued;
        void ObserveOpeningPlayback(){
            if(Session!=automaticPlaybackOwner||Session?.SourceGeneration!=automaticPlaybackSource){automaticPlaybackOwner=Session;automaticPlaybackSource=Session?.SourceGeneration??-1;automaticPlaybackIssued=false;}
            // The initial source/subject must be prepared, but authored narration
            // and the opening animation never hold the recording clock.
            if(Session==null||automaticPlaybackIssued||!Ready||!motion.ContentReady||Loading||motion.MenuSuspended||
                Session.ActiveTimeline==null||Session.ActiveTimeline.IsNavigation||Session.ActiveTimeline.Bounds.Start>=Session.ActiveTimeline.Bounds.End||
                Session.LiveSources.Sources.Count>0||Onboarding?.InitialPlaybackReady==false)return;
            automaticPlaybackIssued=true;if(!TimelinePlayingIntent)TogglePlayback();
        }
        public void CancelOpeningAutoplay(){automaticPlaybackIssued=true;}
        public void TogglePlayback()
        {
            if (!Ready || Session == null || Session.ActiveTimeline?.IsNavigation==true) return;
            CancelOpeningAutoplay();
            bool atEnd=Session.ActiveTimeline!=null&&Session.Timeline.Current.mode!="follow_live"&&Session.Timeline.Current.t>=Session.ActiveTimeline.Bounds.End;var playing=!TimelinePlayingIntent;loopPauseRequested=!playing;AudioRenderer?.MuteImmediately();
            if(atEnd&&playing){ResetTimelineSeek();QueueTime(Session.ActiveTimeline.name,Session.ActiveTimeline.Bounds.Start,true,true);FinishTimelineGesture();return;}
            if(seekRequests.PlayingIntent.HasValue){seekRequests.SetPlayingIntent(playing);return;}
            seekResumeCancellation?.Cancel();seekResumeIntent=false;
            ExecuteReplayControl((session,cancellation)=>session.SetPlayingAsync(playing,cancellation));
        }
        public void ChangePlaybackSpeed()
        {
            if (!Ready || Session == null || Session.ActiveTimeline?.IsNavigation==true) return;
            var current = Session.Timeline.Current;
            AudioRenderer?.MuteImmediately();
            var next = PlaybackRates.Next(current.speed);
            presentationPreferences?.SavePlaybackSpeed((float)next);
            ExecuteReplayControl((session,cancellation)=>session.SetSpeedAsync(next,cancellation));
        }
        void SendReplayControl(object request)
            => ExecuteReplayControl((session,cancellation)=>session.SendAsync(request,cancellation));
        async void ExecuteReplayControl(Func<RerunXRSession,CancellationToken,Task> execute)
        {
            CancelPickInput();
            if (Session == null || lifetime == null) return;
            var session = Session; var cancellation = lifetime.Token;
            try { await execute(session, cancellation); }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (Session == session && !cancellation.IsCancellationRequested) Status = error.Message; }
        }
        public void SeekFraction(double fraction, bool immediate = true)
        {
            var definition = Session?.ActiveTimeline; if (!Ready || definition == null || definition.IsNavigation) return;
            QueueTime(definition.name, NavigationBounds.AtFraction(fraction), immediate);
        }
        public void NextTimeline()
        {
            if (!Ready || Session == null || Session.Timelines.Count == 0) return;
            var index = Session.Timelines.ToList().FindIndex(t => t.name == Session.Timeline.Current.timeline);
            var next = Session.Timelines[(index + 1) % Session.Timelines.Count];
            QueueTime(next.name, next.Bounds.Start,playing:false);
        }
        bool subscriptionPending,subscriptionSending,subscriptionTarget;
        string subscriptionSignature;
        void SetSubscription(bool visible){if(!visible)AudioRenderer?.MuteImmediately();if(!visible)ReleasePointPresentation();subscriptionRequested=subscriptionTarget=visible;subscriptionPending=true;}
        async void FlushSubscription()
        {
            if(!subscriptionPending||subscriptionSending||Session==null||lifetime==null)return;
            var session=Session;var cancellation=lifetime.Token;
            var request=new {type="subscribe_request",views=subscriptionTarget?(WorkspacePanels?.VisibleViews??new uint[]{0}).Where(id=>arkitPosePlot==null||id!=RerunXR.Client.Packages.DerivedPosePlot.ViewId).ToArray():Array.Empty<uint>(),active_tabs=WorkspacePanels?.ActiveTabOverrides,visibility=WorkspacePanels?.VisibilityOverrides?.Where(pair=>arkitPosePlot==null||pair.Key!=RerunXR.Client.Packages.DerivedPosePlot.ViewId).ToDictionary(pair=>pair.Key,pair=>pair.Value)};
            var signature=JObject.FromObject(request).ToString(Newtonsoft.Json.Formatting.None);
            subscriptionPending=false;if(signature==subscriptionSignature)return;
            subscriptionSending=true;
            try {await session.SetViewsAsync(request.views,cancellation,request.active_tabs,request.visibility);if(Session==session)subscriptionSignature=signature;}
            catch(OperationCanceledException){}
            catch(Exception error){if(Session==session&&!cancellation.IsCancellationRequested){Status=error.Message;subscriptionPending=true;}}
            finally{if(Session==session)subscriptionSending=false;}
        }
        /// <summary>Completed renderer membership refreshes, including local source-eye changes.</summary>
        public long MembershipRevision{get;private set;}
        bool ApplyPlots(IEnumerable<SceneEntity> entities)
        {
            ApplyRecordedTextPanels(entities);
            var series = entities.Where(e => e.kind == "series").ToArray();
            var keep = new HashSet<uint>(series.Select(e => e.view_id));
            foreach (var id in plotPanels.Keys.Where(id => !keep.Contains(id)).ToArray()) { Destroy(plotPanels[id].gameObject); plotPanels.Remove(id); }
            var ready = true;
            foreach (var entity in series)
            {
                if (entity.Parameters["window"] is not JArray window || window.Count != 2) continue;
                var start = window[0].Value<long>(); var end = window[1].Value<long>();
                if (!plotPanels.TryGetValue(entity.view_id, out var plot))
                {
                    var root = new GameObject("Recorded scalar plot", typeof(Canvas), typeof(CanvasGroup)); root.transform.SetParent(transform, false);
                    root.transform.localScale = Vector3.one * .000625f * theme.xrScale;
                    root.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
                    plot = root.AddComponent<SeriesPanelRenderer>();
                    var viewId = entity.view_id;
                    plot.Initialize(viewId, (string)entity.Parameters["name"]=="/plots/odom"?"Odometry X/Y (m)":(string)entity.Parameters["name"]=="/plots/cmd_vel"?UiLocalization.Text("Commanded motion"):(string)entity.Parameters["name"] ?? UiLocalization.Text("Recorded scalars"), (string)entity.Parameters["units"] ?? "", theme, start, end, (lo, hi) => RequestPlotWindow(viewId,lo,hi));
                    PanelMotion.SetViewPersistenceKey(plot.transform,entity.view_id,"plot",null,"plot."+(string)Session.Recording?["store_id"]+"."+entity.view_id);
                    plot.SelectionRequested += key => SetSelection(key);
                    plot.FollowChanged+=follow=>{plotFollowWindows.Remove(viewId);plotRefreshDue.Remove(viewId);};
                    plot.ShowAllRequested+=()=>{var bounds=Session?.ActiveTimeline?.Bounds;if(bounds.HasValue)RequestPlotWindow(viewId,bounds.Value.Start,bounds.Value.End);};
                    plot.SetSelected(SelectedEntity);
                    plotPanels.Add(entity.view_id,plot);
                }
                plot.RefreshSourceVisibility(id=>WorkspacePanels==null||WorkspacePanels.SourceVisible(id));
                if(ApplyLocalPlotFrame(plot,entity))continue;
                if(entity.Parameters["channels"] is JArray channels)plot.SetChannels(PlotChannelStyle.Read(channels));
                plot.SetTemporal((string)entity.Parameters["time_type"] != "sequence");
                plot.SetWindow(start,end);SyncLocalPlotContext(plot);
                if (entity.Parameters["series"] is JArray names) foreach (var name in names.OfType<JObject>()) plot.SetSeriesName(name["entity_idx"].Value<uint>(), (string)name["name"]);
                foreach (var id in entity.blob_ids)
                {
                    var bytes = Session.Blobs.Get(id); if (bytes == null) {ready = false; continue;}
                    plot.Apply(new SeriesTile(bytes));
                }
            }
            return ready;
        }
        async void RequestPlotWindow(uint viewId,long start,long end)
        {
            if (Session == null || lifetime == null) return;
            var owner=Session;var limits=owner.ActiveTimeline?.Bounds;if(limits.HasValue){decimal span=Math.Min(Math.Max(1,(decimal)end-start),(decimal)limits.Value.End-limits.Value.Start);decimal low=Math.Max(limits.Value.Start,Math.Min(start,(decimal)limits.Value.End-span));start=(long)low;end=(long)(low+span);}if(plotPanels.TryGetValue(viewId,out var boundedPanel))boundedPanel.ClampRequestedWindow(start,end);RestoreCommittedPlotWindow(viewId);
            if(arkitPosePlot!=null&&viewId==RerunXR.Client.Packages.DerivedPosePlot.ViewId){arkitPoseFrame=arkitPosePlot.Query(start,end,640);if(plotPanels.TryGetValue(viewId,out var derivedPanel))PresentDerivedPlot(derivedPanel);return;}
            try { await owner.RequestPlotWindowAsync(viewId,start,end,640,lifetime.Token); }
            catch (OperationCanceledException) { if(Session==owner)RejectPlotWindow(viewId,start,end); }
            catch (Exception error) { if(Session==owner){RejectPlotWindow(viewId,start,end);Status=error.Message;} }
        }
        public void FocusEntity(PresentationKey key)
        {
            if(Session?.Scene.Representations.Any(entity=>entity.Key.Equals(key)&&entity.Parameters["interactive"]?.Value<bool>()==false)==true)return;
            SetSelection(key);
            if(points.SpatialViews?.FocusEntity(key)==true)return;
            if (!TryGetSourceBounds(key.EntityIndex, out var bounds)) return;
            // Other sources remain visible, so focus changes the center while retaining
            // the user's scale and the complete scene's pedestal and manipulation bounds.
            if(haveSourceBounds){workspaceBounds=sourceBounds;haveWorkspaceBounds=true;}
            points.recordingCenter=bounds.center;
            if(haveWorkspaceBounds)sceneHalfHeight=Mathf.Abs(points.wireToUnity.MultiplyVector(workspaceBounds.size).y)*.5f;
            Show();
        }
        bool TryGetSourceBounds(uint entityIndex, out Bounds result)
        {
            result = default;
            var entity = Session?.Scene.Representations.FirstOrDefault(e => e.entity_idx == entityIndex);
            if (entity == null) return false;
            var first=true; var bounds=new Bounds();
            void Include(Vector3 value) { if(first){bounds=new Bounds(value,Vector3.zero);first=false;}else bounds.Encapsulate(value); }
            if(meshes.TryRootBounds(entityIndex,out var meshMin,out var meshMax)){Include(meshMin);Include(meshMax);}
            if(voxels.TryRootBounds(entityIndex,out var voxelBounds)){Include(voxelBounds.min);Include(voxelBounds.max);}
            if(grids.TryRootBounds(entityIndex,out var gridBounds)){Include(gridBounds.min);Include(gridBounds.max);}
            if(instances.TryRootBounds(entityIndex,out var instanceBounds)){Include(instanceBounds.min);Include(instanceBounds.max);}
            if(lines.TryRootBounds(entityIndex,out var lineBounds)){Include(lineBounds.min);Include(lineBounds.max);}
            if(points.TryRootBounds(entityIndex,out var pointMin,out var pointMax)){Include(pointMin);Include(pointMax);}
            foreach(var rep in Session.Scene.Representations.Where(e=>e.entity_idx==entity.entity_idx))
            {
                if(rep.Parameters["image_plane"] is JArray plane) foreach(var corner in plane.OfType<JArray>()) Include(new Vector3(corner[0].Value<float>(),corner[1].Value<float>(),corner[2].Value<float>()));
                var boundsParameters=rep.Parameters;if(rep.kind=="splats"&&splats!=null&&splats.TryPresented(rep.Key,out var shownSplat)&&shownSplat!=null)boundsParameters=shownSplat.Entity.Parameters;
                var boundMin=rep.kind=="splats"?boundsParameters["fit_bounds_min"]??boundsParameters["bounds_min"]:boundsParameters["bounds_min"];var boundMax=rep.kind=="splats"?boundsParameters["fit_bounds_max"]??boundsParameters["bounds_max"]:boundsParameters["bounds_max"];
                if(boundMin is JArray min && boundMax is JArray max) {Include(new Vector3(min[0].Value<float>(),min[1].Value<float>(),min[2].Value<float>()));Include(new Vector3(max[0].Value<float>(),max[1].Value<float>(),max[2].Value<float>()));}
                foreach(var id in rep.blob_ids)
                {
                    var bytes=Session.Blobs.Get(id);if(bytes==null)continue;
                    var header=BinaryHeader.Read(bytes);float[] lo=null,hi=null;
                    if(header.FourCC=="PNTS")continue;
                    else if(header.FourCC=="LINE")continue;
                    else if(header.FourCC=="MESH" && rep.kind!="voxel_grid" && rep.kind!="mesh"){var tile=MeshTile.ReadImmutable(bytes);lo=tile.Min;hi=tile.Max;}
                    else if(header.FourCC=="INST")continue;
                    if(lo!=null){Include(new Vector3(lo[0],lo[1],lo[2]));Include(new Vector3(hi[0],hi[1],hi[2]));}
                }
            }
            result = bounds; return !first;
        }
        public void SetSelection(PresentationKey? key)
        {
            if(points!=null){points.highlightColor=theme.selection;points.SetSelected(key);}
            SelectedEntity = key; selectionRevision = qualityControlsRevision = -1;
            foreach(var graph in GraphPanels)graph.SetSelected(key);
            foreach(var p in StatePanels)p.SetSelected(key);foreach(var p in BarPanels)p.SetSelected(key);
            foreach(var tensor in TensorPanels)tensor.SetSelected(key); WorkspacePanels?.SetSelected(key); images?.SetSelected(key); depthPanels?.SetSelected(key); videos?.SetSelected(key);
            foreach (var plot in plotPanels.Values) plot.SetSelected(key);
            if (!key.HasValue) selection?.Clear();
            SourceSelectionChanged(key);
        }
        SceneEntity VisibleImageOverlays(SceneEntity entity)
        {
            return WorkspacePanels==null?entity:ActionableEntityDescriptor.ProjectImageVisibility(entity,WorkspacePanels.SourceVisible);
        }
        static IEnumerable<ulong> PoseResourceIds(SceneEntity representation)
        {
            if(representation.Parameters["pose_blob_id"] is JToken direct && direct.Type!=JTokenType.Null) yield return StrictJson.Unsigned64(direct);
            if(representation.Parameters["mesh_draws"] is JArray draws)
                foreach(var draw in draws.OfType<JObject>())
                    if(draw["pose_blob_id"] is JToken id && id.Type!=JTokenType.Null)yield return StrictJson.Unsigned64(id);
        }
        string SelectedRateClass()
        {
            if (Session == null || !SelectedEntity.HasValue) return null;
            var rep = GeoForSource(SelectedEntity.Value)??Session.Scene.Representations.FirstOrDefault(e => e.entity_idx == SelectedEntity.Value.EntityIndex && e.kind != "unsupported");
            if(rep?.Parameters["rate_class"]?.Type==JTokenType.String)return rep.Parameters["rate_class"].Value<string>();
            return (rep?.kind == "image"||rep?.kind=="tensor_panel") ? ((bool?)rep.Parameters["transcoded"]==true?"video_transcoded":"images") : (rep?.kind == "mesh" || rep?.kind == "voxel_grid" || rep?.kind == "grid_map") ? "meshes" : (rep?.kind == "depth" || rep?.kind == "depth_panel") ? "depth" : rep?.kind == "points" || rep?.kind == "lines" || rep?.kind == "skeleton" || rep?.kind == "labels" || rep?.kind == "instances" ? "points" : null;
        }
        public void RestoreViews() => WorkspacePanels?.RestoreViews();
        public void ChangeSelectedClassRate(int direction)
        {
            if(Session?.IsLocal==true){Status=UiLocalization.Text("This recording uses fixed prepared quality");return;}
            var name = SelectedRateClass();
            if (name == null || !Session.Scene.ClassRates.TryGetValue(name,out var cap)) return;
            if(!RerunXRSession.TryClassRateMaximum(name,out var maximum))return;
            var next = Mathf.Clamp(cap + (direction < 0 ? -1 : 1), Mathf.CeilToInt((float)Session.Scene.MinimumRate), maximum);
            if (next != cap) {SetDesiredLoadRate(name,next);ExecuteReplayControl((session,cancellation)=>session.SetClassRatesAsync(new Dictionary<string,int>{{name,next}},cancellation));}
        }
        void RefreshQualityControls()
        {
            if (Session == null || WorkspacePanels == null || qualityControlsRevision == Session.PresentationSceneRevision) return;
            qualityControlsRevision = Session.PresentationSceneRevision;
            var rep = SelectedEntity.HasValue ? GeoForSource(SelectedEntity.Value)??Session.Scene.Representations.FirstOrDefault(e => e.entity_idx == SelectedEntity.Value.EntityIndex) : null;
            if (rep == null) {RefreshSplatControls(false);WorkspacePanels.SetQualityControls(0,false);return;}
            RefreshSplatControls(true);
            var name = SelectedRateClass(); var cap=0;
            var enabled = Session.SupportsDynamicQuality && name != null && RerunXRSession.TryClassRateMaximum(name,out _) && Session.Scene.ClassRates.TryGetValue(name,out cap);
            WorkspacePanels.SetQualityControls(cap,enabled,Session.IsLocal);
        }
        public void SetDominantHand(bool right) => SetDominantHand(right, true);
        void SetDominantHand(bool right, bool persist)
        {
            DominantRight = right; Manipulator?.SetDominantHand(right);
            if (persist) SaveDeviceBoolean("rerunxr.dominantRight",right);
        }
        public void SetReducedMotion(bool value) => SetReducedMotion(value, true);
        void SetReducedMotion(bool value, bool persist)
        {
            ReducedMotion = value; motion.SetReducedMotion(value); panelMotion.SetReducedMotion(value);
            foreach (var element in GetComponentsInChildren<MotionSystem>(true)) element.SetReducedMotion(value);
            if (persist) SaveDeviceBoolean("rerunxr.reducedMotion",value);
        }
        public void RenderSpatialPresentation(){if(points==null||motion==null)return;if(points.SpatialViews==null){var spatial=gameObject.AddComponent<SpatialViewPresentation>();spatial.Initialize(this);points.SpatialViews=spatial;}points.SpatialViews.SubmitHero();}
#if UNITY_EDITOR
        public void RenderForReview()=>RenderSpatialPresentation();
#endif
        void UpdatePresentation()
        {
            UpdateCameraMarkers();
            if (MapBase == null) return;
            if(motion.MenuSuspended||motion.MenuVisibility<.999f)return;
            RefreshQualityControls();
            var center = motion.targetPosition;
            var radius = .3f;
            if (TryWorkspaceWorldBounds(out var world))
            {
                if(SpatialPresentation?.Initialized!=true){center = new Vector3(world.center.x, world.min.y - .003f, world.center.z);radius = Mathf.Max(world.size.x, world.size.z) * .55f;}
            }
            if(SpatialPresentation?.Initialized==true){center=SpatialPresentation.PresentedClip.Center;radius=SpatialPresentation.PresentedClip.Radius;}
            SetTimelineTarget(center);
            if(splats!=null)splats.enabled=motion.ContentReady&&!motion.OpeningHeld;
            if(volumes!=null)volumes.enabled=motion.ContentReady&&!motion.OpeningHeld;
            points.enabled = lines.enabled = meshes.enabled = depths.enabled = instances.enabled = voxels.enabled = grids.enabled = labels.enabled = motion.ContentReady&&!motion.OpeningHeld;
            var sourceError=PresentationError??LiveSourceError;
            var reconnecting=ActiveLiveSource?.Phase==LiveSourcePhase.Connecting||ActiveLiveSource?.Phase==LiveSourcePhase.Reconnecting;
            MapBase.SetPresentation(center, radius, string.IsNullOrEmpty(sourceError) && Session != null && (!Ready || !motion.ContentReady||reconnecting), sourceError);
            var sourceVisible = SelectedEntity.HasValue && (WorkspacePanels?.SourceVisible(SelectedEntity.Value.EntityIndex) ?? true);
            if (Session != null && SelectedEntity.HasValue && (selectionRevision != Session.PresentationSceneRevision || selectedSourceVisible != sourceVisible))
            {
                var key = SelectedEntity.Value;
                if (sourceVisible && TryGetPresentedSelectionBounds(key, out var bounds)) selection.SetBounds(bounds, true); else selection.Clear();
                selectionRevision = Session.PresentationSceneRevision; selectedSourceVisible = sourceVisible;
            }
        }
        public void FitScene()
        {
            if (!haveSourceBounds) return;
            sourceBounds=activeExample?.InitialSpatialFit??sourceBounds;
            workspaceBounds = sourceBounds; haveWorkspaceBounds = true; points.recordingCenter = activeExample?.SpatialFit?.center??sourceBounds.center;
            var extent = Mathf.Max(.01f, FitExtent(sourceBounds));
            motion.PanelAnchorReferenceScale=Mathf.Min(1,.6f/extent);
            motion.SetInitialScale(Mathf.Min(1,.6f/extent)*InitialExampleScale);
            sceneHalfHeight = Mathf.Abs(points.wireToUnity.MultiplyVector(sourceBounds.size).y)*.5f;
            InitializeSpatialPresentation();Show();
        }
        void InitializeSpatialPresentation()
        {
            var spatial=motion.EnsureSpatialPresentation();
            // Only accepted fitting/source initialization establishes these bounds;
            // ordinary scene updates never infer requested placement from rendering.
            var forward=Vector3.ProjectOnPlane(view.transform.forward,Vector3.up).normalized;if(forward.sqrMagnitude<.1f)forward=Vector3.forward;
            var circle=spatial.Initialized?spatial.PlatformCenter:view.transform.position+forward*.9f-Vector3.up*.45f;
            var yaw=spatial.Initialized?spatial.PlatformYaw:Quaternion.LookRotation(forward).eulerAngles.y;
            var pivot=Vector3.zero;float radius=theme.baseRadius;
            float minimumScale=Mathf.Min(theme.grabMinScale,motion.targetScale*.2f);
            if(haveSourceBounds){
                var basis=points.transform.worldToLocalMatrix*points.SceneMatrixFor(points.SpatialViews?.HeroView??0);
                var local=new Bounds();
                for(int i=0;i<8;i++){var q=basis.MultiplyPoint3x4(new Vector3((i&1)==0?sourceBounds.min.x:sourceBounds.max.x,(i&2)==0?sourceBounds.min.y:sourceBounds.max.y,(i&4)==0?sourceBounds.min.z:sourceBounds.max.z));if(i==0)local=new Bounds(q,Vector3.zero);else local.Encapsulate(q);}
                minimumScale=Mathf.Min(minimumScale,.12f/Mathf.Max(.01f,local.size.magnitude));
                var floor=local.min.y-.003f;if(points.SpatialViews!=null&&points.SpatialViews.TrySourceFloorInCenteredView(out var sourceFloor))floor=sourceFloor;
                pivot=new Vector3(local.center.x,floor,local.center.z);
                // Content magnification belongs to the recording profile; the
                // independently sized platform retains its fitted footprint.
                radius=Mathf.Max(.01f,Mathf.Max(local.size.x,local.size.z)*.55f*(motion.targetScale/InitialExampleScale));
            }
            ResetRecordedSubjectPinInitialization();spatial.Initialize(circle,yaw,radius,pivot,motion.targetScale,ActivePresentationProfile.SourceFloorPlane!=null);UpdateRecordedSubjectPin();spatial.ApplyRequested(motion);
            Manipulator?.SetScaleLimits(minimumScale,theme.grabMaxScale);
        }
        bool TryWorkspaceWorldBounds(out Bounds world)
        {
            world=default;if(!haveWorkspaceBounds)return false;
            var matrix=points.SceneMatrixFor(points.SpatialViews?.HeroView??0);
            var min=workspaceBounds.min;var max=workspaceBounds.max;
            for(var i=0;i<8;i++)
            {
                var corner=matrix.MultiplyPoint3x4(new Vector3((i&1)==0?min.x:max.x,(i&2)==0?min.y:max.y,(i&4)==0?min.z:max.z));
                if(i==0)world=new Bounds(corner,Vector3.zero);else world.Encapsulate(corner);
            }
            return true;
        }
        internal static Vector3 TimelineTarget(Bounds world,Vector3 viewer,float belowBase)
        {
            // Put the whole control surface ahead of the nearest map edge, rather
            // than underneath the map centre where geometry can cover its rail.
            var toward=Vector3.ProjectOnPlane(viewer-world.center,Vector3.up).normalized;
            if(toward.sqrMagnitude<.1f)toward=Vector3.back;
            var projectedExtent=Mathf.Abs(toward.x)*world.extents.x+Mathf.Abs(toward.z)*world.extents.z;
            var extent=Mathf.Max(projectedExtent,Mathf.Max(world.size.x,world.size.z)*.55f);
            var position=world.center+toward*(extent+.02f);
            position.y=world.min.y-Mathf.Max(.02f,belowBase);
            return position;
        }
        void SetTimelineTarget(Vector3 baseCenter)
        {
            if(panelMotion==null||!Ready||!fitted)return;
            baseCenter=MapBase!=null?MapBase.transform.position:baseCenter;
            var heading=WorkspacePanelLayout.Heading(motion);var toward=-(heading*Vector3.forward);
            var top=baseCenter+toward*((MapBase!=null?MapBase.WorldRadius:.3f)+.01f)-Vector3.up*.03f;
            var orientation=UiSurfaceOrientation.FacingViewerNoRoll(top-(view!=null?view.transform.position:top-heading*Vector3.forward),panelMotion.targetRotation);
            var half=TimelinePanel.PanelSize.y*.000625f*theme.xrScale*.375f*PanelGrabAnchor.RecordingPanelSize*(timelineGrab?.UniformScale??1)*.5f;
            var position=top-orientation*Vector3.up*(half+Mathf.Max(.048f,180*(Timeline!=null?Timeline.transform.lossyScale.x:.000234375f)));
            panelMotion.SetFullPose(position,orientation,1);
            timelineGrab?.SetSlot(position,orientation);
            panelMotion.manipulating=true;
        }
        void OnEnable(){Application.onBeforeRender+=AdvancePanelTarget;}
        void OnDisable(){Application.onBeforeRender-=AdvancePanelTarget;localOpenCancellation?.Cancel();CancelTransportRecovery();}
        void OnApplicationFocus(bool focused){if(Application.isEditor)return;localFocusLost=!focused;UpdateLocalSuspension();}
        void OnApplicationPause(bool paused){localApplicationPaused=paused;UpdateLocalSuspension();if(Session?.IsLocal==true)return;if(paused)CancelTransportRecovery();else if(recoveryOwner!=null){EnsureConnectionWizard();ConnectionWizard.ShowRecovery(RecoveryPhase.Stopped,UiLocalization.Text("App resumed. Reconnect this verified host explicitly."));ConnectionWizard.Place(view.transform);}}
        [BeforeRenderOrder(220)]
        void AdvancePanelTarget()
        {
            if(panelMotion==null||!Ready||!fitted)return;
            if(SpatialPresentation?.Initialized==true)SetTimelineTarget(SpatialPresentation.PresentedClip.Center);
            else if(TryWorkspaceWorldBounds(out var world))SetTimelineTarget(new Vector3(world.center.x,world.min.y-.003f,world.center.z));
            panelMotion.EvaluateAt(Time.realtimeSinceStartupAsDouble);
            panel.alpha=panelMotion.Opacity;PanelWindowController.PresentCanvas(panelCanvas,panelMotion);
        }
        void OnGUI()
        {
            if(!Application.isEditor||Onboarding?.Restricted==true)return;
            GUILayout.BeginArea(new Rect(20, 20, 520, 240), GUI.skin.box);
            GUILayout.Label("Rerun XR · local replay");
            if (!Ready)
            {
                GUILayout.Label("Server WebSocket URL"); endpoint = GUILayout.TextField(endpoint);
                if (GUILayout.Button(UiLocalization.Text("Connect"))) Connect();
                if (Session != null && Session.Recordings.Count > 1)
                    foreach (var recording in Session.Recordings)
                        if (GUILayout.Button("Open " + (string)recording["name"])) SelectRecording((string)recording["store_id"]);
            }
            GUILayout.Label(LiveStatusText);
            GUILayout.Label(NetworkStatusText);if(Session?.NetworkNegotiated==true&&GUILayout.Button(NetworkButtonText))CycleNetworkBudget();
            GUILayout.BeginHorizontal(); if (GUILayout.Button(UiLocalization.Text("Previous"))) Scrub(-1); if (GUILayout.Button(UiLocalization.Text("Next"))) Scrub(1);
            if (GUILayout.Button(motion.requested ? UiLocalization.Text("Hide workspace") : UiLocalization.Text("Show workspace"))) Toggle(); GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }
        public void SelectRecording(string store)
        {
            if(Session==null||lifetime==null)return;
            try{if(!Session.RecordingBrowser.Pending&&Session.RecordingBrowser.CurrentStore!=null){previousRecordingTimeline=Session.Timeline.Current.timeline;previousRecordingCursor=Session.Timeline.Current.t;previousRecordingSpeed=Session.Timeline.Current.speed;}Session.RecordingBrowser.Begin(store);BeginRecordingTransition();var command=++recordingCommand;QueueRecordingChoice(Session,store,command,lifetime.Token);}
            catch(Exception error){Status=error.Message;Session.RecordingBrowser.Fail(error.Message);}
        }
        void BuildPanel()
        {
            var anchor = new GameObject("Timeline anchor"); panelMotion = anchor.AddComponent<MotionSystem>(); panelMotion.theme = theme;panelMotion.ConfigureChoreography(MotionRole.Timeline);motion.TimelineDriver=panelMotion;
            var forward = Vector3.ProjectOnPlane(view.transform.forward, Vector3.up).normalized;
            if (forward.sqrMagnitude < .1f) forward = Vector3.forward;
            panelMotion.Place(view.transform.position + forward * 1.15f - Vector3.up * .6f, Quaternion.LookRotation(forward).eulerAngles.y);
            panelMotion.requested = false;
            var root = new GameObject("Replay controls", typeof(Canvas), typeof(CanvasGroup)); root.transform.SetParent(anchor.transform, false);
            root.transform.localScale = Vector3.one * .000625f * theme.xrScale;
            var canvas = root.GetComponent<Canvas>(); canvas.renderMode = RenderMode.WorldSpace;
            panelCanvas = canvas;canvas.enabled=false;
            panel = root.GetComponent<CanvasGroup>();panel.alpha=0;
            Timeline = root.AddComponent<TimelinePanel>(); Timeline.Initialize(this, panel);
            // The chrome/hit region belongs to the canvas, while its existing
            // parent driver retains timeline reveal and opacity choreography.
            timelineGrab=root.AddComponent<PanelGrabAnchor>();timelineGrab.Configure(motion,panelMotion);
            timelineGrab.SetSlot(panelMotion.targetPosition,Quaternion.Euler(0,panelMotion.targetYaw,0));
            timelineGrab.SetPersistenceIdentity("workspace","replay-timeline");
            var workspaceRoot = new GameObject("Workspace browser"); workspaceRoot.transform.SetParent(transform, false);
            WorkspacePanels = workspaceRoot.AddComponent<ReplayWorkspacePanels>(); WorkspacePanels.Initialize(theme); WorkspacePanels.DisplayName=path=>ActivePresentationProfile.DisplayName(path); WorkspacePanels.SetAnchor(motion.transform);workspaceRoot.SetActive(false);
            WorkspacePanels.SplatDensityStepRequested+=ChangeSplatDensity;WorkspacePanels.SplatDegreeStepRequested+=ChangeSplatDegree;
            WorkspacePanels.VisibilityChanged += () => { CancelPickInput(); meshMembershipDirty=true; labels.InvalidateScene(); splats?.InvalidateScene(); volumes?.InvalidateScene(); voxels.InvalidateScene(); grids.InvalidateScene(); dirty = true; if (Ready) SetSubscription(motion.requested); };
            WorkspacePanels.CameraAvailable=CameraAvailable;WorkspacePanels.CameraRequested+=LookThroughCamera;
            WorkspacePanels.RateStepRequested += ChangeSelectedClassRate;
            var pointer = gameObject.AddComponent<TimelinePointerInput>(); pointer.presenter = this;
        }
        void OnDestroy() { SaveLocalResume();recoveryDestroyed=true;CancelTransportRecovery(); recoveryOwner?.Dispose(); StopTeleop(); PanelMotion.SetPreferenceViews(null); DisposeConnectivity();connectionCompletion?.TrySetCanceled(); if(ConnectionWizard!=null)Destroy(ConnectionWizard.gameObject); ResetAudio(); ResetMaps(); ResetPicking(); ResetCategories(); ResetTables(); ResetGraphs(); ResetTensors(); TensorResources?.Dispose(); lifetime?.Cancel(); Session?.Dispose(); _ = RetireLocalLibraryOnDestroyAsync(); diskResources?.Dispose(); lifetime?.Dispose(); if (panelMotion != null) Destroy(panelMotion.gameObject); }
    }
}
