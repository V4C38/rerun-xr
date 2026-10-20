using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace RerunXR.Presentation
{
    public sealed class RoboticsLineRenderer : MonoBehaviour
    {
        public Material material;
        public int RenderLayer;
        public PointRenderer points;
        public MotionSystem motion;
        public readonly List<ulong> Visible = new List<ulong>();
        void Awake() { material = Instantiate(material); material.enableInstancing = true; }
        void LateUpdate()
        {
            if (motion.Visibility == WorkspaceVisibility.Hidden) return;
            material.SetMatrix("_Scene", transform.localToWorldMatrix * points.wireToUnity * Matrix4x4.Translate(-points.recordingCenter));
            material.SetFloat("_Opacity", motion.Opacity);
            foreach (var id in Visible)
            {
                var resource = points.Residency.Line(id); if (resource == null) continue;
                var parameters = new RenderParams(material) { layer = RenderLayer, matProps = resource.Properties, worldBounds = new Bounds(motion.targetPosition, Vector3.one * 10000), shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false };
                Graphics.RenderPrimitives(parameters, MeshTopology.Triangles, resource.Tile.Segments * 6);
            }
        }
        void OnDestroy() { Destroy(material); }
    }
}
