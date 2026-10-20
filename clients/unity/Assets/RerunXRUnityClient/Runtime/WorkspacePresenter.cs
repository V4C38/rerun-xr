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
    public sealed class WorkspacePresenter : MonoBehaviour
    {
        public Camera view;
        public PointRenderer points;
        public RoboticsLineRenderer lines;
        public RoboticsMeshRenderer meshes;
        public InstanceRenderer instances;
        public ReplayWorkspacePanels WorkspacePanels { get; private set; }
        public IEnumerable<SeriesPanelRenderer> PlotPanels => plotPanels.Values;
        readonly Dictionary<uint, SeriesPanelRenderer> plotPanels = new Dictionary<uint, SeriesPanelRenderer>();
        public DepthCloudRenderer depths;
        public ImagePanelRenderer images;
        public MotionSystem motion;
        public RerunTheme theme;
        public string endpoint = "ws://127.0.0.1:8787/ws", token = "";
        public string Status { get; private set; } = "Connect to a local RerunXRServer";
        public bool Ready { get; private set; }
        public RerunXRSession Session { get; private set; }
        CancellationTokenSource lifetime;
        public TimelinePanel Timeline { get; private set; }
        public bool Loading => dirty || (Session != null && Session.SceneRevision != appliedSceneRevision);
        long appliedSceneRevision;
        CanvasGroup panel;
        Canvas panelCanvas;
        MotionSystem panelMotion;
        float sceneHalfHeight, fittedExtent;
        bool dirty, fitted, hasFittedGeometry;
        float lastScrub;
        float nextTimeRequest;
        long? pendingTime;
        string pendingTimeline;
        bool subscriptionRequested = true;
        void Start()
        {
            endpoint = PlayerPrefs.GetString("rerunxr.endpoint", endpoint);
            token = Environment.GetEnvironmentVariable("RERUN_XR_TOKEN") ?? token;
            // Session tokens are never persisted to PlayerPrefs.
            var arguments = Environment.GetCommandLineArgs();
            for (var i = 0; i + 1 < arguments.Length; i++)
            {
                if (arguments[i] == "--rerun-xr-url") endpoint = arguments[++i];
                else if (arguments[i] == "--rerun-xr-token") token = arguments[++i];
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
            using (var intent = activity.Call<AndroidJavaObject>("getIntent"))
            {
                endpoint = intent.Call<string>("getStringExtra", "rerun_xr_url") ?? endpoint;
                token = intent.Call<string>("getStringExtra", "rerun_xr_token") ?? token;
            }
#endif
            if (instances == null) instances = points.gameObject.AddComponent<InstanceRenderer>();
            instances.points = points; instances.motion = motion;
            BuildPanel();
            images.FocusRequested += FocusEntity;
            if (!string.IsNullOrWhiteSpace(token)) Connect();
        }
        public async void Connect()
        {
            lifetime?.Cancel(); Session?.Dispose(); lifetime?.Dispose();
            lifetime = new CancellationTokenSource(); var cancellation = lifetime.Token;
            var session = new RerunXRSession(); session.BlobUnavailable += images.CancelUnavailable; Session = session; Ready = fitted = hasFittedGeometry = false;
            depths.ResetScene(); images.ResetScene();
            pendingTime = null; subscriptionRequested = true; sceneHalfHeight = fittedExtent = 0;
            appliedSceneRevision = 0;
            motion.requested = false; panelMotion.requested = true;
            try
            {
                Status = "Connecting…";
                var uri = new Uri(endpoint);
                await session.ConnectAsync(uri, token, cancellation);
                PlayerPrefs.SetString("rerunxr.endpoint", endpoint);
                while (!cancellation.IsCancellationRequested)
                {
                    var type = await session.ReceiveAsync(cancellation);
                    if (type == "error" && session.PlaybackDiagnostic != null) Status = "Playback paused: " + session.PlaybackDiagnostic;
                    if (type == "blueprint")
                    {
                        var coordinates = (string)session.Blueprint["views"]?[0]?["view_coordinates"];
                        points.wireToUnity = Axes(coordinates);
                    }
                    if (type == "recording")
                    {
                        Ready = fitted = hasFittedGeometry = false; sceneHalfHeight = fittedExtent = 0; pendingTime = null;
                        images.ResetScene(); depths.ResetScene();
                    }
                    if (type == "scene" || type == "PNTS" || type == "LINE" || type == "MESH" || type == "DPTH" || type == "IMG " || type == "INST" || type == "SERS") dirty = true;
                    if (type == "scene" && !Ready)
                    {
                        Ready = true;
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (!cancellation.IsCancellationRequested) { Status = error.Message; Debug.LogError("Rerun XR: " + error.Message); }
            }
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
        void Update()
        {
            if (Keyboard.current?.spaceKey.wasPressedThisFrame == true) Toggle();
            if (Keyboard.current?.leftArrowKey.wasPressedThisFrame == true) Scrub(-1);
            if (Keyboard.current?.rightArrowKey.wasPressedThisFrame == true) Scrub(1);
            FlushTimeRequest();
            if(Session!=null) images.Playing = Session.Timeline.Current.mode == "playing";
            if (Ready && fitted)
            {
                if (motion.requested && !subscriptionRequested) SetSubscription(true);
                else if (motion.Visibility == WorkspaceVisibility.Hidden && subscriptionRequested) SetSubscription(false);
            }
            if (Session != null && Ready && Loading)
            {
                WorkspacePanels?.Apply(Session.Blueprint, Session.Recording, Session.Scene.Representations);
                if (Session.Blueprint?["views"] is JArray layoutViews && WorkspacePanels != null)
                    foreach (var layoutView in layoutViews.OfType<JObject>())
                        if (WorkspacePanels.TryGetViewRect(layoutView["view_id"].Value<uint>(), out var layoutRect)) images.SetViewRect(layoutView["view_id"].Value<uint>(), layoutRect);
                var representations = Session.Scene.Representations.Where(e => WorkspacePanels == null || WorkspacePanels.SourceVisible(e.entity_idx)).ToArray();
                var ids = representations.Where(e => e.kind == "points").SelectMany(e => e.blob_ids).Distinct().ToArray();
                var lineIds = representations.Where(e => e.kind == "lines").SelectMany(e => e.blob_ids).Distinct().ToArray();
                var meshIds = representations.Where(e => e.kind == "mesh").SelectMany(e => e.blob_ids).Distinct().ToArray();
                var depthEntities = representations.Where(e => e.kind == "depth").ToArray();
                var depthIds = depthEntities.SelectMany(e => e.blob_ids).Distinct().ToArray();
                var imageEntities = representations.Where(e => e.kind == "image").ToArray();
                var imageIds = imageEntities.SelectMany(e => e.blob_ids).Concat(Session.Scene.Representations.SelectMany(e => e.resource_blob_ids)).Distinct().ToArray();
                var instanceIds = representations.Where(e => e.kind == "instances").SelectMany(e => e.blob_ids).Distinct().ToArray();
                var geometry = ids.Concat(lineIds).Concat(meshIds).Concat(depthIds).Concat(instanceIds).ToArray();
                try
                {
                    // Aggregate normal allowance is 6 MiB; manipulation stays below 2 MiB.
                    // The point allowance also fits a maximum minor-1 radius tile atomically.
                    var pointsReady = points.Apply(ids, Session.Blobs, motion.manipulating ? 512 * 1024 : 1024 * 1024);
                    var instancesReady = instances.Apply(instanceIds, Session.Blobs, motion.manipulating ? 64 * 1024 : 256 * 1024);
                    instances.Visible.Clear(); instances.Visible.AddRange(instanceIds);
                    var linesReady = points.Residency.ApplyLines(lineIds, Session.Blobs, motion.manipulating ? 64 * 1024 : 256 * 1024);
                    var meshesReady = points.Residency.ApplyMeshes(meshIds, Session.Blobs, motion.manipulating ? 64 * 1024 : 256 * 1024);
                    var depthsReady = points.Residency.ApplyDepth(depthIds, Session.Blobs, motion.manipulating ? 128 * 1024 : 256 * 1024);
                    var imagesReady = images.Apply(imageIds, Session.Blobs, motion.manipulating ? 1024 * 1024 : 4 * 1024 * 1024);
                    if (images.Revision != Session.SceneRevision) images.SetScene(imageEntities, Session.SceneRevision);
                    if (depths.Revision != Session.SceneRevision) depths.SetScene(depthEntities, Session.SceneRevision);
                    depths.ApplyColor(Session.Scene.Representations, images);
                    lines.Visible.Clear(); lines.Visible.AddRange(lineIds);
                    meshes.SetScene(Session.Scene.Representations, images);
                    meshes.Visible.Clear(); meshes.Visible.AddRange(meshIds); dirty = !pointsReady || !linesReady || !meshesReady || !depthsReady || !imagesReady || !instancesReady;
                    var plotsReady = ApplyPlots(representations);
                    dirty |= !plotsReady;
                    if (!dirty) appliedSceneRevision = Session.SceneRevision;
                    if (geometry.Length > 0 && geometry.All(id => Session.Blobs.Get(id) != null))
                    {
                        var bounds = new Bounds(); var first = true;
                        void Include(float[] min, float[] max)
                        {
                            var lo = new Vector3(min[0], min[1], min[2]); var hi = new Vector3(max[0], max[1], max[2]);
                            if (first) { bounds = new Bounds(lo, Vector3.zero); first = false; }
                            bounds.Encapsulate(lo); bounds.Encapsulate(hi);
                        }
                        foreach (var id in ids.Concat(lineIds).Concat(meshIds))
                        {
                            var bytes = Session.Blobs.Get(id); float[] min, max;
                            if (BinaryHeader.Read(bytes).FourCC == "PNTS") { var tile = new PointTile(bytes); min = tile.Min; max = tile.Max; }
                            else if (BinaryHeader.Read(bytes).FourCC == "LINE") { var tile = new LineTile(bytes); min = tile.Min; max = tile.Max; }
                            else { var tile = new MeshTile(bytes); min = tile.Min; max = tile.Max; }
                            Include(min, max);
                        }
                        foreach (var id in instanceIds) if (instances.TryBounds(id, out var instanceMin, out var instanceMax)) Include(new[] { instanceMin.x, instanceMin.y, instanceMin.z }, new[] { instanceMax.x, instanceMax.y, instanceMax.z });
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
                        var extent = Mathf.Max(.01f, Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y,bounds.size.z)));
                        // Calibration/markers can precede the map. Expand the initial fit when
                        // substantial spatial data arrives, without resetting ordinary updates.
                        if (!hasFittedGeometry || (!motion.manipulating && extent > fittedExtent * 1.5f)) {
                            points.recordingCenter = bounds.center;
                            sceneHalfHeight = Mathf.Abs(points.wireToUnity.MultiplyVector(bounds.size).y) * .5f;
                            motion.SetInitialScale(Mathf.Min(1, .6f / extent));
                            fittedExtent = extent; fitted = hasFittedGeometry = true; Show();
                        }
                    }
                    if (!fitted && geometry.Length == 0) { fitted = true; Show(); }
                    var reductions = Session.Scene.Representations.Where(e => e.Reduced).Select(e =>
                        $"#{e.entity_idx}: {e.rate.delivered_hz:0.#}/{e.rate.source_hz:0.#} Hz · {e.density.delivered}/{e.density.source} {e.density.unit}");
                    Status = $"{Session.Scene.Entities.Count} entities · {Session.Timeline.Current.timeline}: {Session.Timeline.Current.t}\n" +
                        string.Join("\n", reductions) + "\n" + string.Join("\n", images.Diagnostics(imageEntities)) + (dirty ? "\nLoading visible tiles…" : "") +
                        string.Join("", Session.Scene.Representations.Where(e => e.Parameters["reason"]?.Type == JTokenType.String).Select(e => "\n" + (string)e.Parameters["entity_path"] + ": " + (string)e.Parameters["reason"]));
                }
                catch (Exception error) { Status = error.Message; dirty = false; }
            }
            if (Session != null) foreach (var plot in plotPanels.Values)
            {
                plot.SetCursor(Session.Timeline.Current.t);
                plot.GetComponent<Canvas>().enabled = motion.Visibility != WorkspaceVisibility.Hidden && (WorkspacePanels == null || WorkspacePanels.VisibleViews.Contains(plot.ViewId));
                plot.GetComponent<CanvasGroup>().alpha = motion.Opacity;
                var index = plotPanels.Keys.OrderBy(v => v).ToList().IndexOf(plot.ViewId);
                var position = new Vector3(.6f, .25f + index * .32f, 0);
                if (WorkspacePanels != null && WorkspacePanels.TryGetViewRect(plot.ViewId, out var rectangle))
                {
                    position = new Vector3((rectangle.center.x-.5f)*1.6f, .35f+(.5f-rectangle.center.y)*.9f, 0);
                    plot.transform.localScale = Vector3.one * Mathf.Min(rectangle.width*1.6f/640,rectangle.height*.9f/280)*.94f;
                }
                plot.transform.SetPositionAndRotation(motion.transform.position + motion.transform.rotation * position, motion.transform.rotation);
            }
            if (WorkspacePanels != null) WorkspacePanels.gameObject.SetActive(motion.Visibility != WorkspaceVisibility.Hidden || !Ready);
            if (panel != null)
            {
                if (Ready && fitted)
                {
                    panelMotion.targetPosition = motion.targetPosition - Vector3.up * (sceneHalfHeight * motion.targetScale + .26f);
                    panelMotion.targetYaw = motion.targetYaw; panelMotion.requested = motion.requested;
                }
                panel.alpha = panelMotion.Opacity;
                panelCanvas.enabled = panelMotion.Visibility != WorkspaceVisibility.Hidden;
            }
        }
        public void Show()
        {
            var forward = Vector3.ProjectOnPlane(view.transform.forward, Vector3.up).normalized;
            if (forward.sqrMagnitude < .1f) forward = Vector3.forward;
            motion.Place(view.transform.position + forward * .9f - Vector3.up * (.45f - sceneHalfHeight * motion.targetScale), Quaternion.LookRotation(forward).eulerAngles.y);
            motion.requested = true;
        }
        public void Toggle() { if (!motion.requested) Show(); else motion.requested = false; }
        public void Scrub(int direction)
        {
            if (!Ready || Session == null || Time.unscaledTime - lastScrub < .1f) return;
            lastScrub = Time.unscaledTime;
            var definition = Session.ActiveTimeline; if (definition == null) return;
            SendReplayControl(new { type = "step_request", direction = direction < 0 ? -1 : 1 });
        }
        public void TogglePlayback()
        {
            if (!Ready || Session == null) return;
            var current = Session.Timeline.Current;
            SendReplayControl(new { type = "time_request", mode = current.mode == "playing" ? "paused" : "playing" });
        }
        public void ChangePlaybackSpeed()
        {
            if (!Ready || Session == null) return;
            var current = Session.Timeline.Current;
            var next = current.speed < .75 ? 1.0 : current.speed < 1.5 ? 2.0 : .5;
            SendReplayControl(new { type = "time_request", speed = next });
        }
        async void SendReplayControl(object request)
        {
            if (Session == null || lifetime == null) return;
            var session = Session; var cancellation = lifetime.Token;
            try { await session.SendAsync(request, cancellation); }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (Session == session && !cancellation.IsCancellationRequested) Status = error.Message; }
        }
        public void SeekFraction(double fraction)
        {
            var definition = Session?.ActiveTimeline; if (!Ready || definition == null) return;
            QueueTime(definition.name, definition.Bounds.AtFraction(fraction));
        }
        public void NextTimeline()
        {
            if (!Ready || Session == null || Session.Timelines.Count == 0) return;
            var index = Session.Timelines.ToList().FindIndex(t => t.name == Session.Timeline.Current.timeline);
            var next = Session.Timelines[(index + 1) % Session.Timelines.Count];
            QueueTime(next.name, next.Bounds.Start);
        }
        void QueueTime(string timeline, long time) { pendingTimeline = timeline; pendingTime = time; }
        async void FlushTimeRequest()
        {
            if (!pendingTime.HasValue || Time.unscaledTime < nextTimeRequest || Session == null || lifetime == null) return;
            var session = Session; var cancellation = lifetime.Token; var time = pendingTime.Value; var timeline = pendingTimeline;
            pendingTime = null; nextTimeRequest = Time.unscaledTime + .1f;
            try { await session.SendAsync(new { type = "time_request", timeline, t = time, mode = "paused" }, cancellation); }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (Session == session && !cancellation.IsCancellationRequested) Status = error.Message; }
        }
        async void SetSubscription(bool visible)
        {
            var session = Session; var cancellation = lifetime.Token; subscriptionRequested = visible;
            try { await session.SendAsync(new { type = "subscribe_request", views = visible ? (WorkspacePanels?.VisibleViews ?? new uint[] { 0 }) : Array.Empty<uint>() }, cancellation); }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (Session == session && !cancellation.IsCancellationRequested) Status = error.Message; }
        }
        bool ApplyPlots(IEnumerable<SceneEntity> entities)
        {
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
                    plot.Initialize(viewId, (string)entity.Parameters["name"] ?? "Recorded scalars", (string)entity.Parameters["units"] ?? "", theme, start, end, (lo, hi) => RequestPlotWindow(viewId,lo,hi));
                    plotPanels.Add(entity.view_id,plot);
                }
                plot.SetTemporal((string)entity.Parameters["time_type"] != "sequence");
                plot.SetWindow(start,end);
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
            try { await Session.SendAsync(new { type="plot_window_request",view_id=viewId,start,end,pixels=640 },lifetime.Token); }
            catch (OperationCanceledException) { }
            catch (Exception error) { Status=error.Message; }
        }
        public void FocusEntity(PresentationKey key)
        {
            var entity = Session?.Scene.Representations.FirstOrDefault(e => e.Key.Equals(key));
            if (entity == null) return;
            var first=true; var bounds=new Bounds();
            void Include(Vector3 value) { if(first){bounds=new Bounds(value,Vector3.zero);first=false;}else bounds.Encapsulate(value); }
            foreach(var rep in Session.Scene.Representations.Where(e=>e.entity_idx==entity.entity_idx))
            {
                if(rep.Parameters["image_plane"] is JArray plane) foreach(var corner in plane.OfType<JArray>()) Include(new Vector3(corner[0].Value<float>(),corner[1].Value<float>(),corner[2].Value<float>()));
                if(rep.Parameters["bounds_min"] is JArray min && rep.Parameters["bounds_max"] is JArray max) {Include(new Vector3(min[0].Value<float>(),min[1].Value<float>(),min[2].Value<float>()));Include(new Vector3(max[0].Value<float>(),max[1].Value<float>(),max[2].Value<float>()));}
                foreach(var id in rep.blob_ids)
                {
                    var bytes=Session.Blobs.Get(id);if(bytes==null)continue;
                    var header=BinaryHeader.Read(bytes);float[] lo=null,hi=null;
                    if(header.FourCC=="PNTS"){var tile=new PointTile(bytes);lo=tile.Min;hi=tile.Max;}
                    else if(header.FourCC=="LINE"){var tile=new LineTile(bytes);lo=tile.Min;hi=tile.Max;}
                    else if(header.FourCC=="MESH"){var tile=new MeshTile(bytes);lo=tile.Min;hi=tile.Max;}
                    else if(header.FourCC=="INST" && instances.TryBounds(id,out var a,out var b)){Include(a);Include(b);}
                    if(lo!=null){Include(new Vector3(lo[0],lo[1],lo[2]));Include(new Vector3(hi[0],hi[1],hi[2]));}
                }
            }
            if(first)return;
            points.recordingCenter=bounds.center;
            var extent=Mathf.Max(bounds.size.x,Mathf.Max(bounds.size.y,bounds.size.z));
            if(extent>.001f)motion.SetInitialScale(Mathf.Min(1,.6f/extent));
            sceneHalfHeight=Mathf.Abs(points.wireToUnity.MultiplyVector(bounds.size).y)*.5f;
            Show();
        }
        void OnGUI()
        {
            GUILayout.BeginArea(new Rect(20, 20, 520, 240), GUI.skin.box);
            GUILayout.Label("Rerun XR · local replay");
            if (!Ready)
            {
                GUILayout.Label("Server WebSocket URL"); endpoint = GUILayout.TextField(endpoint);
                GUILayout.Label("Session token"); token = GUILayout.PasswordField(token, '*');
                if (GUILayout.Button("Connect")) Connect();
                if (Session != null && Session.Recordings.Count > 1)
                    foreach (var recording in Session.Recordings)
                        if (GUILayout.Button("Open " + (string)recording["name"])) SelectRecording((string)recording["store_id"]);
            }
            GUILayout.Label(Status);
            GUILayout.BeginHorizontal(); if (GUILayout.Button("Previous")) Scrub(-1); if (GUILayout.Button("Next")) Scrub(1);
            if (GUILayout.Button(motion.requested ? "Hide workspace" : "Show workspace")) Toggle(); GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }
        public async void SelectRecording(string store)
        {
            if (Session == null || lifetime == null) return;
            try { Ready = fitted = hasFittedGeometry = false; await Session.SendAsync(new { type = "recording_request", store_id = store }, lifetime.Token); }
            catch (Exception error) { Status = error.Message; }
        }
        void BuildPanel()
        {
            var anchor = new GameObject("Timeline anchor"); panelMotion = anchor.AddComponent<MotionSystem>(); panelMotion.theme = theme;
            var forward = Vector3.ProjectOnPlane(view.transform.forward, Vector3.up).normalized;
            if (forward.sqrMagnitude < .1f) forward = Vector3.forward;
            panelMotion.Place(view.transform.position + forward * 1.15f - Vector3.up * .6f, Quaternion.LookRotation(forward).eulerAngles.y);
            panelMotion.requested = true;
            var root = new GameObject("Replay controls", typeof(Canvas), typeof(CanvasGroup)); root.transform.SetParent(anchor.transform, false);
            root.transform.localScale = Vector3.one * .001f * theme.xrScale;
            var canvas = root.GetComponent<Canvas>(); canvas.renderMode = RenderMode.WorldSpace;
            panelCanvas = canvas;
            panel = root.GetComponent<CanvasGroup>();
            Timeline = root.AddComponent<TimelinePanel>(); Timeline.Initialize(this, panel);
            var workspaceRoot = new GameObject("Workspace browser"); workspaceRoot.transform.SetParent(anchor.transform, false);
            WorkspacePanels = workspaceRoot.AddComponent<ReplayWorkspacePanels>(); WorkspacePanels.Initialize(theme); WorkspacePanels.SetAnchor(motion.transform);
            WorkspacePanels.VisibilityChanged += () => { dirty = true; if (Ready) SetSubscription(motion.requested); };
            WorkspacePanels.FocusRequested += FocusEntity;
            var pointer = gameObject.AddComponent<TimelinePointerInput>(); pointer.presenter = this;
        }
        void OnDestroy() { lifetime?.Cancel(); Session?.Dispose(); lifetime?.Dispose(); if (panelMotion != null) Destroy(panelMotion.gameObject); }
    }
}
