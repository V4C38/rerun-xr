using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        readonly Dictionary<uint,RecordedTextPanelRenderer> textPanels=new Dictionary<uint,RecordedTextPanelRenderer>();
        public IEnumerable<RecordedTextPanelRenderer> TextPanels=>textPanels.Values;
        readonly Dictionary<uint,long> logCursors=new Dictionary<uint,long>();
        double nextLogRefresh;
        void ResetRecordedTextPanels(){foreach(var panel in textPanels.Values)Destroy(panel.gameObject);textPanels.Clear();logCursors.Clear();}
        void ConfigureRecordedTextPanels(RerunXRSession session)
        {
            ResetRecordedTextPanels();session.TextLogReceived+=page=>{if(Session==session&&textPanels.TryGetValue(page.ViewId,out var panel))panel.Apply(page);};
        }
        void ApplyRecordedTextPanels(IEnumerable<SceneEntity> entities)
        {
            var parts=entities.Where(entity=>(entity.kind=="text_log"||entity.kind=="text_document"||entity.kind=="panel_diagnostic")&&(string)entity.Parameters["rate_class"]!="audio").ToArray();var groups=parts.GroupBy(entity=>entity.view_id).ToArray();if(groups.Length>32||groups.Any(group=>group.Count()>64))throw new System.IO.InvalidDataException("Visible text panel/source admission exceeded:32 panels,64 sources per panel");var keep=new HashSet<uint>(parts.Select(entity=>entity.view_id));
            foreach(var id in textPanels.Keys.Where(id=>!keep.Contains(id)).ToArray()){Destroy(textPanels[id].gameObject);textPanels.Remove(id);logCursors.Remove(id);}
            foreach(var group in groups) {
                var entity=group.FirstOrDefault(part=>part.kind=="text_log")??group.First();
                bool logs=entity.kind=="text_log";
                if(textPanels.TryGetValue(entity.view_id,out var previous)&&previous.LogMode!=logs){Destroy(previous.gameObject);textPanels.Remove(entity.view_id);logCursors.Remove(entity.view_id);}
                if(!textPanels.TryGetValue(entity.view_id,out var panel)) {
                    var root=new GameObject("Recorded text panel",typeof(Canvas),typeof(CanvasGroup));root.transform.SetParent(transform,false);root.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;root.transform.localScale=Vector3.one*.000625f*theme.xrScale;
                    panel=root.AddComponent<RecordedTextPanelRenderer>();panel.Initialize(entity.view_id,(string)entity.Parameters["name"]??(string)entity.Parameters["entity_path"]??UiLocalization.Text("Recorded text"),logs,theme,labels.font,Session.TextLogRequestSequence(entity.view_id));
                    panel.SelectionRequested+=key=>SetSelection(key);var viewId=entity.view_id;
                    panel.PageRequested+=(request,severity,search,token,before)=>RequestRecordedTextPage(viewId,request,severity,search,token,before);
                    textPanels.Add(viewId,panel);PanelMotion.SetViewPersistenceKey(panel.transform,viewId,"text",null,"text."+(string)Session.Recording?["store_id"]+"."+viewId);
                    if(logs){logCursors[viewId]=Session.Timeline.Current.t;panel.Request(null,false);}
                }
                if(Session.Layout!=null&&Session.Layout.Views.TryGetValue(entity.view_id,out var definition))panel.GetComponent<RerunPanelChrome>()?.SetTitleVisible(definition.Titlebar);
                var documents=group.Where(part=>part.kind=="text_document").ToArray();
                if(documents.Length>1){panel.ApplyDocuments(documents.Select(part=>new DocumentSource(part.entity_idx,(string)part.Parameters["entity_path"]??"/",part.Parameters["document"]==null||part.Parameters["document"].Type==JTokenType.Null?null:RecordedDocument.Read(part.Parameters["document"]))));}
                else if(documents.Length==1){var document=documents[0].Parameters["document"];if(document==null||document.Type==JTokenType.Null)panel.ClearDocument();else panel.Apply(RecordedDocument.Read(document));}
                else if(entity.kind=="panel_diagnostic")panel.ShowDiagnostic((string)entity.Parameters["reason"]??UiLocalization.Text("Source unavailable"));
            }
        }
        async void RequestRecordedTextPage(uint viewId,ulong request,string severity,string search,RecordedLogRow token,bool before)
        {
            var session=Session;if(session==null||lifetime==null)return;var cancellation=lifetime.Token;
            try{await session.RequestTextLogsAsync(viewId,request,severity,search,before?token?.Cursor():null,before?null:token?.Cursor(),cancellation);}
            catch(OperationCanceledException){if(Session==session&&textPanels.TryGetValue(viewId,out var panel))panel.FinishRequest(request,true);}
            catch(Exception error){if(Session==session&&!cancellation.IsCancellationRequested){if(textPanels.TryGetValue(viewId,out var panel))panel.FinishRequest(request,false);Status=error.Message;}}
        }
        void UpdateRecordedTextPanels()
        {
            if(Session==null)return;int index=0;
            var official=textPanels.Values.OrderByDescending(p=>p.IsReadme).FirstOrDefault(p=>p.OverviewCandidate);
            official?.PresentOverview();
            foreach(var panel in textPanels.Values) {
                bool visible=(!panel.OverviewCandidate||panel==official)&&motion.Visibility!=WorkspaceVisibility.Hidden&&(WorkspacePanels==null||WorkspacePanels.VisibleViews.Contains(panel.ViewId));
                var canvas=panel.GetComponent<Canvas>();canvas.enabled=visible;
                var position=new Vector3(.6f,.25f+index*.32f,0);float scale=.000625f*theme.xrScale;
                if(WorkspacePanels!=null&&WorkspacePanels.TryGetViewRect(panel.ViewId,out var rect)){position=new Vector3((rect.center.x-.5f)*1.6f,.35f+(.5f-rect.center.y)*.9f,0);scale=Mathf.Min(rect.width*1.6f/RecordedTextPanelRenderer.PanelSize.x,rect.height*.9f/RecordedTextPanelRenderer.PanelSize.y)*.94f;}
                PanelMotion.ResolveSlot(motion,position,out var panelPosition,out var panelRotation);
                panel.GetComponent<PanelGrabAnchor>().ReservedSlot=panel==official;
                if(panel.IsReadme){var facing=Quaternion.Euler(0,motion.LayoutYaw,0);panelPosition=motion.transform.position+facing*Vector3.forward*.35f+Vector3.up*.65f;scale=.55f/(720*.75f);}
                var presentation=PanelMotion.Apply(panel.transform,motion,panelPosition,panelRotation,scale,motion.requested&&visible,index++);
                panel.GetComponent<CanvasGroup>().alpha=presentation.Opacity;canvas.enabled&=presentation.Visibility!=WorkspaceVisibility.Hidden;
            }
            // Refresh source-window log pages at most four times per second while
            // cursor moves. Explicit page/filter navigation remains immediate.
            if(Ready&&!stoppingRecovery&&lifetime!=null&&!lifetime.IsCancellationRequested&&Time.unscaledTimeAsDouble>=nextLogRefresh){nextLogRefresh=Time.unscaledTimeAsDouble+.25;
                foreach(var pair in logCursors.ToArray())if(textPanels.TryGetValue(pair.Key,out var panel)&&panel.Interactive&&(pair.Value!=Session.Timeline.Current.t||panel.RetryCanceledRequest)&&(!Session.IsLocal||!Loading&&!panel.RequestInFlight)){logCursors[pair.Key]=Session.Timeline.Current.t;panel.Request(null,false);}
            }
        }
    }
}
