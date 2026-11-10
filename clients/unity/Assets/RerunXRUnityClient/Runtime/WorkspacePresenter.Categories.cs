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
        readonly Dictionary<uint,StateTimelinePanelRenderer> statePanels=new Dictionary<uint,StateTimelinePanelRenderer>();readonly Dictionary<uint,BarChartPanelRenderer> barPanels=new Dictionary<uint,BarChartPanelRenderer>();
        public IEnumerable<StateTimelinePanelRenderer> StatePanels=>statePanels.Values;public IEnumerable<BarChartPanelRenderer> BarPanels=>barPanels.Values;
        long categoryRevision=-1;float nextCategorySend;bool sendingCategory;readonly Dictionary<uint,(string Epoch,JObject Controls)> categoryRequests=new Dictionary<uint,(string,JObject)>();
        void ResetCategories(){foreach(var p in statePanels.Values)if(p!=null)Destroy(p.gameObject);foreach(var p in barPanels.Values)if(p!=null)Destroy(p.gameObject);statePanels.Clear();barPanels.Clear();categoryRequests.Clear();categoryRevision=-1;}
        void QueueCategory(uint view,string epoch,JObject controls){
            if(Session?.IsLocal==true&&barPanels.ContainsKey(view)){RequestLocalBarControls(view,epoch,controls);return;}
            if(categoryRequests.Count<8||categoryRequests.ContainsKey(view))categoryRequests[view]=(epoch,controls);
        }
        async void RequestLocalBarControls(uint view,string epoch,JObject controls)
        {
            var session=Session;if(session==null||lifetime==null)return;var cancellation=lifetime.Token;
            try{await session.RequestCategoricalViewAsync(view,epoch,controls,cancellation);}
            catch(OperationCanceledException){}
            catch(Exception error){if(Session==session&&!cancellation.IsCancellationRequested)Status="Bar view: "+error.Message;}
        }
        async void SendCategoryRequests(){if(sendingCategory||categoryRequests.Count==0||Time.unscaledTime<nextCategorySend||Session==null)return;var request=categoryRequests.First();categoryRequests.Remove(request.Key);sendingCategory=true;nextCategorySend=Time.unscaledTime+.1f;try{await Session.RequestCategoricalViewAsync(request.Key,request.Value.Epoch,request.Value.Controls,lifetime.Token);}catch(OperationCanceledException){}catch(Exception error){Debug.LogWarning("Categorical view request: "+error.Message);}finally{sendingCategory=false;}}
        void ApplyCategories(IEnumerable<SceneEntity> entities){if(categoryRevision==Session.PresentationSceneRevision&&!meshMembershipDirty)return;categoryRevision=Session.PresentationSceneRevision;
            var candidates=entities.Where(e=>e.kind=="states"||e.kind=="bars").Select(LocalBarPresentation).ToArray();if(candidates.Length>8)throw new InvalidOperationException("Categorical panel budget exceeded");
            var states=candidates.Where(e=>e.kind=="states").Select(e=>(Entity:e,Data:StateTimelinePanel.Parse(e.view_id,e.entity_idx,e.Parameters["categorical"]as JObject).VisibleSources(id=>WorkspacePanels==null||WorkspacePanels.SourceVisible(id)))).ToArray();
            var bars=candidates.Where(e=>e.kind=="bars").Select(e=>(Entity:e,Data:BarChartPanel.Parse(e.view_id,e.entity_idx,e.Parameters["categorical"]as JObject).VisibleSources(id=>WorkspacePanels==null||WorkspacePanels.SourceVisible(id)))).ToArray();
            foreach(var id in statePanels.Keys.Where(id=>!states.Any(v=>v.Entity.view_id==id)).ToArray()){Destroy(statePanels[id].gameObject);statePanels.Remove(id);categoryRequests.Remove(id);}foreach(var id in barPanels.Keys.Where(id=>!bars.Any(v=>v.Entity.view_id==id)).ToArray()){Destroy(barPanels[id].gameObject);barPanels.Remove(id);categoryRequests.Remove(id);}
            foreach(var pair in states){if(!statePanels.TryGetValue(pair.Entity.view_id,out var panel)){var go=new GameObject("Recorded state timeline",typeof(Canvas),typeof(CanvasGroup));go.transform.SetParent(transform,false);panel=go.AddComponent<StateTimelinePanelRenderer>();panel.Initialize(theme,labels.font,UiLocalization.Text("State timeline"));panel.SelectionRequested+=key=>SetSelection(key);var owned=panel;panel.WindowRequested+=(lo,hi,offset)=>QueueCategory(owned.ViewId,owned.Data.Epoch,new JObject{["window"]=new JArray(lo,hi),["lane_offset"]=offset});statePanels.Add(pair.Entity.view_id,panel);PanelMotion.SetViewPersistenceKey(go.transform,pair.Entity.view_id,"states",legacyKey:"states:"+(string)Session.Recording?["store_id"]+":"+pair.Entity.view_id);}panel.Apply(pair.Data,(string)pair.Entity.Parameters["entity_path"]??UiLocalization.Text("State timeline"),Session.Timeline.Current?.t??0);panel.SetSelected(SelectedEntity);ApplyCategoryDefinition(panel);}
            foreach(var pair in bars){if(!barPanels.TryGetValue(pair.Entity.view_id,out var panel)){var go=new GameObject("Recorded bar chart",typeof(Canvas),typeof(CanvasGroup));go.transform.SetParent(transform,false);panel=go.AddComponent<BarChartPanelRenderer>();panel.Initialize(theme,labels.font,UiLocalization.Text("Bar chart"));panel.SelectionRequested+=key=>SetSelection(key);var owned=panel;panel.ViewRequested+=(x,y,fit,legend)=>QueueCategory(owned.ViewId,owned.Data.Epoch,new JObject{["x_range"]=x==null?JValue.CreateNull():new JArray(x),["y_range"]=y==null?JValue.CreateNull():new JArray(y),["legend"]=legend,["fit"]=fit});barPanels.Add(pair.Entity.view_id,panel);PanelMotion.SetViewPersistenceKey(go.transform,pair.Entity.view_id,"bars",legacyKey:"bars:"+(string)Session.Recording?["store_id"]+":"+pair.Entity.view_id);}panel.Apply(pair.Data,(string)pair.Entity.Parameters["entity_path"]??UiLocalization.Text("Bar chart"));panel.SetSelected(SelectedEntity);ApplyCategoryDefinition(panel);}
        }
        SceneEntity LocalBarPresentation(SceneEntity entity)
        {
            if(!Session.IsLocal||entity.kind!="bars")return entity;var data=Session.GetLocalBarFrame(entity.view_id);if(data==null)return entity;
            var parameters=(JObject)entity.Parameters.DeepClone();parameters["categorical"]=data;
            return new SceneEntity{entity_idx=entity.entity_idx,view_id=entity.view_id,kind=entity.kind,blob_ids=entity.blob_ids,resource_blob_ids=entity.resource_blob_ids,Parameters=parameters,rate=entity.rate,density=entity.density,pos=entity.pos,quat=entity.quat,scale=entity.scale,labels=entity.labels};
        }
        void ApplyCategoryDefinition(CategoricalPanelRenderer panel){if(Session.Layout!=null&&Session.Layout.Views.TryGetValue(panel.ViewId,out var definition)){panel.Chrome.Title.text=definition.Name;panel.Chrome.SetTitleVisible(definition.Titlebar);}}
        void UpdateCategoryPanels(){SendCategoryRequests();int order=0;foreach(var panel in statePanels.Values.Cast<CategoricalPanelRenderer>().Concat(barPanels.Values).OrderBy(p=>p.ViewId)){if(Session.IsLocal&&panel is BarChartPanelRenderer bar){var status=Session.GetLocalBarQueryStatus(bar.ViewId);bar.SetQueryStatus(status.Pending,status.Error);}
                bool visible=motion.Visibility!=WorkspaceVisibility.Hidden&&(WorkspacePanels==null||WorkspacePanels.VisibleViews.Contains(panel.ViewId));var offset=new Vector3(.4f,.35f,0);float scale=.000625f*theme.xrScale;if(WorkspacePanels!=null&&WorkspacePanels.TryGetViewRect(panel.ViewId,out var rect)){visible&=rect.width>0&&rect.height>0;offset=new Vector3((rect.center.x-.5f)*1.6f,.35f+(.5f-rect.center.y)*.9f,0);scale=Mathf.Min(rect.width*1.6f/CategoricalPanelRenderer.PanelSize.x,rect.height*.9f/CategoricalPanelRenderer.PanelSize.y)*.94f;}PanelMotion.ResolveSlot(motion,offset,out var position,out var rotation);var animation=PanelMotion.Apply(panel.transform,motion,position,rotation,scale,visible,order++);panel.GetComponent<Canvas>().enabled=animation.Visibility!=WorkspaceVisibility.Hidden;panel.GetComponent<CanvasGroup>().alpha=animation.Opacity;}}
    }
}
