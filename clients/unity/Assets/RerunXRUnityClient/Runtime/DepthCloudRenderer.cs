using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR;

namespace RerunXR.Presentation
{
    // Reserve a shared point budget before the point LOD pass runs.
    [DefaultExecutionOrder(-50)]
    public sealed class DepthCloudRenderer : MonoBehaviour
    {
        public Material material;
        public PointRenderer points;
        public MotionSystem motion;
        public sealed class Cloud
        {
            public PresentationKey Entity;
            public SceneEntity Source;
            public ulong Blob;
            public DepthProjection Projection;
            public Texture ColorTexture;
            public MaterialPropertyBlock Properties = new MaterialPropertyBlock();
        }
        public readonly List<Cloud> Visible = new List<Cloud>();
        public long Revision { get; private set; } = -1;
        public int DrawnPixels { get; private set; }
        Texture2D unbound;
        void Awake()
        {
            material = Instantiate(material); material.enableInstancing = true;
            unbound = new Texture2D(1, 1, TextureFormat.RGBA32, false, false) { name = "Unbound depth color", filterMode = FilterMode.Point };
            unbound.SetPixel(0, 0, Color.black); unbound.Apply(false, true);
        }
        public void ResetScene() { Revision = -1; Visible.Clear(); points.ReservedDepthPoints = 0; }
        public static Matrix4x4 Matrix(float[] affine)
        {
            var result = Matrix4x4.identity;
            for (var col = 0; col < 4; col++) for (var row = 0; row < 3; row++) result[row,col] = affine[col * 3 + row];
            return result;
        }
        public void SetScene(IEnumerable<SceneEntity> entities, long revision)
        {
            Visible.Clear();
            foreach (var entity in entities)
            {
                if (entity.blob_ids.Length != 1) throw new InvalidOperationException("Depth entity needs one DPTH blob");
                var p = DepthProjection.Read(entity.Parameters);
                var cloud = new Cloud { Source = entity, Entity = entity.Key, Blob = entity.blob_ids[0], Projection = p };
                cloud.Properties.SetMatrix("_CameraToRoot", Matrix(p.root_from_rdf));
                cloud.Properties.SetVector("_Intrinsics", new Vector4(p.intrinsics[0], p.intrinsics[1], p.intrinsics[2], p.intrinsics[3]));
                cloud.Properties.SetVector("_DepthRange", new Vector4(p.depth_range[0], p.depth_range[1], 0, 0));
                cloud.Properties.SetFloat("_Fill", p.point_fill_ratio); cloud.Properties.SetInt("_Colormap", p.colormap);
                var origin = p.sample_origin != null && p.sample_origin.Length == 2 ? p.sample_origin : new[] { 0, 0 };
                var source = p.source_resolution != null && p.source_resolution.Length == 2 ? p.source_resolution : new[] { 0, 0 };
                cloud.Properties.SetVector("_Sample", new Vector4(origin[0], origin[1], p.sample_stride, 0));
                cloud.Properties.SetVector("_SourceSize", new Vector4(source[0], source[1], 0, 0));
                Visible.Add(cloud);
            }
            points.Residency.KeepDepthDraws(Visible.Select(c => c.Entity));             Revision = revision;
        }
        public void ApplyColor(IReadOnlyDictionary<PresentationKey, SceneEntity> entities, ImagePanelRenderer images)
            => ApplyColor(entities.Values, images);
        public void ApplyColor(IEnumerable<SceneEntity> entities, ImagePanelRenderer images)
        {
            foreach (var cloud in Visible)
            {
                cloud.ColorTexture = null;
                var link = cloud.Source.Parameters["color_entity_idx"];
                if (link == null || link.Type == JTokenType.Null) continue;
                var image = entities.FirstOrDefault(e => e.kind == "image" && e.view_id == cloud.Entity.ViewId && e.entity_idx == link.Value<uint>());
                if (image == null || image.blob_ids.Length != 1) continue;
                cloud.ColorTexture = images.Get(image.blob_ids[0])?.Texture;
            }
        }
        void LateUpdate()
        {
            DrawnPixels = points.ReservedDepthPoints = 0;
            if (motion.Visibility == WorkspaceVisibility.Hidden) return;
            var active = Visible.Where(c => points.Residency.Depth(c.Blob) != null).ToArray();
            if (active.Length == 0) return;
            var total = active.Sum(c => points.Residency.Depth(c.Blob).Tile.Pixels);
            var depthLimit = points.Residency.Count > 0 ? points.maxVisiblePoints / 2 : points.maxVisiblePoints;
            var budget = Math.Min(total, Math.Max(0, depthLimit));
            if (budget < active.Length) throw new InvalidOperationException("Visible point budget cannot preserve depth entities");
            var quotas = active.Select(c => total == active.Length ? 1 : 1 + (int)((long)(points.Residency.Depth(c.Blob).Tile.Pixels - 1) * (budget - active.Length) / (total - active.Length))).ToArray();
            var spare = budget - quotas.Sum();
            for (var i = 0; spare > 0 && i < active.Length; i++) if (quotas[i] < points.Residency.Depth(active[i].Blob).Tile.Pixels) { quotas[i]++; spare--; }
            material.SetMatrix("_Scene", transform.localToWorldMatrix * points.wireToUnity * Matrix4x4.Translate(-points.recordingCenter));
            material.SetFloat("_Opacity", motion.Opacity);
            for (var i = 0; i < active.Length; i++)
            {
                var cloud = active[i]; var resource = points.Residency.Depth(cloud.Blob); var quota = quotas[i];
                cloud.Properties.SetBuffer("_Depth", resource.Buffer); cloud.Properties.SetInt("_Samples", quota);
                var registered = cloud.ColorTexture != null && cloud.Projection.sample_stride >= 1 && cloud.Projection.source_resolution != null && cloud.Projection.source_resolution.Length == 2 && cloud.Projection.source_resolution[0] > 0;
                cloud.Properties.SetFloat("_Registered", registered ? 1 : 0);
                cloud.Properties.SetTexture("_Color", registered ? cloud.ColorTexture : unbound);
                var args = points.Residency.DepthDraw(cloud.Entity);
                var eyeInstances = points.view.stereoEnabled && XRSettings.stereoRenderingMode == XRSettings.StereoRenderingMode.SinglePassInstanced ? 2u : 1u;
                args.SetData(new uint[] { (uint)quota * 6, eyeInstances, 0, 0 });
                var parameters = new RenderParams(material) { matProps = cloud.Properties, worldBounds = new Bounds(motion.targetPosition, Vector3.one * 10000), shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false };
                Graphics.RenderPrimitivesIndirect(parameters, MeshTopology.Triangles, args);
                DrawnPixels += quota;
            }
            points.ReservedDepthPoints = DrawnPixels;
        }
        void OnDestroy() { Destroy(material); if (unbound != null) Destroy(unbound); }
    }
}
