using System;
using System.Collections.Generic;
using RerunXR.Client;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace RerunXR.Presentation
{
    /// <summary>Bounded, recycled source labels. The camera selects nearest anchors in displayed world space.</summary>
    public sealed class LabelPresenter : MonoBehaviour
    {
        public TMP_FontAsset font;
        public RerunTheme theme;
        public PointRenderer points;
        public MotionSystem motion;
        public Camera view;
        public long Revision { get; private set; } = -1;
        public int VisibleCount { get; private set; }
        public int PoolCount => pool.Count;
        public int CandidateCount => candidates.Count;
        public int TruncatedTextCount { get; private set; }
        public int MaximumLabels { get; private set; } = 200;

        struct Candidate
        {
            public PresentationKey Key;
            public WorldLabel Label;
            public float Distance;
        }
        sealed class Item
        {
            public RectTransform Root;
            public CanvasGroup Group;
            public TMP_Text Text;
            public string SourceText;
            public bool Truncated;
            public PresentationKey Key;
            public uint Instance,PoseIndex;
            public Transform[] Layers;
        }
        readonly List<Candidate> candidates = new List<Candidate>(4096);
        readonly List<Candidate> nearest = new List<Candidate>(4096);
        readonly List<Item> pool = new List<Item>(200);
        static readonly Comparison<Candidate> Compare = CompareCandidates;
        bool selectionDirty = true;
        double nextSelection;
        Matrix4x4 previousMatrix;
        Vector3 previousCamera;

        static int CompareCandidates(Candidate left, Candidate right)
        {
            var order = left.Distance.CompareTo(right.Distance);
            if (order != 0) return order;
            order = left.Key.ViewId.CompareTo(right.Key.ViewId);
            if (order != 0) return order;
            order = left.Key.EntityIndex.CompareTo(right.Key.EntityIndex);
            if(order!=0)return order;
            order=left.Label.source_instance.CompareTo(right.Label.source_instance);
            return order!=0?order:left.Label.pose_index.CompareTo(right.Label.pose_index);
        }

        public void SetScene(IEnumerable<SceneEntity> entities, long revision, int maximum)
        {
            if (maximum < 1 || maximum > 200) throw new ArgumentOutOfRangeException(nameof(maximum));
            candidates.Clear();
            foreach (var entity in entities)
                foreach (var label in entity.labels)
                {
                    if (candidates.Count >= 4096) throw new InvalidOperationException("Label candidate limit exceeded");
                    if (label.text.Length == 0 || label.rgba[3] == 0) continue;
                    candidates.Add(new Candidate { Key = entity.Key, Label = label });
                }
            MaximumLabels = maximum; Revision = revision; selectionDirty = true;
            if (candidates.Count == 0) Hide();
        }

        public void InvalidateScene() { Revision=-1;selectionDirty=true; }

        public void ResetScene()
        {
            candidates.Clear(); nearest.Clear(); Revision = -1; selectionDirty = true; Hide();
        }

        public PresentationKey KeyAt(int index) => pool[index].Key;
        public uint InstanceAt(int index) => pool[index].Instance;
        public string TextAt(int index) => pool[index].Text.text;
        public Vector3 AnchorAt(int index) => pool[index].Root.position;
        public TMP_Text GraphicAt(int index) => pool[index].Text;

        void OnEnable() { Application.onBeforeRender += Present; }
        void OnDisable() { Application.onBeforeRender -= Present; Hide(); }
        void LateUpdate() { if(points?.SpatialViews==null)Present(); }

        void Hide()
        {
            foreach (var item in pool) if (item.Root.gameObject.activeSelf) item.Root.gameObject.SetActive(false);
            VisibleCount = TruncatedTextCount = 0;
        }

        [BeforeRenderOrder(300)]
        public void RenderPass(){selectionDirty=true;Present();}
        void Present()
        {
            var view=points?.RenderCamera??this.view;
            if (points == null || motion == null || view == null || !motion.ContentReady ||
                motion.Visibility == WorkspaceVisibility.Hidden || candidates.Count == 0)
            { Hide(); return; }
            if (font == null) throw new InvalidOperationException("Packaged Inter TextMeshPro font is missing");
            var matrix = points.transform.localToWorldMatrix * points.wireToUnity * Matrix4x4.Translate(-points.recordingCenter);
            var cameraPosition = view.transform.position;
            var clip=points.CaptureCircleClip();
            var now = Time.realtimeSinceStartupAsDouble;
            if (selectionDirty || now >= nextSelection || matrix != previousMatrix || (cameraPosition - previousCamera).sqrMagnitude > .0001f)
            {
                nearest.Clear();
                foreach (var source in candidates)
                {
                    if(!points.Allows(source.Key.ViewId))continue;
                    var candidate = source;
                    var anchor = source.Label.anchor;
                    var position = points.SceneMatrixFor(source.Key.ViewId).MultiplyPoint3x4(points.Motion.Label(source.Key,new Vector3(anchor[0], anchor[1], anchor[2])));
                    if(!clip.ContainsWorldPoint(position))continue;
                    candidate.Distance = (position - cameraPosition).sqrMagnitude;
                    nearest.Add(candidate);
                }
                nearest.Sort(Compare);
                previousMatrix = matrix; previousCamera = cameraPosition; selectionDirty = false; nextSelection = now + .1;
            }
            var count = Math.Min(MaximumLabels, nearest.Count);
            while (pool.Count < count) pool.Add(CreateItem());
            TruncatedTextCount = 0;
            for (var index = 0; index < pool.Count; index++)
            {
                var item = pool[index];
                if (index >= count) { item.Root.gameObject.SetActive(false); continue; }
                var candidate = nearest[index]; var label = candidate.Label;
                item.Key = candidate.Key; item.Instance = label.source_instance;item.PoseIndex=label.pose_index;
                if (item.SourceText != label.text)
                {
                    item.SourceText = label.text;
                    var text = label.DisplayText(out var truncated); item.Truncated = truncated;
                    item.Text.text = text;
                    var preferred = item.Text.GetPreferredValues(text, 1024, 176);
                    item.Root.sizeDelta = new Vector2(Mathf.Clamp(preferred.x + 16, 32, 1040), Mathf.Clamp(preferred.y + 8, 40, 184));
                }
                if (item.Truncated) TruncatedTextCount++;
                item.Text.color = new Color32(label.rgba[0], label.rgba[1], label.rgba[2], 255);
                item.Group.alpha = motion.Opacity * label.rgba[3] / 255f;
                var anchor = label.anchor;
                var scene=points.SceneMatrixFor(candidate.Key.ViewId);
                item.Root.position = scene.MultiplyPoint3x4(points.Motion.Label(candidate.Key,new Vector3(anchor[0], anchor[1], anchor[2])));
                if(item.Layers==null)item.Layers=item.Root.GetComponentsInChildren<Transform>(true);foreach(var child in item.Layers)child.gameObject.layer=points.DrawLayer;
                // Source-height text scales with the recording. Ordinary annotation chips retain room-scale legibility.
                var parentScale = Mathf.Max(.000001f, Mathf.Abs(transform.lossyScale.y));
                var sourceScale = Mathf.Max(scene.GetColumn(0).magnitude, Mathf.Max(scene.GetColumn(1).magnitude, scene.GetColumn(2).magnitude));
                var height = label.height_world.HasValue ? label.height_world.Value * sourceScale : .016f;
                item.Root.localScale = Vector3.one * (height / 32 / parentScale);
                var forward = item.Root.position - cameraPosition;
                if (forward.sqrMagnitude > .000001f) item.Root.rotation = UiSurfaceOrientation.Facing(forward, item.Root.rotation);
                item.Root.gameObject.SetActive(true);
            }
            VisibleCount = count;
        }

        Item CreateItem()
        {
            var root = new GameObject("Source label", typeof(RectTransform), typeof(Canvas), typeof(CanvasGroup), typeof(CanvasRenderer), typeof(RoundedPanelGraphic));
            root.layer = gameObject.layer; root.transform.SetParent(transform, false);
            var rect = root.GetComponent<RectTransform>(); rect.pivot = new Vector2(.5f, 0);
            var canvas = root.GetComponent<Canvas>(); canvas.renderMode = RenderMode.WorldSpace; canvas.worldCamera = view;
            var background = root.GetComponent<RoundedPanelGraphic>(); background.Radius = 4;
            background.color = theme != null ? theme.title : (Color)new Color32(23, 23, 23, 255); background.raycastTarget = false;
            var child = new GameObject("Source text", typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI));
            child.layer = root.layer; child.transform.SetParent(root.transform, false);
            var text = child.GetComponent<TextMeshProUGUI>(); text.font = font; text.fontSize = 32;
            text.richText = false; text.raycastTarget = false; text.textWrappingMode = TextWrappingModes.Normal;
            text.overflowMode = TextOverflowModes.Ellipsis; text.alignment = TextAlignmentOptions.Center;
            var content = child.GetComponent<RectTransform>(); content.anchorMin = Vector2.zero; content.anchorMax = Vector2.one;
            content.offsetMin = new Vector2(8, 4); content.offsetMax = new Vector2(-8, -4);
            root.SetActive(false);
            return new Item { Root = rect, Group = root.GetComponent<CanvasGroup>(), Text = text };
        }

        void OnDestroy()
        {
            foreach (var item in pool) if (item.Root != null) Destroy(item.Root.gameObject);
            pool.Clear(); candidates.Clear(); nearest.Clear();
        }
    }
}
