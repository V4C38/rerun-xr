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
        static readonly Dictionary<uint,int> defaultStack=new Dictionary<uint,int>();
        static readonly Dictionary<uint,string> dockGroups=new Dictionary<uint,string>();
        static Dictionary<uint,JObject> preferenceViews=new Dictionary<uint,JObject>();
        static Dictionary<uint,string> preferenceViewKeys=new Dictionary<uint,string>();
        public static int PreferenceKeyCacheCount=>preferenceViewKeys.Count;
        public static void SetPreferenceViews(JObject blueprint)
        {
            defaultStack.Clear();if(blueprint?["xr_camera_stack"] is JArray stack)for(int i=0;i<stack.Count;i++)defaultStack[(uint)stack[i]]=i;
            dockGroups.Clear();if(blueprint?["containers"] is JArray containers)foreach(var container in containers.OfType<JObject>())if((string)container["kind"]=="Tabs"&&container["children"] is JArray children)foreach(var child in children.OfType<JObject>())if(child["view_id"]?.Type==JTokenType.Integer&&uint.TryParse(child["view_id"].ToString(),out var grouped))dockGroups[grouped]="tabs:"+container["container_id"];
            if(blueprint==null){viewAnchors.Clear();preferenceViews=new Dictionary<uint,JObject>();preferenceViewKeys=new Dictionary<uint,string>();return;}
            preferenceViews.Clear();preferenceViewKeys.Clear();
            if(!(blueprint?["views"]is JArray views))return;if(views.Count>65536)throw new InvalidOperationException("View metadata exceeds preference inventory bound");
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
            anchor.DefaultStack=defaultStack.TryGetValue(viewId,out var stackOrder)?"camera":null;anchor.DefaultStackOrder=stackOrder;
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
            rotation=direction.sqrMagnitude>.000001f?Quaternion.LookRotation(direction,Vector3.up):facing;
        }

        public static void SetPersistenceKey(Transform panel,string key){var anchor=panel.GetComponent<PanelGrabAnchor>();if(anchor==null)anchor=panel.gameObject.AddComponent<PanelGrabAnchor>();anchor.SetPersistenceIdentity(PersistenceScope,key);}
        public static bool TryTitleHit(Ray ray,out PanelGrabAnchor panel,out float distance)
        {
            panel=null;distance=float.PositiveInfinity;
            foreach(var anchor in PanelGrabAnchor.Active)if(anchor!=null && anchor.TitleHit(ray,out var hit) && hit<distance){panel=anchor;distance=hit;}
            return panel!=null;
        }
        /// <summary>Register a panel anchor once; only its MotionSystem subsequently writes its pose.</summary>
        public static MotionSystem Apply(Transform panel,MotionSystem workspace,Vector3 target,Quaternion rotation,float scale,bool visible,int order=0)
        {
            var identity=panel.GetComponent<PanelGrabAnchor>()?.PreferenceIdentity??"";var chrome=panel.GetComponent<RerunPanelChrome>();
            if(chrome!=null){float width=chrome.PanelSize.x*.75f;bool image=identity.IndexOf("image",StringComparison.OrdinalIgnoreCase)>=0||identity.IndexOf("video",StringComparison.OrdinalIgnoreCase)>=0||identity.IndexOf("depth",StringComparison.OrdinalIgnoreCase)>=0;bool graph=identity.IndexOf("plot",StringComparison.OrdinalIgnoreCase)>=0||identity.IndexOf("graph",StringComparison.OrdinalIgnoreCase)>=0;if(image)scale=.625f/width;else if(graph)scale=.625f/width;else if(!identity.Contains("overview")&&!identity.Contains("entities"))scale=.6875f/width;}
            if(identity.Contains("overview")||identity.Contains("entities"))scale*=1.25f;
            var placement=panel.GetComponent<PanelGrabAnchor>();if(placement!=null&&(placement.ReservedSlot||placement.DefaultStack==null&&(placement.ContentRole=="image"||placement.ContentRole=="video"||placement.ContentRole=="depth")))scale*=1.25f;
            var motion=panel.GetComponent<MotionSystem>();
            var fresh=motion==null;
            if(fresh)motion=panel.gameObject.AddComponent<MotionSystem>();
            motion.theme=workspace.theme;motion.SetReducedMotion(workspace.reducedMotion);motion.manipulating=workspace.manipulating || (panel.GetComponent<PanelGrabAnchor>()?.Grabbed??false);
            motion.ConfigureChoreography(MotionRole.Panel,order);
            motion.SetFullPose(target,rotation,scale);
            if(fresh){motion.Place(target,rotation.eulerAngles.y);motion.SetInitialScale(scale);}
            if(workspace.MenuSuspended||motion.MenuSuspended)motion.TransitionSpeed=2;else if(motion.Visibility==WorkspaceVisibility.Shown)motion.TransitionSpeed=1;
            motion.MenuSuspended=workspace.MenuSuspended;
            motion.requested=visible && (panel.GetComponent<PanelWindowController>()?.SourceContentVisible??true) && workspace.SurfaceRevealReady && workspace.ContentReady && workspace.requested && !(panel.GetComponent<PanelWindowController>()?.Closed??false) && !(panel.GetComponent<PanelWindowController>()?.Minimized??false);
            var anchor=panel.GetComponent<PanelGrabAnchor>();if(anchor==null)anchor=panel.gameObject.AddComponent<PanelGrabAnchor>();
            anchor.Configure(workspace,motion);if(motion.requested&&!anchor.TargetVisible)anchor.ResetFacing();anchor.TargetVisible=motion.requested;anchor.SetSlot(target,rotation,scale);
            panel.GetComponent<PanelWindowController>()?.SetSourceVisible(visible&&workspace.ContentReady&&workspace.requested);anchor.ExplicitOrder=order;
            Rank(workspace);
            return motion;
        }
    }
}
