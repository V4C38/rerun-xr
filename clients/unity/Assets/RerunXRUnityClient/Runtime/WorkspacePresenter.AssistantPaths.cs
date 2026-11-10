using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        AssistantPathRenderer assistantWorldPath;
        public bool ShowAssistantWorldPath(IReadOnlyList<Vector3> sourcePoints, IReadOnlyList<bool> breaks,
            string label, out string viewId)
        {
            viewId = null;
            if (!Ready || points == null || sourcePoints == null || breaks == null ||
                sourcePoints.Count < 2 || sourcePoints.Count > 10000 || breaks.Count != sourcePoints.Count) return false;
            foreach (var p in sourcePoints) if (!FiniteRegion(p.x) || !FiniteRegion(p.y) || !FiniteRegion(p.z)) return false;
            uint viewIdNumber = points.SpatialViews?.HeroView ?? 0;
            if (!TryAssistantPathMatrix(viewIdNumber, out _)) return false;
            var shader = Resources.Load<Shader>("AssistantPath"); if (shader == null) return false;
            int segments = 0; for (int i=1;i<breaks.Count;i++) if (!breaks[i] && sourcePoints[i] != sourcePoints[i-1]) segments++;
            if (segments == 0) return false;
            ClearAssistantWorldPaths();
            var node = new GameObject("Original pose trajectory"); node.transform.SetParent(transform, false);
            assistantWorldPath = node.AddComponent<AssistantPathRenderer>();
            assistantWorldPath.Initialize(this, viewIdNumber, sourcePoints, breaks, shader);
            var annotation = node.AddComponent<FeatureAnnotation>();
            annotation.Initialize(view, theme, BoundedCaption(label, UiLocalization.Text("Recorded path")), UiLocalization.Text("Recorded positions · missing data left open"),
                () => assistantWorldPath != null ? assistantWorldPath.EndPoint : Vector3.zero, .025f,
                () => AssistantLabelOrigin(annotation, assistantWorldPath.EndPoint, new Vector2(310,142)) - assistantWorldPath.EndPoint);
            annotation.VisibilityConstraint=()=>TryAssistantPathMatrix(viewIdNumber,out _);
            annotation.SetAccent(new Color32(80,160,255,255)); annotation.Show(); assistantWorldPath.Annotation = annotation;
            viewId = assistantWorldPath.ViewId; return true;
        }
        internal bool TryAssistantPathMatrix(uint viewId, out Matrix4x4 matrix)
        {
            matrix = Matrix4x4.identity;
            if (!Ready || !AssistantContentVisible || points == null || WorkspacePanels == null || !points.Allows(viewId) || !WorkspacePanels.VisibleViews.Contains(viewId)) return false;
            matrix = points.SceneMatrixFor(viewId); return true;
        }
        public bool AssistantWorldPathPresented(string viewId) => assistantWorldPath != null &&
            assistantWorldPath.ViewId == viewId && assistantWorldPath.gameObject.activeInHierarchy && AssistantBoundsInView(assistantWorldPath.WorldBounds) && assistantWorldPath.CameraPresented &&
            assistantWorldPath.Annotation != null && assistantWorldPath.Annotation.IsPresented;
        public bool ClearAssistantWorldPaths(string expectedViewId)
        {
            if (assistantWorldPath == null || assistantWorldPath.ViewId != expectedViewId) return false;
            ClearAssistantWorldPaths(); return true;
        }
        public void ClearAssistantWorldPaths()
        {
            if (assistantWorldPath == null) return;
            assistantWorldPath.gameObject.SetActive(false); Destroy(assistantWorldPath.gameObject); assistantWorldPath = null;
        }
    }

    public sealed class AssistantPathRenderer : MonoBehaviour
    {
        WorkspacePresenter owner; uint sourceView; Mesh mesh; Material material; Vector3 lastSourcePoint;
        AssistantCameraReceipt cameraReceipt; Camera lastDrawCamera; Color baseColor;
        public bool CameraPresented=>cameraReceipt!=null&&cameraReceipt.Presented;
        public FeatureAnnotation Annotation { get; internal set; }
        public int LastDrawFrame { get; private set; } = -100;
        public string ViewId => "assistant-path-"+gameObject.GetInstanceID().ToString(System.Globalization.CultureInfo.InvariantCulture);
        public Vector3 EndPoint { get; private set; }
        public Bounds WorldBounds { get; private set; }
        public void Initialize(WorkspacePresenter presenter, uint viewId, IReadOnlyList<Vector3> points,
            IReadOnlyList<bool> breaks, Shader shader)
        {
            owner = presenter; sourceView = viewId; lastSourcePoint = points[points.Count-1];
            var vertices = new List<Vector3>(); var other = new List<Vector3>(); var sides = new List<Vector2>(); var indices = new List<int>();
            for(int i=1;i<points.Count;i++)
            {
                if(breaks[i] || points[i] == points[i-1]) continue;
                var a=points[i-1];var b=points[i];int n=vertices.Count;
                vertices.Add(a);vertices.Add(a);vertices.Add(b);vertices.Add(b);
                other.Add(b);other.Add(b);other.Add(a);other.Add(a);
                sides.Add(new Vector2(-1,1));sides.Add(new Vector2(1,1));sides.Add(new Vector2(-1,-1));sides.Add(new Vector2(1,-1));
                indices.Add(n);indices.Add(n+1);indices.Add(n+2);indices.Add(n+2);indices.Add(n+1);indices.Add(n+3);
            }
            mesh = new Mesh { name=UiLocalization.Text("Original recorded trajectory") }; mesh.SetVertices(vertices); mesh.SetNormals(other); mesh.SetUVs(0,sides); mesh.SetTriangles(indices,0);mesh.RecalculateBounds();
            material=new Material(shader);baseColor=material.GetColor("_Color");if(owner.TryAssistantPathMatrix(sourceView,out var matrix))EndPoint=matrix.MultiplyPoint3x4(lastSourcePoint);
            cameraReceipt=gameObject.AddComponent<AssistantCameraReceipt>();
            cameraReceipt.Initialize(owner.view,()=>isActiveAndEnabled&&owner.TryAssistantPathMatrix(sourceView,out _)&&owner.AssistantBoundsInView(WorldBounds),()=>lastDrawCamera==owner.view?LastDrawFrame:-100);
        }
        void LateUpdate()=>RenderPass();
        public void RenderPass(Camera cameraOverride=null)
        {
            if(!isActiveAndEnabled || owner==null || !owner.TryAssistantPathMatrix(sourceView,out var matrix)) return;
            EndPoint=matrix.MultiplyPoint3x4(lastSourcePoint);
            var bounds=mesh.bounds;bool first=true;
            for(int i=0;i<8;i++)
            {
                var p=matrix.MultiplyPoint3x4(new Vector3((i&1)==0?bounds.min.x:bounds.max.x,(i&2)==0?bounds.min.y:bounds.max.y,(i&4)==0?bounds.min.z:bounds.max.z));
                if(first){WorldBounds=new Bounds(p,Vector3.zero);first=false;}else{var world=WorldBounds;world.Encapsulate(p);WorldBounds=world;}
            }
            lastDrawCamera=cameraOverride!=null?cameraOverride:owner.view;
            var faded=baseColor;faded.a*=owner.AssistantContentOpacity;material.SetColor("_Color",faded);
            Graphics.DrawMesh(mesh,matrix,material,gameObject.layer,lastDrawCamera,0,null,UnityEngine.Rendering.ShadowCastingMode.Off,false);
            LastDrawFrame=Time.frameCount;
        }
        void OnDestroy(){if(mesh!=null)Destroy(mesh);if(material!=null)Destroy(material);}
    }
}
