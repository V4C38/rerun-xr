using System;
using System.Linq;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        long hoverInputGeneration;double nextPointHover;Ray pointHoverRay;bool havePointHoverRay;
        public PresentationKey? HoveredPointSource=>points?.HoveredSource;
        public void ClearPointHover(){hoverInputGeneration++;havePointHoverRay=false;points?.ClearHover();}
        void ResolvePointHover(PickResult hit)
        {
            if(hit.Kind!=PickPrimitiveKind.Point){ClearPointHover();return;}
            if(!Ready||!motion.Interactive||!points.HasPresentation(hit.Key)||WorkspacePanels?.SourceVisible(hit.Key.EntityIndex)==false||WorkspacePanels!=null&&!WorkspacePanels.VisibleViews.Contains(hit.Key.ViewId)){ClearPointHover();return;}
            points.highlightColor=theme.selection;points.SetHovered(hit.Key);
        }
        public void UpdatePointHover(Ray ray)
        {
            if(!Ready||Session==null||picking==null||!motion.ContentReady||!motion.Interactive||motion.manipulating||pendingTime.HasValue){ClearPointHover();return;}
            if(HoveredPointSource.HasValue&&!points.HasPresentation(HoveredPointSource.Value)){ClearPointHover();return;}
            if(!havePointHoverRay||Vector3.Distance(pointHoverRay.origin,ray.origin)>.003f||Vector3.Angle(pointHoverRay.direction,ray.direction)>1){hoverInputGeneration++;points.ClearHover();pointHoverRay=ray;havePointHoverRay=true;}
            if(Time.realtimeSinceStartupAsDouble<nextPointHover||picking.Busy)return;
            uint viewId=points.SpatialViews?.HeroView??0;if(points.SpatialViews!=null&&points.SpatialViews.TryPickRay(ray,out var mappedView,out var mapped)){viewId=mappedView;ray=mapped;}
            if(WorkspacePanels!=null&&!WorkspacePanels.VisibleViews.Contains(viewId)){ClearPointHover();return;}
            var source=Session.Scene.Representations.FirstOrDefault(e=>e.view_id==viewId&&(WorkspacePanels?.SourceVisible(e.entity_idx)??true));if(source==null){ClearPointHover();return;}
            var context=ViewContext.Read(source.Parameters);var owner=Session;var epoch=pickingEpoch;var input=hoverInputGeneration;
            nextPointHover=Time.realtimeSinceStartupAsDouble+.2;
            picking.RequestHover(viewId,context.Origin,RoboticsMeshRenderer.Matrix(context.ViewFromRoot),ray,owner.Scene.Cursor??owner.Timeline.Current.t,()=>Session==owner&&pickingEpoch==epoch&&hoverInputGeneration==input&&!pendingTime.HasValue&&motion.requested&&!motion.manipulating&&(WorkspacePanels==null||WorkspacePanels.VisibleViews.Contains(viewId)),epoch);
        }
    }
}
