using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    public partial class WorkspacePresenter
    {
        readonly Dictionary<uint,GraphPanelRenderer> graphPanels=new Dictionary<uint,GraphPanelRenderer>();
        public IEnumerable<GraphPanelRenderer> GraphPanels=>graphPanels.Values;
        long graphRevision=-1;
        void ResetGraphs(){foreach(var panel in graphPanels.Values)if(panel!=null)Destroy(panel.gameObject);graphPanels.Clear();graphRevision=-1;}
        void ApplyGraphs(IEnumerable<SceneEntity> entities)
        {
            if(graphRevision==Session.SceneRevision&&!meshMembershipDirty)return;graphRevision=Session.SceneRevision;var graphs=entities.Where(e=>e.kind=="graph").ToArray();if(graphs.Length>16||graphs.Select(e=>e.view_id).Distinct().Count()!=graphs.Length)throw new InvalidOperationException("Graph panel admission exceeded");
            // Validate every candidate before creating or changing any panel.
            var parsed=graphs.Select(e=>new{Entity=e,Data=GraphPanel.Parse(e.view_id,e.entity_idx,e.Parameters["graph"] as JObject).VisibleSources(id=>WorkspacePanels==null||WorkspacePanels.SourceVisible(id))}).ToArray();
            var active=new HashSet<uint>(graphs.Select(e=>e.view_id));foreach(var view in graphPanels.Keys.Where(v=>!active.Contains(v)).ToArray()){Destroy(graphPanels[view].gameObject);graphPanels.Remove(view);}
            foreach(var pair in parsed){if(!graphPanels.TryGetValue(pair.Entity.view_id,out var panel)){var go=new GameObject("Recorded graph panel",typeof(Canvas),typeof(CanvasGroup));go.transform.SetParent(transform,false);panel=go.AddComponent<GraphPanelRenderer>();panel.Initialize(theme,labels.font,(string)pair.Entity.Parameters["entity_path"]??"Graph");panel.SelectionRequested+=key=>SetSelection(key);graphPanels.Add(pair.Entity.view_id,panel);PanelMotion.SetViewPersistenceKey(go.transform,pair.Entity.view_id,"graph",null,"graph:"+(string)Session.Recording?["store_id"]+":"+pair.Entity.view_id);}
                panel.Apply(pair.Data,(string)pair.Entity.Parameters["entity_path"]??"Graph");panel.SetSelected(SelectedEntity);}
        }
        void UpdateGraphPanels()
        {
            int order=0;foreach(var panel in graphPanels.Values.OrderBy(p=>p.ViewId)){
                bool visible=motion.Visibility!=WorkspaceVisibility.Hidden&&(WorkspacePanels==null||WorkspacePanels.VisibleViews.Contains(panel.ViewId));var offset=new Vector3(.4f,.35f,0);float scale=.000625f*theme.xrScale;
                if(WorkspacePanels!=null&&WorkspacePanels.TryGetViewRect(panel.ViewId,out var rect)){visible&=rect.width>0&&rect.height>0;offset=new Vector3((rect.center.x-.5f)*1.6f,.35f+(.5f-rect.center.y)*.9f,0);scale=Mathf.Min(rect.width*1.6f/GraphPanelRenderer.PanelSize.x,rect.height*.9f/GraphPanelRenderer.PanelSize.y)*.94f;}
                PanelMotion.ResolveSlot(motion,offset,out var position,out var rotation);var animation=PanelMotion.Apply(panel.transform,motion,position,rotation,scale,visible,order++);panel.GetComponent<Canvas>().enabled=animation.Visibility!=WorkspaceVisibility.Hidden;panel.GetComponent<CanvasGroup>().alpha=animation.Opacity;
            }
        }
    }
}
