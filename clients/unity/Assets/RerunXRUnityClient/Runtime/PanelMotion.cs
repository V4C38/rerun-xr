using System;
using System.Collections.Generic;
using UnityEngine;
using RerunXR.Client;
using Newtonsoft.Json.Linq;
using System.Linq;
namespace RerunXR.Presentation
{
    public static class PanelMotion
    {
        public static string PersistenceScope="default";
        static readonly Dictionary<uint,PanelGrabAnchor> viewAnchors=new Dictionary<uint,PanelGrabAnchor>();
        public static Transform ViewTransform(uint id)=>viewAnchors.TryGetValue(id,out var a)&&a!=null&&a.PreferenceApplication==PersistenceScope?a.transform:null;
        static uint? primaryView;
        static bool ImageView(JObject view)=>new[]{"Spatial2D","Image","Depth","Video","Tensor"}.Contains((string)view["class"]);
        static readonly Dictionary<uint,string> dockGroups=new Dictionary<uint,string>();
        static Dictionary<uint,JObject> preferenceViews=new Dictionary<uint,JObject>();
        static Dictionary<uint,string> preferenceViewKeys=new Dictionary<uint,string>();
        public static int PreferenceKeyCacheCount=>preferenceViewKeys.Count;
        public static void SetPreferenceViews(JObject blueprint,uint? primaryViewId=null)
        {
            primaryView=null;
            dockGroups.Clear();if(blueprint?["containers"] is JArray containers)foreach(var container in containers.OfType<JObject>())if((string)container["kind"]=="Tabs"&&container["children"] is JArray children)foreach(var child in children.OfType<JObject>())if(child["view_id"]?.Type==JTokenType.Integer&&uint.TryParse(child["view_id"].ToString(),out var grouped))dockGroups[grouped]="tabs:"+container["container_id"];
            if(blueprint==null){viewAnchors.Clear();preferenceViews=new Dictionary<uint,JObject>();preferenceViewKeys=new Dictionary<uint,string>();return;}
            preferenceViews.Clear();preferenceViewKeys.Clear();
            if(!(blueprint?["views"]is JArray views))return;if(views.Count>65536)throw new InvalidOperationException("View metadata exceeds preference inventory bound");
            // A recording's primary view may be Spatial3D. The central camera
            // surface is an independent presentation role, resolved from image views.
            var imageViews=views.OfType<JObject>().Where(ImageView).ToArray();
            primaryView=imageViews.Where(v=>primaryViewId.HasValue&&(uint)v["view_id"]==primaryViewId.Value).Select(v=>(uint?)v["view_id"]).FirstOrDefault()
                ??imageViews.OrderBy(v=>(uint)v["view_id"]).Select(v=>(uint?)v["view_id"]).FirstOrDefault();
            foreach(var node in views.OfType<JObject>()){var id=node["view_id"];if(id?.Type==JTokenType.Integer&&uint.TryParse(id.ToString(),out var value))preferenceViews[value]=node;}
        }
        public static void SetViewPersistenceKey(Transform panel,uint viewId,string role,string sourcePath=null,string legacyKey=null)
        {
            if(!preferenceViewKeys.TryGetValue(viewId,out var viewKey))
            {
                viewKey=preferenceViews.TryGetValue(viewId,out var view)?PanelPreferenceIdentity.ForView(view):"unresolved:"+viewId;
                // Active panel admission is64; this independent cache remains bounded during catalog growth.
                if(preferenceViewKeys.Count>=128)preferenceViewKeys.Clear();preferenceViewKeys[viewId]=viewKey;
            }
            var key=role+":"+viewKey+(sourcePath==null?"":":"+sourcePath);
            var anchor=panel.GetComponent<PanelGrabAnchor>();if(anchor==null)anchor=panel.gameObject.AddComponent<PanelGrabAnchor>();
            if(viewAnchors.Count>=128)viewAnchors.Clear();viewAnchors[viewId]=anchor;
            anchor.Seat=preferenceViews.TryGetValue(viewId,out var seatDefinition)&&ImageView(seatDefinition)&&(primaryView==viewId||primaryView.HasValue&&dockGroups.TryGetValue(primaryView.Value,out var primaryDock)&&dockGroups.TryGetValue(viewId,out var viewDock)&&primaryDock==viewDock)?PanelSeat.PrimaryImage:preferenceViews.TryGetValue(viewId,out var definition)&&(string)definition["class"]=="EntityTree"?PanelSeat.Entities:PanelSeat.Auxiliary;
            anchor.ContentRole=role;anchor.DockGroup=(role=="image"||role=="depth"||role=="video")&&dockGroups.TryGetValue(viewId,out var group)?group:null;anchor.SetPersistenceIdentity(PersistenceScope,key,PersistenceScope+":"+(legacyKey??key));
        }

