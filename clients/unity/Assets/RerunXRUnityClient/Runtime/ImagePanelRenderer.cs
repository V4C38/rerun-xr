using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace RerunXR.Presentation
{
    /// <summary>Bounded texture LRU. Row uploads stay hidden until the complete image is resident.</summary>
    public sealed class ImagePanelRenderer : MonoBehaviour
    {
        public MotionSystem motion;
        public RerunTheme theme;
        public PointRenderer points;
        public Material material;
        public sealed class Resource
        {
            public ImageTile Tile;
            public byte[] Decoded;
            public RenderTexture Texture;
            public int Rows;
            public bool Complete => Rows == Tile.Height;
        }
        sealed class Panel
        {
            public GameObject Root;
            public Canvas Canvas;
            public CanvasGroup Group;
            public RawImage Image;
            public Text Caption;
            public SceneEntity Entity;
            public GameObject Plane;
            public Mesh PlaneMesh;
            public MeshRenderer PlaneRenderer;
            public Texture PlaneTexture;
        }
        readonly Dictionary<ulong, Resource> resources = new Dictionary<ulong, Resource>();
        readonly LinkedList<ulong> lru = new LinkedList<ulong>();
        readonly Dictionary<uint, Panel> panels = new Dictionary<uint, Panel>();
        Texture2D staging;
        Material ownedMaterial;
        long pixels;
        public long Revision { get; private set; } = -1;
        public int VisibleCount => panels.Count;
        public int LastUploadBytes { get; private set; }
        public long ResidentPixels => pixels;
        public Resource Get(ulong id) => resources.TryGetValue(id, out var r) && r.Complete ? r : null;
        public bool PlaneVisible(SceneEntity entity) => panels.TryGetValue(entity.entity_idx, out var panel) && panel.PlaneRenderer != null && panel.PlaneRenderer.enabled && panel.PlaneTexture != null && panel.Image.texture == panel.PlaneTexture;
        public void HidePanels() { foreach (var panel in panels.Values) panel.Canvas.enabled = false; }
        public void HidePresentation()
        {
            foreach (var panel in panels.Values)
            {
                panel.Canvas.enabled = false;
                if (panel.PlaneRenderer != null) panel.PlaneRenderer.enabled = false;
            }
        }
        public void ResetScene()
        {
            foreach (var panel in panels.Values) { Destroy(panel.Root); if (panel.Plane != null) Destroy(panel.Plane); }
            panels.Clear(); Revision = -1;
        }
        public void SetScene(IEnumerable<SceneEntity> entities, long revision)
        {
            var visible = entities.ToArray(); var keep = new HashSet<uint>(visible.Select(e => e.entity_idx));
            foreach (var key in panels.Keys.Where(k => !keep.Contains(k)).ToArray()) { Destroy(panels[key].Root); if (panels[key].Plane != null) Destroy(panels[key].Plane); panels.Remove(key); }
            foreach (var entity in visible)
            {
                if (entity.blob_ids.Length != 1) throw new InvalidOperationException("Image panel needs exactly one IMG blob");
                if (!panels.TryGetValue(entity.entity_idx, out var panel))
                {
                    var root = new GameObject("Image panel", typeof(Canvas), typeof(CanvasGroup)); root.transform.SetParent(transform, false);
                    root.transform.localScale = Vector3.one * .000625f * theme.xrScale;
                    root.GetComponent<RectTransform>().sizeDelta = new Vector2(640, 480);
                    var canvas = root.GetComponent<Canvas>(); canvas.renderMode = RenderMode.WorldSpace;
                    var surface = new GameObject("Surface", typeof(RectTransform), typeof(Image)); surface.transform.SetParent(root.transform, false);
                    surface.GetComponent<RectTransform>().sizeDelta = new Vector2(640,480); surface.GetComponent<Image>().color = theme.panel; surface.GetComponent<Image>().raycastTarget = false;
                    var image = new GameObject("Pixels", typeof(RectTransform), typeof(RawImage)); image.transform.SetParent(root.transform, false);
                    // Wire rows start at the top; GPU texture row zero is the bottom.
                    var raw = image.GetComponent<RawImage>(); raw.uvRect = new Rect(0,1,1,-1); raw.raycastTarget = false;
                    var title = new GameObject("Caption", typeof(RectTransform), typeof(Text)); title.transform.SetParent(root.transform,false);
                    var caption = title.GetComponent<Text>(); caption.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); caption.fontSize = 16; caption.color = theme.text; caption.alignment = TextAnchor.MiddleLeft; caption.raycastTarget = false;
                    title.GetComponent<RectTransform>().sizeDelta = new Vector2(616,40); title.GetComponent<RectTransform>().anchoredPosition = new Vector2(0,216);
                    panel = new Panel {Root=root, Canvas=canvas, Group=root.GetComponent<CanvasGroup>(), Image=raw, Caption=caption}; panels.Add(entity.entity_idx,panel);
                }
                panel.Entity = entity; panel.Canvas.enabled = false;
                panel.Caption.text = (string)entity.Parameters["entity_path"] + $"  ·  {entity.rate.delivered_hz:0.#}/{entity.rate.source_hz:0.#} Hz";
            }
            Revision = revision;
        }
        public bool Apply(IEnumerable<ulong> references, BlobCache cache, int uploadBytes)
        {
            LastUploadBytes = 0;
            var required = new HashSet<ulong>(references);
            foreach (var id in required)
            {
                if (!resources.TryGetValue(id, out var r))
                {
                    var bytes = cache.Get(id); if (bytes == null) continue;
                    var tile = new ImageTile(bytes);
                    while (pixels + tile.Pixels > 16777216)
                    {
                        var victim = lru.First; while (victim != null && required.Contains(victim.Value)) victim = victim.Next;
                        if (victim == null) throw new InvalidOperationException("Visible images exceed GPU texture budget");
                        var old = resources[victim.Value]; pixels -= old.Tile.Pixels; old.Texture.Release(); Destroy(old.Texture); resources.Remove(victim.Value); lru.Remove(victim);
                    }
                    var descriptor = new RenderTextureDescriptor(tile.Width,tile.Height) {graphicsFormat=GraphicsFormat.R8G8B8A8_SRGB,depthBufferBits=0,msaaSamples=1,useMipMap=false};
                    var texture = new RenderTexture(descriptor) {name="Rerun IMG",filterMode=FilterMode.Point,wrapMode=TextureWrapMode.Clamp};
                    if (!texture.Create()) {Destroy(texture); throw new InvalidOperationException("Could not allocate image texture");}
                    r = new Resource {Tile=tile,Texture=texture,Decoded=tile.Format==ImageTile.Rgba8?null:Decode(tile)}; resources.Add(id,r); lru.AddLast(id); pixels += tile.Pixels;
                }
                lru.Remove(id); lru.AddLast(id);
                var rowBytes = r.Tile.Width*4;
                var rows = Math.Min(r.Tile.Height-r.Rows,rowBytes==0?0:uploadBytes/rowBytes);
                if (rows == 0) continue;
                if (staging == null || staging.width != r.Tile.Width || staging.height != rows)
                {
                    if (staging != null) Destroy(staging);
                    staging = new Texture2D(r.Tile.Width,rows,TextureFormat.RGBA32,false,false) {name="IMG row staging"};
                }
                var count = rows*rowBytes;
                if (r.Decoded != null) NativeArray<byte>.Copy(r.Decoded,r.Rows*rowBytes,staging.GetRawTextureData<byte>(),0,count);
                else NativeArray<byte>.Copy(r.Tile.Frame,ImageTile.PixelsOffset+r.Rows*rowBytes,staging.GetRawTextureData<byte>(),0,count);
                staging.Apply(false,false);
                Graphics.CopyTexture(staging,0,0,0,0,r.Tile.Width,rows,r.Texture,0,0,0,r.Rows);
                r.Rows += rows; uploadBytes -= count; LastUploadBytes += count;
            }
            return required.All(id => Get(id) != null);
        }
        static byte[] Decode(ImageTile tile)
        {
            var count = tile.Header.PayloadLength - 8;
            var container = new byte[count];
            Buffer.BlockCopy(tile.Frame, ImageTile.PixelsOffset, container, 0, count);
            var temp = new Texture2D(2, 2, TextureFormat.RGBA32, false, false);
            try
            {
                if (!ImageConversion.LoadImage(temp, container, false)) throw new InvalidOperationException("Encoded image decode failed");
                if (temp.width != tile.Width || temp.height != tile.Height) throw new InvalidOperationException("Decoded image size does not match the IMG header");
                var raw = temp.GetPixels32();
                var decoded = new byte[tile.Pixels * 4];
                for (var y = 0; y < tile.Height; y++)
                {
                    var source = (tile.Height - 1 - y) * tile.Width;
                    for (var x = 0; x < tile.Width; x++)
                    {
                        var pixel = raw[source + x];
                        var at = (y * tile.Width + x) * 4;
                        decoded[at] = pixel.r; decoded[at + 1] = pixel.g; decoded[at + 2] = pixel.b; decoded[at + 3] = pixel.a;
                    }
                }
                return decoded;
            }
            finally { UnityEngine.Object.Destroy(temp); }
        }
        void LateUpdate()
        {
            var ordered = panels.OrderBy(p => p.Key).Select(p => p.Value).ToArray();
            for (var i=0; i<ordered.Length; i++)
            {
                var panel=ordered[i]; var r=Get(panel.Entity.blob_ids[0]);
                panel.Canvas.enabled = r != null && motion.Visibility != WorkspaceVisibility.Hidden;
                panel.Group.alpha = motion.Opacity;
                if (r == null)
                {
                    if (panel.PlaneRenderer != null) { panel.PlaneRenderer.enabled = false; panel.PlaneTexture = null; }
                    continue;
                }
                // Two columns above the geometry; panels retain their own readable world size.
                var columns=Math.Min(2,ordered.Length);
                panel.Root.transform.SetPositionAndRotation(motion.transform.position + motion.transform.rotation * new Vector3((i%2-(columns-1)*.5f)*.66f*theme.xrScale/1.6f,.62f+(i/2)*.50f*theme.xrScale/1.6f,0),motion.transform.rotation);
                var fit=Mathf.Min(616f/r.Tile.Width,404f/r.Tile.Height);
                panel.Image.rectTransform.sizeDelta = new Vector2(r.Tile.Width*fit,r.Tile.Height*fit); panel.Image.rectTransform.anchoredPosition = new Vector2(0,-18);
                panel.Image.texture = r.Texture; panel.Image.color = new Color(1,1,1,(float)panel.Entity.Parameters["opacity"]);
                DrawPlane(panel, r);
            }
        }
        void DrawPlane(Panel panel, Resource resource)
        {
            if (points == null) points = FindFirstObjectByType<PointRenderer>();
            if (material == null)
            {
                var shader = Shader.Find("RerunXR/ImagePlane");
                if (shader == null) throw new InvalidOperationException("RerunXR/ImagePlane shader is missing");
                ownedMaterial = material = new Material(shader) { name = "RerunXR image plane" };
            }
            var corners = panel.Entity.Parameters["image_plane"] as JArray;
            if (corners == null || corners.Count != 4)
            {
                if (panel.PlaneRenderer != null) { panel.PlaneRenderer.enabled = false; panel.PlaneTexture = null; }
                return;
            }
            var visible = resource != null && points != null && motion.Visibility != WorkspaceVisibility.Hidden;
            if (panel.Plane == null)
            {
                panel.Plane = new GameObject("Image plane", typeof(MeshFilter), typeof(MeshRenderer));
                panel.PlaneMesh = new Mesh { name = "Image plane" };
                panel.PlaneMesh.MarkDynamic();
                panel.Plane.GetComponent<MeshFilter>().sharedMesh = panel.PlaneMesh;
                panel.PlaneRenderer = panel.Plane.GetComponent<MeshRenderer>();
                panel.PlaneRenderer.sharedMaterial = material;
                panel.PlaneRenderer.shadowCastingMode = ShadowCastingMode.Off;
                panel.PlaneRenderer.receiveShadows = false;
            }
            panel.PlaneRenderer.enabled = visible;
            panel.PlaneTexture = visible ? resource.Texture : null;
            if (!visible) return;
            panel.Plane.transform.SetParent(points.transform, false);
            panel.Plane.transform.localPosition = Vector3.zero;
            panel.Plane.transform.localRotation = Quaternion.identity;
            panel.Plane.transform.localScale = Vector3.one;
            var local = points.wireToUnity * Matrix4x4.Translate(-points.recordingCenter);
            var vertices = new Vector3[4];
            for (var corner = 0; corner < 4; corner++)
            {
                var xyz = (JArray)corners[corner];
                vertices[corner] = local.MultiplyPoint3x4(new Vector3(xyz[0].Value<float>(), xyz[1].Value<float>(), xyz[2].Value<float>()));
            }
            // Texture row zero is the top image row. UV v=0 sits on pixel (0,0)–(w,0).
            panel.PlaneMesh.Clear();
            panel.PlaneMesh.vertices = vertices;
            panel.PlaneMesh.uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) };
            panel.PlaneMesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            panel.PlaneMesh.RecalculateBounds();
            var block = new MaterialPropertyBlock();
            block.SetTexture("_MainTex", resource.Texture);
            block.SetFloat("_Opacity", (float)panel.Entity.Parameters["opacity"] * motion.Opacity);
            panel.PlaneRenderer.SetPropertyBlock(block);
        }
        void OnDestroy()
        {
            ResetScene(); if (staging != null) Destroy(staging); if (ownedMaterial != null) Destroy(ownedMaterial);
            foreach(var r in resources.Values) {r.Texture.Release(); Destroy(r.Texture);} resources.Clear(); lru.Clear(); pixels=0;
        }
    }
}
