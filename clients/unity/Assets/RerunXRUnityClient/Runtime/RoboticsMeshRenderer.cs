using System.Collections.Generic;
using UnityEngine;
using RerunXR.Client;
using System.Linq;
using UnityEngine.Rendering;

namespace RerunXR.Presentation
{
    public sealed class RoboticsMeshRenderer : MonoBehaviour
    {
        public Material material;
        public PointRenderer points;
        public MotionSystem motion;
        public readonly List<ulong> Visible = new List<ulong>();
        ImagePanelRenderer images;
        public void SetScene(IEnumerable<SceneEntity> values, ImagePanelRenderer imageRenderer)
        {
            Visible.Clear(); Visible.AddRange(values.Where(e => e.kind == "mesh").SelectMany(e => e.blob_ids).Distinct());
            images = imageRenderer;
        }
        void Awake() { material = Instantiate(material); material.enableInstancing = true; }
        void LateUpdate()
        {
            if (motion.Visibility == WorkspaceVisibility.Hidden) return;
            material.SetMatrix("_Scene", transform.localToWorldMatrix * points.wireToUnity * Matrix4x4.Translate(-points.recordingCenter));
            material.SetFloat("_Opacity", motion.Opacity);
            foreach (var id in Visible)
            {
                var resource = points.Residency.Mesh(id); if (resource == null) continue;
                var tile = resource.Tile;
                var texture = tile.TextureBlobId == 0 ? null : images?.Get(tile.TextureBlobId)?.Texture;
                if (tile.TextureBlobId != 0 && texture == null) continue;
                resource.Properties.SetInt("_MeshFlags", (int)tile.OptionalFlags);
                resource.Properties.SetInt("_MeshUvOffset", tile.TexcoordsOffset);
                resource.Properties.SetInt("_MeshFaceMode", tile.FaceMode);
                var factor = tile.AlbedoFactor;
                resource.Properties.SetColor("_MeshFactor", new Color(factor[0]/255f,factor[1]/255f,factor[2]/255f,factor[3]/255f).linear);
                resource.Properties.SetTexture("_MeshTexture", texture == null ? Texture2D.whiteTexture : (Texture)texture);
                var parameters = new RenderParams(material) { matProps = resource.Properties, worldBounds = new Bounds(motion.targetPosition, Vector3.one * 10000), shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false };
                Graphics.RenderPrimitives(parameters, MeshTopology.Triangles, resource.Tile.Indices);
            }
        }
        void OnDestroy() { Destroy(material); }
    }
}