        static readonly List<PanelGrabAnchor> visibleAnchors=new List<PanelGrabAnchor>();
        static MotionSystem sortingWorkspace;
        static float DistanceFromCenter(PanelGrabAnchor anchor)
        {
            var facing=Quaternion.Euler(0,sortingWorkspace.targetYaw,0);
            var origin=sortingWorkspace.transform.position-facing*Vector3.forward*sortingWorkspace.theme.mapDistance;
            var offset=anchor.SourcePosition-origin;
            return Mathf.Abs(Mathf.Atan2(Vector3.Dot(offset,facing*Vector3.right),Vector3.Dot(offset,facing*Vector3.forward)));
        }
        static int CompareAnchors(PanelGrabAnchor a,PanelGrabAnchor b)
        {
            var distance=Mathf.RoundToInt(DistanceFromCenter(a)*10000).CompareTo(Mathf.RoundToInt(DistanceFromCenter(b)*10000));
            if(distance!=0)return distance;
            var key=StringComparer.Ordinal.Compare(a.PersistenceKey,b.PersistenceKey);
            return key!=0?key:a.ExplicitOrder.CompareTo(b.ExplicitOrder);
        }
        static void Rank(MotionSystem workspace)
        {
            visibleAnchors.Clear();
            foreach(var anchor in PanelGrabAnchor.Active)
                if(anchor!=null && anchor.Workspace==workspace && anchor.TargetVisible && anchor.GetComponent<RerunPanelChrome>()!=null)visibleAnchors.Add(anchor);
            sortingWorkspace=workspace;visibleAnchors.Sort(CompareAnchors);
            for(var i=0;i<visibleAnchors.Count;i++)visibleAnchors[i].Driver.ConfigureChoreography(MotionRole.Panel,i);
        }
        public static int ActivePanelCount(MotionSystem workspace){Rank(workspace);return visibleAnchors.Count;}
        public static void ResetFacing(MotionSystem workspace)
        {
            foreach(var anchor in PanelGrabAnchor.Active)if(anchor!=null&&anchor.Workspace==workspace)anchor.ResetFacing();
        }
        public static void ResolveSlot(MotionSystem workspace,Vector3 offset,out Vector3 position,out Quaternion rotation)
        {
            var facing=Quaternion.Euler(0,workspace.targetYaw,0);
            var ratio=workspace.PanelAnchorReferenceScale>0?workspace.targetScale/workspace.PanelAnchorReferenceScale:1;
            var radius=Mathf.Max(.1f,workspace.theme.panelArcRadius)*ratio;
            var origin=workspace.transform.position-facing*Vector3.forward*workspace.theme.mapDistance*ratio;
            var angle=offset.x/radius*Mathf.Rad2Deg;
            position=origin+Quaternion.Euler(0,angle,0)*(facing*Vector3.forward*radius)+Vector3.up*offset.y;
            var head=Camera.main;
            var direction=position-(head!=null?head.transform.position:origin);
            rotation=UiSurfaceOrientation.Facing(direction,facing);
        }

