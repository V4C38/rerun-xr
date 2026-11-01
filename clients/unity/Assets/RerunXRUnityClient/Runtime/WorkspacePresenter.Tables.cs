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
        readonly Dictionary<uint,TablePanelRenderer> tablePanels=new Dictionary<uint,TablePanelRenderer>();
        public IEnumerable<TablePanelRenderer> TablePanels=>tablePanels.Values;
        void ResetTables(){foreach(var panel in tablePanels.Values)if(panel!=null)Destroy(panel.gameObject);tablePanels.Clear();}
        void ConfigureTables(RerunXRSession session){ResetTables();session.TableReceived+=page=>{if(Session==session&&tablePanels.TryGetValue(page.ViewId,out var panel))panel.Apply(page);};session.TableFailed+=(view,request,error)=>{if(Session==session&&tablePanels.TryGetValue(view,out var panel))panel.Fail(request,error);};}
        void ApplyTables(IEnumerable<SceneEntity> entities)
        {
            var candidates=entities.Where(e=>e.kind=="table").ToArray();if(candidates.Length>8||candidates.Select(e=>e.view_id).Distinct().Count()!=candidates.Length)throw new System.IO.InvalidDataException("Table panel admission exceeded");
            var parsed=candidates.Select(e=>TablePanel.Read(e.view_id,e.entity_idx,e.Parameters["table"]as JObject)).ToArray();var keep=new HashSet<uint>(parsed.Select(p=>p.ViewId));
            foreach(var id in tablePanels.Keys.Where(id=>!keep.Contains(id)).ToArray()){Destroy(tablePanels[id].gameObject);tablePanels.Remove(id);}
            foreach(var data in parsed){if(!tablePanels.TryGetValue(data.ViewId,out var panel)){var go=new GameObject("Recorded dataframe panel",typeof(Canvas),typeof(CanvasGroup));go.transform.SetParent(transform,false);panel=go.AddComponent<TablePanelRenderer>();panel.Initialize(theme,labels.font);panel.SetRequestSequence(Session.TableRequestSequence(data.ViewId));panel.SelectionRequested+=key=>SetSelection(key);uint view=data.ViewId;panel.PageRequested+=(request,epoch,window,controls)=>RequestTablePage(view,request,epoch,window,controls);tablePanels.Add(view,panel);PanelMotion.SetViewPersistenceKey(go.transform,view,"table",null,"table:"+(string)Session.Recording?["store_id"]+":"+view);}
                panel.ApplyDescriptor(data);panel.RefreshSourceVisibility(id=>WorkspacePanels==null||WorkspacePanels.SourceVisible(id));if(Session.Layout!=null&&Session.Layout.Views.TryGetValue(data.ViewId,out var definition)){panel.GetComponent<RerunPanelChrome>().Title.text=definition.Name;panel.GetComponent<RerunPanelChrome>().SetTitleVisible(definition.Titlebar);}
            }
        }
        async void RequestTablePage(uint view,ulong request,string epoch,JObject window,JObject controls){var session=Session;if(session==null||lifetime==null)return;var token=lifetime.Token;try{await session.RequestTableAsync(view,request,epoch,window,controls,token);}catch(OperationCanceledException){if(Session==session&&tablePanels.TryGetValue(view,out var canceled))canceled.CancelRequest(request);}catch(Exception error){if(Session==session&&!token.IsCancellationRequested&&tablePanels.TryGetValue(view,out var panel))panel.Fail(request,error.Message);}}
        void UpdateTablePanels(){if(Session==null)return;int order=0;foreach(var panel in tablePanels.Values.OrderBy(p=>p.ViewId)){bool visible=motion.Visibility!=WorkspaceVisibility.Hidden&&(WorkspacePanels==null||WorkspacePanels.VisibleViews.Contains(panel.ViewId));var offset=new Vector3(.4f,.35f,0);float scale=.000625f*theme.xrScale;
            if(WorkspacePanels!=null&&WorkspacePanels.TryGetViewRect(panel.ViewId,out var rect)){visible&=rect.width>0&&rect.height>0;offset=new Vector3((rect.center.x-.5f)*1.6f,.35f+(.5f-rect.center.y)*.9f,0);scale=Mathf.Min(rect.width*1.6f/TablePanelRenderer.PanelSize.x,rect.height*.9f/TablePanelRenderer.PanelSize.y)*.94f;}
            PanelMotion.ResolveSlot(motion,offset,out var position,out var rotation);var animation=PanelMotion.Apply(panel.transform,motion,position,rotation,scale,visible,order++);panel.GetComponent<Canvas>().enabled=animation.Visibility!=WorkspaceVisibility.Hidden;panel.GetComponent<CanvasGroup>().alpha=animation.Opacity;if(!Session.LocalSuspended&&!Loading&&panel.RetryCanceledRequest)panel.ResumeCanceledRequest();if(panel.QueryTimeline==Session.Timeline.Current.timeline)panel.AutoCursor(Session.Timeline.Current.t);
        }}
    }
}
