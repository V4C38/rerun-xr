using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        readonly Dictionary<string, AssistantRegionRenderer> assistantRegions = new Dictionary<string, AssistantRegionRenderer>();
        public bool ShowAssistantRegion(string regionRef, uint volumeEntity, IReadOnlyList<Vector3> sourceVertices,
            IReadOnlyList<int> triangles, Color color, out string viewId, string label = null)
        {
            viewId = null;
            if (!Ready || view == null || volumes == null || assistantRegions.Count >= 6 ||
                string.IsNullOrWhiteSpace(regionRef) || sourceVertices == null || triangles == null ||
                sourceVertices.Count < 3 || sourceVertices.Count > 10000 || triangles.Count < 3 ||
                triangles.Count > 30000 || triangles.Count % 3 != 0) return false;
            var volume = volumes.Visible.FirstOrDefault(v => v.Entity.entity_idx == volumeEntity);
            if (volume == null || !WorkspacePanels.SourceVisible(volumeEntity)) return false;
            foreach (var p in sourceVertices)
                if (!FiniteRegion(p.x) || !FiniteRegion(p.y) || !FiniteRegion(p.z)) return false;
            foreach (int index in triangles) if (index < 0 || index >= sourceVertices.Count) return false;
            var shader = Resources.Load<Shader>("TutorialLine"); if (shader == null) return false;
            var node = new GameObject("Inferred anatomy surface"); node.transform.SetParent(transform, false);
            var renderer = node.AddComponent<AssistantRegionRenderer>();
            renderer.Initialize(this, regionRef, volumeEntity, volume.Entity.view_id, sourceVertices, triangles, color, shader);
            var annotation = node.AddComponent<FeatureAnnotation>();
            annotation.Initialize(view, theme, BoundedCaption(label, regionRef), UiLocalization.Text("Estimated region · simplified shape"),
                () => renderer.WorldBounds.center, .035f,
                () => AssistantLabelOrigin(annotation, renderer.WorldBounds.center, new Vector2(310,142)) - renderer.WorldBounds.center);
            annotation.VisibilityConstraint=()=>TryAssistantRegionMatrix(volumeEntity,volume.Entity.view_id,out _);
            annotation.SetAccent(color); annotation.Show(); renderer.Annotation = annotation;
            viewId = "assistant-region-" + node.GetInstanceID().ToString(CultureInfo.InvariantCulture);
            assistantRegions.Add(viewId, renderer); return true;
        }
        public bool AssistantContentVisible=>motion!=null&&motion.ContentReady&&motion.Visibility!=WorkspaceVisibility.Hidden&&motion.Opacity>.001f;
        internal float AssistantContentOpacity=>motion!=null?Mathf.Clamp01(motion.Opacity):0;
        static bool FiniteRegion(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        internal bool TryAssistantRegionMatrix(uint entity, uint viewId, out Matrix4x4 matrix)
        {
            matrix = Matrix4x4.identity;
            if (!Ready || !AssistantContentVisible || volumes == null || points == null || WorkspacePanels == null ||
                !WorkspacePanels.SourceVisible(entity) || !WorkspacePanels.VisibleViews.Contains(viewId) ||
                !volumes.Visible.Any(v => v.Entity.entity_idx == entity && v.Entity.view_id == viewId)) return false;
            matrix = points.SceneMatrixFor(viewId); return true;
        }
        public bool AssistantRegionPresented(string viewId) => viewId != null && assistantRegions.TryGetValue(viewId, out var region) &&
            region != null && region.gameObject.activeInHierarchy && AssistantBoundsInView(region.WorldBounds) && region.CameraPresented && region.Annotation != null && region.Annotation.IsPresented;
        public bool TryAssistantRegionBounds(string viewId, out Bounds bounds)
        {
            bounds = default;
            if (viewId == null || !assistantRegions.TryGetValue(viewId, out var region) || region == null) return false;
            bounds = region.WorldBounds; return true;
        }
        public IReadOnlyList<string> AssistantRegionsAlongRay(Ray ray)
        {
            var hits = new List<KeyValuePair<float,string>>(6);
            foreach (var region in assistantRegions.Values)
                if (region != null && region.gameObject.activeInHierarchy && region.TryRaycast(ray, out var distance))
                    hits.Add(new KeyValuePair<float,string>(distance, region.RegionRef));
            return hits.OrderBy(hit => hit.Key).Select(hit => hit.Value).Distinct().ToArray();
        }
        public bool RemoveAssistantRegion(string expectedViewId)
        {
            if (expectedViewId == null || !assistantRegions.TryGetValue(expectedViewId,out var region)) return false;
            assistantRegions.Remove(expectedViewId);
            if (region != null) { region.gameObject.SetActive(false); Destroy(region.gameObject); }
            return true;
        }
        public void ClearAssistantRegions()
        {
            foreach (var region in assistantRegions.Values)
                if (region != null) { region.gameObject.SetActive(false); Destroy(region.gameObject); }
            assistantRegions.Clear();
        }
    }

    /// <summary>Draws a bounded mask-derived surface using the recording's current complete scene matrix.</summary>
    public sealed class AssistantRegionRenderer : MonoBehaviour
    {
        WorkspacePresenter owner; uint entity, viewId; Mesh mesh; Material material;
        Vector3[] vertices; int[] triangles; AssistantCameraReceipt cameraReceipt; Camera lastDrawCamera; Color baseColor;
        public bool CameraPresented=>cameraReceipt!=null&&cameraReceipt.Presented;
        public string RegionRef { get; private set; }
        public FeatureAnnotation Annotation { get; internal set; }
        public int LastDrawFrame { get; private set; } = -100;
        public Bounds WorldBounds { get; private set; }
        public void Initialize(WorkspacePresenter presenter, string regionRef, uint source, uint view, IReadOnlyList<Vector3> sourceVertices,
            IReadOnlyList<int> sourceTriangles, Color color, Shader shader)
        {
            owner = presenter; entity = source; viewId = view; RegionRef = regionRef;
            vertices = sourceVertices.ToArray(); triangles = sourceTriangles.ToArray();
            mesh = new Mesh { name = UiLocalization.Text("Source-bound inferred anatomy") };
            mesh.vertices = vertices; mesh.triangles = triangles;
            mesh.colors = Enumerable.Repeat(Color.white, vertices.Length).ToArray(); mesh.RecalculateBounds();
            material = new Material(shader) { renderQueue = 3010 }; color.a = .32f; material.SetColor("_Color", color); baseColor=color;
            UpdateBounds();
            cameraReceipt=gameObject.AddComponent<AssistantCameraReceipt>();
            cameraReceipt.Initialize(owner.view,()=>isActiveAndEnabled&&owner.TryAssistantRegionMatrix(entity,viewId,out _)&&owner.AssistantBoundsInView(WorldBounds),()=>lastDrawCamera==owner.view?LastDrawFrame:-100);
        }
        bool UpdateBounds()
        {
            if (owner == null || !owner.TryAssistantRegionMatrix(entity, viewId, out var matrix)) return false;
            var local = mesh.bounds; bool first = true;
            for (int i=0;i<8;i++)
            {
                var p = matrix.MultiplyPoint3x4(new Vector3((i&1)==0?local.min.x:local.max.x,
                    (i&2)==0?local.min.y:local.max.y,(i&4)==0?local.min.z:local.max.z));
                if (first) { WorldBounds = new Bounds(p, Vector3.zero); first = false; }
                else { var bounds = WorldBounds; bounds.Encapsulate(p); WorldBounds = bounds; }
            }
            return true;
        }
        public bool TryRaycast(Ray worldRay, out float distance)
        {
            distance = float.PositiveInfinity;
            if (!UpdateBounds() || !WorldBounds.IntersectRay(worldRay) ||
                !owner.TryAssistantRegionMatrix(entity, viewId, out var matrix)) return false;
            var inverse = matrix.inverse;
            var origin = inverse.MultiplyPoint3x4(worldRay.origin);
            var direction = inverse.MultiplyVector(worldRay.direction);
            for (int i=0;i<triangles.Length;i+=3)
            {
                var a=vertices[triangles[i]]; var edge1=vertices[triangles[i+1]]-a; var edge2=vertices[triangles[i+2]]-a;
                var cross=Vector3.Cross(direction,edge2); float determinant=Vector3.Dot(edge1,cross);
                if (Mathf.Abs(determinant)<1e-8f) continue;
                float factor=1/determinant; var delta=origin-a;
                float u=Vector3.Dot(delta,cross)*factor; if(u<0||u>1)continue;
                var q=Vector3.Cross(delta,edge1); float v=Vector3.Dot(direction,q)*factor;
                if(v<0||u+v>1)continue;
                float t=Vector3.Dot(edge2,q)*factor; if(t<0)continue;
                float hit=Vector3.Distance(worldRay.origin,matrix.MultiplyPoint3x4(origin+direction*t));
                if(hit<distance)distance=hit;
            }
            return !float.IsInfinity(distance);
        }
        void LateUpdate()=>RenderPass();
        public void RenderPass(Camera cameraOverride=null)
        {
            if (!isActiveAndEnabled || !UpdateBounds() || !owner.TryAssistantRegionMatrix(entity, viewId, out var matrix)) return;
            lastDrawCamera=cameraOverride!=null?cameraOverride:owner.view;
            var faded=baseColor;faded.a*=owner.AssistantContentOpacity;material.SetColor("_Color",faded);
            Graphics.DrawMesh(mesh, matrix, material, gameObject.layer, lastDrawCamera, 0, null,
                UnityEngine.Rendering.ShadowCastingMode.Off, false);
            LastDrawFrame = Time.frameCount;
        }
        void OnDestroy() { if (mesh != null) Destroy(mesh); if (material != null) Destroy(material); }
    }
}