        public static void SetPersistenceKey(Transform panel,string key,PanelSeat seat=PanelSeat.Auxiliary){var anchor=panel.GetComponent<PanelGrabAnchor>();if(anchor==null)anchor=panel.gameObject.AddComponent<PanelGrabAnchor>();anchor.Seat=seat;anchor.SetPersistenceIdentity(PersistenceScope,key);}
        public static bool TryTitleHit(Ray ray,out PanelGrabAnchor panel,out float distance)
        {
            panel=null;distance=float.PositiveInfinity;
            foreach(var anchor in PanelGrabAnchor.Active)if(anchor!=null && anchor.TitleHit(ray,out var hit) && hit<distance){panel=anchor;distance=hit;}
            return panel!=null;
        }
        /// <summary>Register a panel anchor once; only its MotionSystem subsequently writes its pose.</summary>
        public static MotionSystem Apply(Transform panel,MotionSystem workspace,Vector3 target,Quaternion rotation,float scale,bool visible,int order=0)
        {
            var placement=panel.GetComponent<PanelGrabAnchor>();var chrome=panel.GetComponent<RerunPanelChrome>();var seat=placement?.Seat??PanelSeat.Auxiliary;
            if(chrome!=null){float width=chrome.PanelSize.x*.75f;string role=placement?.ContentRole??"";bool image=role=="image"||role=="video"||role=="depth"||role=="depth-right";bool graph=role=="plot"||role=="graph";if(seat==PanelSeat.Overview)scale=.55f/width;else if(seat!=PanelSeat.Entities)scale=(image||graph?.625f:.6875f)/width;}
            if(seat==PanelSeat.Overview||seat==PanelSeat.Entities)scale*=1.25f;
            if(seat==PanelSeat.Overview||seat==PanelSeat.PrimaryImage)scale*=1.25f;
            var motion=panel.GetComponent<MotionSystem>();
            var fresh=motion==null;
            if(fresh)motion=panel.gameObject.AddComponent<MotionSystem>();
            motion.theme=workspace.theme;motion.SetReducedMotion(workspace.reducedMotion);motion.manipulating=workspace.manipulating || (panel.GetComponent<PanelGrabAnchor>()?.Grabbed??false);
            motion.ConfigureChoreography(MotionRole.Panel,order);
            motion.SetFullPose(target,UiSurfaceOrientation.Upright(rotation),scale);
            if(fresh){motion.Place(target,rotation.eulerAngles.y);motion.SetInitialScale(scale);}
            if(workspace.MenuSuspended||motion.MenuSuspended)motion.TransitionSpeed=2;else if(motion.Visibility==WorkspaceVisibility.Shown)motion.TransitionSpeed=1;
            motion.MenuSuspended=workspace.MenuSuspended;
            var window=panel.GetComponent<PanelWindowController>();
            bool intendedVisible=visible&&(window?.SourceContentVisible??true)&&workspace.ContentReady&&workspace.requested&&!workspace.MenuSuspended&&!(window?.Closed??false)&&!(window?.Minimized??false);
            motion.requested=intendedVisible&&workspace.SurfaceRevealReady;
            var anchor=panel.GetComponent<PanelGrabAnchor>();if(anchor==null)anchor=panel.gameObject.AddComponent<PanelGrabAnchor>();
            anchor.Configure(workspace,motion);if(intendedVisible&&!anchor.TargetVisible&&motion.Visibility==WorkspaceVisibility.Hidden)anchor.ResetFacing();anchor.TargetVisible=intendedVisible;anchor.SetSlot(target,rotation,scale);
            panel.GetComponent<PanelWindowController>()?.SetSourceVisible(visible&&workspace.ContentReady&&workspace.requested);anchor.ExplicitOrder=order;
            Rank(workspace);
            return motion;
        }
        internal static void ReserveUiSurface(PanelGrabAnchor anchor,MotionSystem motion)
        {
            if(anchor.Workspace==null||motion.role!=MotionRole.Panel)return;
            // The anchor publishes after resolving its complete slot, including
            // before-render layout changes, while playback continues normally.
            var panel=anchor.transform;var narrator=NarratorCoordinator.Active;var frame=panel as RectTransform;
            if(narrator!=null&&frame!=null){
                var bounds=frame.rect;var window=panel.GetComponent<PanelWindowController>();
                if(window!=null&&motion.targetScale>0){float unit=motion.targetScale;bounds.xMin-=.03f/unit;bounds.xMax+=.03f/unit;bounds.yMin-=anchor.DockBottomOutset/unit;bounds.yMax+=(.0375f*anchor.Workspace.theme.controlDistanceMaximum+.006f)/unit;}
                narrator.ReserveUiSurface(panel,bounds,Matrix4x4.TRS(motion.targetPosition,motion.targetRotation,Vector3.one*motion.targetScale),anchor.TargetVisible);
                motion.SetUiSurfaceRevealReady(!anchor.TargetVisible||narrator.UiSurfaceRevealReady(panel));
            }else motion.SetUiSurfaceRevealReady(true);
        }
    }
}
