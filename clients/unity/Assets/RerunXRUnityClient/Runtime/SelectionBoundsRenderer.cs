using UnityEngine;
using UnityEngine.Rendering;

namespace RerunXR.Presentation
{
    /// <summary>Linked source selection, independent of general scene picking.</summary>
    public sealed class SelectionBoundsRenderer : MonoBehaviour
    {
        public Material material;
        WorkspacePresenter owner;
        readonly LineRenderer[] edges = new LineRenderer[12];
        static readonly int[] pairs = {0,1,0,2,0,4,1,3,1,5,2,3,2,6,3,7,4,5,4,6,5,7,6,7};
        readonly Vector3[] corners = new Vector3[8];
        Bounds bounds;
        bool available;
        Material ownedMaterial;MaterialPropertyBlock properties;
        public bool Visible => edges[0] != null && edges[0].enabled;
        public int EdgeCount => edges.Length;
        public void Initialize(WorkspacePresenter presenter)
        {
            owner = presenter;
            ownedMaterial = new Material(Resources.Load<Shader>("WorkspaceDataStroke"));
            properties=new MaterialPropertyBlock();
            for (var i = 0; i < edges.Length; i++)
            {
                var edge = new GameObject("Linked selection edge").AddComponent<LineRenderer>();
                edge.transform.SetParent(transform, false); edge.sharedMaterial = ownedMaterial;
                edge.useWorldSpace = true; edge.positionCount = 2; edge.enabled = false;
                edge.shadowCastingMode = ShadowCastingMode.Off; edge.receiveShadows = false;
                edges[i] = edge;
            }
        }
        public void SetBounds(Bounds value, bool visible) { bounds = value; available = visible; }
        public void Clear() { available = false; }
        void LateUpdate(){if(owner?.points?.SpatialViews==null)RenderPass();}
        public void RenderPass()
        {
            if (owner == null) return;
            var visible = available && owner.motion.ContentReady && owner.motion.Visibility != WorkspaceVisibility.Hidden;
            var min = bounds.min; var max = bounds.max;
            for (var i = 0; i < corners.Length; i++)
            {
                var source = new Vector3((i & 1) == 0 ? min.x : max.x, (i & 2) == 0 ? min.y : max.y, (i & 4) == 0 ? min.z : max.z);
                corners[i] = owner.points.SceneMatrixFor(owner.points.SpatialViews?.HeroView??0).MultiplyPoint3x4(source);
            }
            var color = owner.theme.selection; color.a *= owner.motion.Opacity;
            owner.points.BindCircleClip(properties);
            for (var i = 0; i < edges.Length; i++)
            {
                var edge = edges[i]; edge.enabled = visible;
                if (!visible) continue;
                edge.startColor = edge.endColor = color;edge.SetPropertyBlock(properties);
                edge.startWidth = edge.endWidth = owner.theme.selectionWorldWidth;
                edge.SetPosition(0, corners[pairs[2 * i]]); edge.SetPosition(1, corners[pairs[2 * i + 1]]);
            }
        }
        void OnDestroy() { if (ownedMaterial != null) Destroy(ownedMaterial); }
    }
}
