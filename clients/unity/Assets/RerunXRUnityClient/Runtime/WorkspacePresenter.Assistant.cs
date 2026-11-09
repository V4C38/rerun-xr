using RerunXR.Client;
using UnityEngine;
using System.Linq;

namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        public NarratorCoordinator AssistantNarrator { get; private set; }
        void InitializeAssistantNarrator()
        {
            if(AssistantNarrator!=null)return;AssistantNarrator=gameObject.AddComponent<NarratorCoordinator>();AssistantNarrator.Initialize(this);
        }
        public bool TryAssistantSourceBounds(uint entity,out Bounds world)
        {
            world=default;var visible=Session?.Scene.Representations.FirstOrDefault(e=>e.entity_idx==entity&&WorkspacePanels!=null&&WorkspacePanels.SourceVisible(entity)&&WorkspacePanels.VisibleViews.Contains(e.view_id));
            return visible!=null&&TryAssistantSourceBounds(entity,visible.view_id,out world);
        }
        readonly Plane[] assistantFrustum = new Plane[6];
        int assistantFrustumFrame = -1; Matrix4x4 assistantViewMatrix, assistantProjectionMatrix;
        public bool AssistantBoundsInView(Bounds bounds)
        {
            if (view == null || !view.isActiveAndEnabled) return false;
            if (assistantFrustumFrame != Time.frameCount || assistantViewMatrix != view.worldToCameraMatrix || assistantProjectionMatrix != view.projectionMatrix)
            {
                assistantFrustumFrame = Time.frameCount; assistantViewMatrix = view.worldToCameraMatrix; assistantProjectionMatrix = view.projectionMatrix;
                GeometryUtility.CalculateFrustumPlanes(view, assistantFrustum);
            }
            return GeometryUtility.TestPlanesAABB(assistantFrustum, bounds);
        }
        public bool TryAssistantSourceBounds(uint entity,uint viewId,out Bounds world)
        {
            world=default;if(points==null||!TryGetSourceBounds(entity,out var bounds)||Session?.Scene.Representations.Any(e=>e.entity_idx==entity&&e.view_id==viewId)!=true||WorkspacePanels==null||!WorkspacePanels.SourceVisible(entity)||!WorkspacePanels.VisibleViews.Contains(viewId))return false;
            var matrix=points.SceneMatrixFor(viewId);bool first=true;
            for(int i=0;i<8;i++){var p=matrix.MultiplyPoint3x4(new Vector3((i&1)==0?bounds.min.x:bounds.max.x,(i&2)==0?bounds.min.y:bounds.max.y,(i&4)==0?bounds.min.z:bounds.max.z));if(first){world=new Bounds(p,Vector3.zero);first=false;}else world.Encapsulate(p);}return true;
        }
    }
}
