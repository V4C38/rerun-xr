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
        public MotionSystem motion;
        public RerunTheme theme;
        public string endpoint = "ws://127.0.0.1:8787/ws", token = "";
        public string Status { get; private set; } = "Connect to a local RerunXRServer";
        public bool Ready { get; private set; }
        public RerunXRSession Session { get; private set; }
        CancellationTokenSource lifetime;
        Text statusText;
        CanvasGroup panel;
        bool dirty, fitted;
        float lastScrub;
        long start, end;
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
            BuildPanel();
            if (!string.IsNullOrWhiteSpace(token)) Connect();
        }
        public async void Connect()
        {
            lifetime?.Cancel(); Session?.Dispose(); lifetime?.Dispose();
            lifetime = new CancellationTokenSource(); var cancellation = lifetime.Token;
            var session = new RerunXRSession(); Session = session; Ready = fitted = false;
            try
            {
                Status = "Connecting…";
                var uri = new Uri(endpoint);
                await session.ConnectAsync(uri, token, cancellation);
                PlayerPrefs.SetString("rerunxr.endpoint", endpoint);
                while (!cancellation.IsCancellationRequested)
                {
                    var type = await session.ReceiveAsync(cancellation);
                    if (type == "blueprint")
                    {
                        var coordinates = (string)session.Blueprint["views"]?[0]?["view_coordinates"];
                        points.wireToUnity = Axes(coordinates);
                    }
                    if (type == "recording")
                    {
                        var selected = session.Recording["timelines"]?.FirstOrDefault(t => (string)t["name"] == "frame") ?? session.Recording["timelines"]?.First;
                        if (selected == null) throw new InvalidOperationException("Recording has no timeline");
                        start = (long)selected["range"][0]; end = (long)selected["range"][1];
                    }
                    if (type == "scene" || type == "PNTS") dirty = true;
                    if (type == "scene" && !Ready)
                    {
                        Ready = true; Show();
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
            if (Session != null && Ready && dirty)
            {
                var ids = Session.Scene.Entities.Values.Where(e => e.kind == "points").SelectMany(e => e.blob_ids).Distinct().ToArray();
                try
                {
                    dirty = !points.Apply(ids, Session.Blobs, motion.manipulating ? 256 * 1024 : 2 * 1024 * 1024);
                    if (!fitted && ids.Length > 0 && ids.All(id => Session.Blobs.Get(id) != null))
                    {
                        var bounds = new Bounds(); var first = true;
                        foreach (var id in ids)
                        {
                            var tile = new PointTile(Session.Blobs.Get(id));
                            var lo = new Vector3(tile.Min[0], tile.Min[1], tile.Min[2]); var hi = new Vector3(tile.Max[0], tile.Max[1], tile.Max[2]);
                            if (first) { bounds = new Bounds(lo, Vector3.zero); first = false; }
                            bounds.Encapsulate(lo); bounds.Encapsulate(hi);
                        }
                        points.recordingCenter = bounds.center;
                        motion.targetScale = Mathf.Min(1, .6f / Mathf.Max(.01f, Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z)))); fitted = true;
                    }
                    var reductions = Session.Scene.Entities.Values.Where(e => e.Reduced).Select(e =>
                        $"#{e.entity_idx}: {e.rate.delivered_hz:0.#}/{e.rate.source_hz:0.#} Hz · {e.density.delivered}/{e.density.source} points");
                    Status = $"{Session.Scene.Entities.Count} entities · {Session.Timeline.Current.timeline}: {Session.Timeline.Current.t}\n" +
                        string.Join("\n", reductions) + (dirty ? "\nLoading visible tiles…" : "");
                }
                catch (Exception error) { Status = error.Message; dirty = false; }
            }
            if (statusText != null) statusText.text = "RERUN XR   /   LOCAL REPLAY\n" + Status;
            if (panel != null) panel.alpha = Ready ? motion.Opacity : 1;
        }
        public void Show()
        {
            var forward = Vector3.ProjectOnPlane(view.transform.forward, Vector3.up).normalized;
            if (forward.sqrMagnitude < .1f) forward = Vector3.forward;
            motion.Place(view.transform.position + forward * .9f - Vector3.up * .45f, Quaternion.LookRotation(forward).eulerAngles.y);
            motion.requested = true;
        }
        public void Toggle() { if (!motion.requested) Show(); else motion.requested = false; }
        public async void Scrub(int direction)
        {
            if (!Ready || Session == null || Time.unscaledTime - lastScrub < .1f) return;
            lastScrub = Time.unscaledTime;
            var step = Math.Max(1, (long)(((decimal)end - start) / 20));
            var target = (long)Math.Max(start, Math.Min(end, (decimal)Session.Timeline.Current.t + direction * (decimal)step));
            try { await Session.SendAsync(new { type = "time_request", t = target, mode = "paused" }, lifetime.Token); }
            catch (Exception error) { Status = error.Message; }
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
            }
            GUILayout.Label(Status);
            GUILayout.BeginHorizontal(); if (GUILayout.Button("Previous")) Scrub(-1); if (GUILayout.Button("Next")) Scrub(1);
            if (GUILayout.Button(motion.requested ? "Hide workspace" : "Show workspace")) Toggle(); GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }
        void BuildPanel()
        {
            var root = new GameObject("Replay controls", typeof(Canvas), typeof(CanvasGroup)); root.transform.SetParent(view.transform, false);
            root.transform.localPosition = new Vector3(0, -.3f, 1.15f); root.transform.localScale = Vector3.one * .001f * theme.xrScale;
            var canvas = root.GetComponent<Canvas>(); canvas.renderMode = RenderMode.WorldSpace;
            root.GetComponent<RectTransform>().sizeDelta = new Vector2(580, 160); panel = root.GetComponent<CanvasGroup>();
            var background = new GameObject("Surface", typeof(RectTransform), typeof(Image)); background.transform.SetParent(root.transform, false);
            var rect = background.GetComponent<RectTransform>(); rect.sizeDelta = new Vector2(580, 160); background.GetComponent<Image>().color = theme.panel;
            var label = new GameObject("Status", typeof(RectTransform), typeof(Text)); label.transform.SetParent(root.transform, false);
            statusText = label.GetComponent<Text>(); statusText.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); statusText.fontSize = 14;
            statusText.color = theme.text; label.GetComponent<RectTransform>().sizeDelta = new Vector2(540, 140);
        }
        void OnDestroy() { lifetime?.Cancel(); Session?.Dispose(); lifetime?.Dispose(); }
    }
}
