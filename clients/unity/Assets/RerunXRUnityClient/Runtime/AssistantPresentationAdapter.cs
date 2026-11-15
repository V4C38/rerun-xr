using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Client.Assistant;
using RerunXR.Client.Connectivity;
using UnityEngine;

namespace RerunXR.Presentation
{
    internal sealed class AssistantBoundSource {public uint Entity;public string Path,Label;}
    /// <summary>Trusted visual-action adapter and acknowledged referent groups. Never owns application focus state.</summary>
    internal sealed class AssistantPresentationAdapter:IAssistantPresentationActions,IDisposable
    {
        readonly WorkspacePresenter owner;readonly NarratorCoordinator narrator;readonly AssistantMemory memory;
        readonly IReadOnlyDictionary<string,AssistantBoundSource> sources;readonly AssistantArtifactRegistry artifacts;
        readonly AssistantSeekRegistry seeks;
        readonly Dictionary<string,AssistantMemoryItem[]> pendingGroups=new Dictionary<string,AssistantMemoryItem[]>(StringComparer.Ordinal);
        readonly Dictionary<string,string> regionLabels=new Dictionary<string,string>(StringComparer.Ordinal);
        readonly Dictionary<string,string> regionViews=new Dictionary<string,string>(StringComparer.Ordinal);
        readonly List<AssistantMemoryItem> displayedRegions=new List<AssistantMemoryItem>();
        string sourceGroupMemoryId;
        string plotArtifactRef,plotViewId,pathArtifactRef,pathViewId;
        public AssistantPresentationAdapter(WorkspacePresenter owner,NarratorCoordinator narrator,AssistantMemory memory,IReadOnlyDictionary<string,AssistantBoundSource> sources,AssistantArtifactRegistry artifacts,AssistantSeekRegistry seeks)
        {this.owner=owner;this.narrator=narrator;this.memory=memory;this.sources=sources;this.artifacts=artifacts;this.seeks=seeks;owner.AssistantHighlightGroupRemoved+=SourceGroupRemoved;}
        void SourceGroupRemoved(){if(sourceGroupMemoryId!=null)memory.InvalidateCurrentGroup(sourceGroupMemoryId);sourceGroupMemoryId=null;}
        public void Dispose(){if(owner!=null)owner.AssistantHighlightGroupRemoved-=SourceGroupRemoved;}
        public string RegionLabel(string reference)=>regionLabels.TryGetValue(reference,out var label)?label:UiLocalization.Text("Inferred anatomy");
        public void Reset()
        {pendingGroups.Clear();regionLabels.Clear();regionViews.Clear();displayedRegions.Clear();plotArtifactRef=plotViewId=pathArtifactRef=pathViewId=null;owner.ClearAssistantDataPlots();owner.ClearAssistantHighlightGroup();owner.ClearAssistantRegions();owner.ClearAssistantWorldPaths();}
        public JToken DecorateResult(AssistantToolContext context,string name,JObject arguments,JToken result)
        {
            if(result is not JObject data)return result;
            if(name=="xr_recording_guide")return DecorateRecordingGuide(data);
            if(name=="xr_anatomy_regions"||name=="xr_catalog"||name=="xr_search"||name=="xr_inspect")
            {
                AssistantServiceClient.ValidateBinding(data,context.Snapshot.Recording);
                var rows=(data["regions"] as JArray??data["inferred_regions"] as JArray??new JArray()).OfType<JObject>();
                if(data["inferred_region"] is JObject inspected)rows=rows.Concat(new[]{inspected});
                foreach(var row in rows)if(row["ref"]?.Type==JTokenType.String&&row["label"]?.Type==JTokenType.String)regionLabels[(string)row["ref"]]=(string)row["label"];
            }
            if((name=="xr_highlight_group"||name=="xr_highlight_region")&&(bool?)data["presented"]==true&&data["action_id"]?.Type==JTokenType.String)
            {
                string action=(string)data["action_id"];
                if(pendingGroups.TryGetValue(action,out var group)&&memory.RememberPresentedGroup(context.Snapshot,action,action,group))
                {
                    pendingGroups.Remove(action);var displayed=(JObject)data.DeepClone();displayed["group_id"]=action;
                    if(name=="xr_highlight_group")sourceGroupMemoryId=action;
                    displayed["items"]=new JArray(group.Select(item=>new JObject{["ref"]=item.Target.Id,["label"]=item.Target.Label,["number"]=item.Number,["color"]=item.ColorName}));
                    if(name=="xr_highlight_region"){displayed["review_status"]="unreviewed_model_inference";displayed["approximate_display_geometry"]=true;}
                    return displayed;
                }
            }
            var captured=artifacts.Capture(name,result,context.Snapshot.Recording);
            if(captured["artifact_ref"]?.Type==JTokenType.String&&context.Snapshot.Recording!=null)memory.RememberEvidence(context.Snapshot.Recording,(string)captured["artifact_ref"],"Source-bound "+name+" result on "+context.Snapshot.Recording.Timeline);
            return seeks.CaptureQuery(name,captured,context.Snapshot.Recording);
        }
        JObject DecorateRecordingGuide(JObject guide)
        {
            var result=(JObject)guide.DeepClone();var states=new Dictionary<string,JObject>(StringComparer.Ordinal);
            foreach(var topic in (result["topics"] as JArray??new JArray()).OfType<JObject>()){
                var refs=(topic["evidence_refs"] as JArray??new JArray()).Values<string>().Where(reference=>reference!=null&&sources.ContainsKey(reference)).ToArray();
                foreach(string reference in refs)if(!states.ContainsKey(reference))states[reference]=owner.AssistantDescribeSource(sources[reference].Entity);
                var actionable=refs.Where(reference=>(bool?)states[reference]["actionable"]==true).ToArray();
                topic["visibility_requests"]=new JArray(actionable.Select(reference=>new JObject{["tool"]="xr_set_source_visibility",["arguments"]=new JObject{["ref"]=reference,["visible"]=true}}));
                var visuals=new JArray((topic["visualizations"] as JArray??new JArray()).OfType<JObject>().Where(row=>(string)row["tool"]=="xr_show_plot").Select(row=>row.DeepClone()));
                var presented=actionable.Where(reference=>(bool?)states[reference]["source_content_presented"]==true).ToArray();
                var candidates=(presented.Length>0?presented:actionable).OrderBy(reference=>(states[reference]["current_representation_kinds"] as JArray)?.Values<string>().Any(kind=>kind=="points"||kind=="depth")==true?0:1).Take(3).ToArray();
                if(candidates.Length==1)visuals.Insert(0,new JObject{["tool"]="xr_highlight_source",["arguments"]=new JObject{["ref"]=candidates[0]},["requires_presented_source"]=true});
                else if(candidates.Length>1)visuals.Insert(0,new JObject{["tool"]="xr_highlight_group",["arguments"]=new JObject{["refs"]=new JArray(candidates)},["requires_presented_sources"]=true});
                topic["visualizations"]=visuals;
                topic["runtime_sources"]=new JArray(refs.Select(reference=>new JObject{["ref"]=reference,["state"]=states[reference].DeepClone()}));
            }
            result["visualization_discovery"]="Current source-bound renderer descriptors, including later temporal content and instances, supersede initial checkpoint snapshots. An indexed reference with no current representation has unknown/unavailable content at this cursor; no missing payload or geometry is synthesized. Applied filtering does not prove presentation.";
            return result;
        }
        public async Task<PresentationReceipt> ExecuteAsync(AssistantToolContext context,AssistantPresentationRequest request,CancellationToken cancellation)
        {
            if(!context.IsCurrent)throw new OperationCanceledException(cancellation);
            bool shown=false;JObject evidence=null;
            if(request.Kind==AssistantPresentationKind.SetSourceVisibility)
            {
                if(request.Reference==null||!request.Visible.HasValue||!sources.TryGetValue(request.Reference,out var source)||!owner.AssistantCanSetSourceVisibility(source.Entity))throw new NotSupportedException("Source is not an actionable member of the active recording");
                if(!context.TryRegisterAction(request.ActionId))throw new OperationCanceledException(cancellation);
                bool wanted=request.Visible.Value;owner.WorkspacePanels.SetSourceVisible(source.Entity,wanted);
                bool applied=owner.WorkspacePanels.SourceVisible(source.Entity)==wanted;
                if(!applied)throw new InvalidOperationException("Source visibility owner did not admit the change");
                if(!wanted||owner.AssistantSourceVisibilityMayPresent)shown=await owner.AssistantWaitForSourcePresentation(source.Entity,wanted,()=>context.IsCurrent&&owner.AssistantCanSetSourceVisibility(source.Entity)&&owner.WorkspacePanels.SourceVisible(source.Entity)==wanted,cancellation);
                evidence=new JObject{["source_ref"]=request.Reference,["visibility_requested"]=wanted,["visibility_applied"]=applied,["source_content_presented"]=wanted&&shown,["separately_closed_views_preserved"]=true,["rendering_note"]=shown?null:"Visibility filter applied; source rendering is not confirmed in the current view",["recording"]=context.Snapshot.Recording?.ToJson()};
                return new PresentationReceipt(request.ActionId,context.Stamp,shown?PresentationStatus.Presented:PresentationStatus.Applied,evidence:evidence);
            }
            else if(request.Kind==AssistantPresentationKind.ClearHighlights)
            {
                if(!context.TryFocus(new AssistantFocus("idle","Narrator",AssistantTargetKind.Idle))||!context.TryRegisterAction(request.ActionId))throw new OperationCanceledException(cancellation);
                memory.InvalidateCurrentGroup();pendingGroups.Clear();regionViews.Clear();displayedRegions.Clear();sourceGroupMemoryId=null;pathArtifactRef=pathViewId=null;
                bool admitted=owner.ClearAssistantHighlights(out var clearId);
                if(admitted)shown=await owner.AssistantWaitForFrame(()=>owner.AssistantHighlightsCleared(clearId),()=>context.IsCurrent,cancellation);
                evidence=new JObject{["cleared"]=new JArray("assistant_regions","assistant_source_groups","assistant_paths"),["plots_retained"]=true,["original_recording_unchanged"]=true};
            }
            else if((request.Kind==AssistantPresentationKind.FocusSource||request.Kind==AssistantPresentationKind.HighlightSource)&&request.Reference!=null&&(request.Reference==plotArtifactRef||request.Reference==pathArtifactRef))
            {
                bool plot=request.Reference==plotArtifactRef;string view=plot?plotViewId:pathViewId;
                if(plot?!owner.AssistantDataPlotPresented(view):!owner.AssistantWorldPathPresented(view))throw new NotSupportedException("Derived view is not currently presented");
                var focus=new AssistantFocus(request.Reference,plot?UiLocalization.Text("Recording plot"):UiLocalization.Text("Recorded path"),plot?AssistantTargetKind.Ui:AssistantTargetKind.Entity,evidenceId:request.Reference);
                if(!context.TryFocus(focus)||!context.TryRegisterAction(request.ActionId))throw new OperationCanceledException(cancellation);
                shown=await owner.AssistantWaitForFrame(()=>plot?owner.AssistantDataPlotPresented(view):owner.AssistantWorldPathPresented(view),()=>context.IsCurrent,cancellation);
            }
            else if((request.Kind==AssistantPresentationKind.FocusSource||request.Kind==AssistantPresentationKind.HighlightSource)&&request.Reference!=null&&regionViews.TryGetValue(request.Reference,out var existingView))
            {
                var item=displayedRegions.First(value=>value.Target.Id==request.Reference);
                if(!context.TryFocus(item.Target)||!context.TryRegisterAction(request.ActionId))throw new OperationCanceledException(cancellation);
                shown=await owner.AssistantWaitForFrame(()=>owner.AssistantRegionPresented(existingView),()=>context.IsCurrent,cancellation);
            }
            else if(request.Kind==AssistantPresentationKind.HighlightRegion)
            {
                if(request.Reference==null||!artifacts.TryGet(request.Reference,out var regionData)||context.Snapshot.Recording==null)throw new NotSupportedException("No registered inferred region artifact");
                AssistantServiceClient.ValidateBinding(regionData,context.Snapshot.Recording);
                var geometry=regionData["geometry"] as JObject;string regionRef=(string)regionData["region_ref"];
                if(geometry==null||(string)geometry["coordinate_space"]!="recording_root"||(string)geometry["units"]!="mm"||(string)geometry["voxel_center_convention"]!="recorded_normalized_texture_centers"||(string)geometry["review_status"]!="unreviewed_model_inference"||(bool?)geometry["approximate_display_geometry"]!=true||string.IsNullOrWhiteSpace(regionRef))throw new NotSupportedException("Unsupported region provenance");
                if(regionViews.TryGetValue(regionRef,out var priorView))
                {
                    var prior=displayedRegions.First(item=>item.Target.Id==regionRef);
                    if(!context.TryFocus(prior.Target)||!context.TryRegisterAction(request.ActionId))throw new OperationCanceledException(cancellation);
                    shown=await owner.AssistantWaitForFrame(()=>owner.AssistantRegionPresented(priorView),()=>context.IsCurrent,cancellation);
                    if(shown)pendingGroups[request.ActionId]=displayedRegions.ToArray();
                    return new PresentationReceipt(request.ActionId,context.Stamp,shown?PresentationStatus.Presented:PresentationStatus.Failed);
                }
                if(displayedRegions.Count>=6)throw new NotSupportedException("Inferred region display limit");
                var source=sources.Values.FirstOrDefault(value=>value.Path==(string)geometry["source_entity_path"]);
                if(source==null||!owner.TryAssistantPresentationKey(source.Entity,source.Path,out _))throw new NotSupportedException("Original volume is not visible");
                AssistantServiceClient.ValidateBinding(new JObject{["binding"]=new JObject{["source_sha256"]=geometry["source_sha256"],["replay_manifest_sha256"]=geometry["replay_manifest_sha256"],["store_id"]=geometry["store_id"]},["semantic_revision"]=regionData["semantic_revision"]},context.Snapshot.Recording);
                var vertices=new List<Vector3>();var triangles=new List<int>();
                if(geometry["vertices"] is not JArray positions||positions.Count<3||positions.Count>10000||geometry["triangles"] is not JArray faces||faces.Count>10000)throw new NotSupportedException("Invalid bounded display surface");
                foreach(var value in positions){if(value is not JArray p||p.Count!=3)throw new NotSupportedException("Invalid region vertex");vertices.Add(new Vector3((float)(double)p[0],(float)(double)p[1],(float)(double)p[2]));}
                foreach(var value in faces){if(value is not JArray face||face.Count!=3||face.Any(index=>index.Type!=JTokenType.Integer))throw new NotSupportedException("Invalid region face");foreach(var index in face)triangles.Add((int)index);}
                int number=displayedRegions.Count+1;string[] names={"blue","orange","green","red","purple","teal"};Color[] colors={new Color32(80,160,255,255),new Color32(255,173,75,255),new Color32(97,210,140,255),new Color32(255,105,120,255),new Color32(185,145,255,255),new Color32(75,205,205,255)};
                string label=regionLabels.TryGetValue(regionRef,out var knownLabel)?knownLabel:UiLocalization.Text("Inferred anatomy");
                var focus=new AssistantFocus(regionRef,label,AssistantTargetKind.Region,evidenceId:request.Reference);
                if(!context.TryFocus(focus)||!context.TryRegisterAction(request.ActionId))throw new OperationCanceledException(cancellation);
                bool admitted=owner.ShowAssistantRegion(regionRef,source.Entity,vertices,triangles,colors[number-1],out var viewId,number.ToString(CultureInfo.InvariantCulture)+". "+label);
                try
                {
                    if(admitted)
                    {
                        narrator.SetAnchor(regionRef,()=>owner.TryAssistantRegionBounds(viewId,out var bounds)?bounds.center:owner.view.transform.position+owner.view.transform.forward);
                        shown=await owner.AssistantWaitForFrame(()=>owner.AssistantRegionPresented(viewId),()=>context.IsCurrent,cancellation);
                    }
                    if(shown){regionViews[regionRef]=viewId;displayedRegions.Add(new AssistantMemoryItem(focus,number,names[number-1]));pendingGroups[request.ActionId]=displayedRegions.ToArray();}
                }
                finally{if(!shown&&viewId!=null)owner.RemoveAssistantRegion(viewId);}
            }
            else if(request.Kind==AssistantPresentationKind.HighlightGroup)
            {
                var groupSources=new List<AssistantBoundSource>();var groupItems=new List<AssistantMemoryItem>();
                string[] names={"blue","orange","green","red","purple","teal"};
                Color[] colors={new Color32(80,160,255,255),new Color32(255,173,75,255),new Color32(97,210,140,255),new Color32(255,105,120,255),new Color32(185,145,255,255),new Color32(75,205,205,255)};
                for(int i=0;i<request.References.Count;i++)
                {
                    string reference=request.References[i];
                    if(!sources.TryGetValue(reference,out var source)||!owner.TryAssistantPresentationKey(source.Entity,source.Path,out _))throw new NotSupportedException("Group contains an unavailable original source");
                    if(!await owner.AssistantWaitForSourcePresentation(source.Entity,true,()=>context.IsCurrent,cancellation))throw new NotSupportedException("Group source has no completed visible primitive or graphic");
                    groupSources.Add(source);groupItems.Add(new AssistantMemoryItem(new AssistantFocus(reference,source.Label,AssistantTargetKind.Entity,evidenceId:reference),i+1,names[i]));
                }
                if(groupSources.Count==0||!context.TryFocus(groupItems[0].Target)||!context.TryRegisterAction(request.ActionId))throw new OperationCanceledException(cancellation);
                var first=groupSources[0];narrator.SetAnchor(groupItems[0].Target.Id,()=>owner.TryAssistantPresentedSource(first.Entity,out var bounds,out _)?bounds.center:owner.view.transform.position+owner.view.transform.forward);
                string[] viewIds;bool admitted;
                try{admitted=owner.ShowAssistantHighlightGroup(groupSources.Select(s=>s.Entity).ToArray(),groupItems.Select(i=>i.Target.Label).ToArray(),colors.Take(groupItems.Count).ToArray(),out viewIds);}
                catch{owner.ClearAssistantHighlightGroup();throw;}
                try{if(admitted)shown=await owner.AssistantWaitForFrame(()=>owner.AssistantHighlightGroupPresented(viewIds),()=>context.IsCurrent,cancellation);if(shown)pendingGroups[request.ActionId]=groupItems.ToArray();}
                finally{if(!shown&&viewIds!=null)owner.ClearAssistantHighlightGroup(viewIds);}
            }
            else if(request.Kind==AssistantPresentationKind.FocusSource||request.Kind==AssistantPresentationKind.HighlightSource)
            {
                if(request.Reference==null||!sources.TryGetValue(request.Reference,out var source)||!owner.TryAssistantPresentationKey(source.Entity,source.Path,out var key))throw new NotSupportedException("Original source is not available at this cursor");
                if(!await owner.AssistantWaitForSourcePresentation(source.Entity,true,()=>context.IsCurrent,cancellation)||!owner.TryAssistantPresentedSource(source.Entity,out var bounds,out var sourceProof))throw new NotSupportedException("Original source has no completed visible primitive or graphic");
                evidence=sourceProof;
                if(request.Kind==AssistantPresentationKind.HighlightSource&&!owner.AssistantBoundsInView(bounds))throw new NotSupportedException("Source is outside the current view; focus it before highlighting");
                var focus=new AssistantFocus(request.Reference,source.Label,AssistantTargetKind.Entity,evidenceId:request.Reference);
                narrator.SetAnchor(focus.Id,()=>owner.TryAssistantPresentedSource(source.Entity,out var current,out _)?current.center:bounds.center);
                if(!context.TryFocus(focus)||!context.TryRegisterAction(request.ActionId))throw new OperationCanceledException(cancellation);
                owner.SetSelection(key); // Narrator focus never recenters or independently moves the recording.
                shown=await owner.AssistantWaitForFrame(()=>owner.Ready&&owner.SelectedEntity.HasValue&&owner.SelectedEntity.Value.Equals(key)&&owner.WorkspacePanels.SourceVisible(source.Entity)&&owner.TryAssistantPresentedSource(source.Entity,out var presentedBounds,out _)&&owner.AssistantBoundsInView(presentedBounds),()=>context.IsCurrent,cancellation);
            }
            else if(request.Kind==AssistantPresentationKind.ShowPlot)
            {
                if(request.Reference==null||!artifacts.TryGet(request.Reference,out var data)||context.Snapshot.Recording==null)throw new NotSupportedException("No suitable registered plot artifact");var projection=AssistantPlotProjection.Create(data,context.Snapshot.Recording);
                var focus=new AssistantFocus(request.Reference,UiLocalization.Text("Recording plot"),AssistantTargetKind.Ui,evidenceId:request.Reference);
                if(!context.TryFocus(focus)||!context.TryRegisterAction(request.ActionId))throw new OperationCanceledException(cancellation);
                bool admitted=owner.ShowAssistantDataPlot(UiLocalization.Text("Recording evidence"),projection.XLabel,projection.YLabel,projection.Points.Select(p=>new Vector2((float)p.X,(float)p.Y)).ToArray(),projection.Points.Select(p=>p.BreakBefore).ToArray(),out var viewId);
                try
                {
                    if(admitted){narrator.SetAnchor(focus.Id,()=>owner.TryAssistantDataPlotBounds(viewId,out var bounds)?bounds.center:owner.view.transform.position+owner.view.transform.forward);shown=await owner.AssistantWaitForFrame(()=>owner.AssistantDataPlotPresented(viewId),()=>context.IsCurrent,cancellation);}
                    if(shown){plotArtifactRef=request.Reference;plotViewId=viewId;}
                }
                finally{if(!shown&&viewId!=null)owner.ClearAssistantDataPlots(viewId);}
            }
            else if(request.Kind==AssistantPresentationKind.ShowPath)
            {
                if(request.Reference==null||!artifacts.TryGet(request.Reference,out var pathData)||context.Snapshot.Recording==null)throw new NotSupportedException("No verified original-pose artifact");
                var projection=AssistantPathProjection.Create(pathData,context.Snapshot.Recording);uint hero=owner.points.SpatialViews?.HeroView??0;
                evidence=new JObject{["render_mode"]="xray_overlay",["coordinate_space"]="recording_root",["source_units"]=pathData["units"],["interpretation_limit"]="Recorded positions shown through scene geometry; this display does not establish collision or obstruction."};
                var entity=owner.Session.Scene.Representations.FirstOrDefault(value=>value.view_id==hero);if(entity==null)throw new NotSupportedException("Original path view is not available");var viewContext=ViewContext.Read(entity.Parameters);
                if(!projection.MatchesView(hero,viewContext.Origin,viewContext.ViewFromRoot))throw new NotSupportedException("Original path does not match the active recording root/view");
                var positions=projection.Points.Select(value=>new Vector3((float)value.X,(float)value.Y,(float)value.Z)).ToArray();var focus=new AssistantFocus(request.Reference,UiLocalization.Text("Recorded path"),AssistantTargetKind.Entity,evidenceId:request.Reference);
                if(!context.TryFocus(focus)||!context.TryRegisterAction(request.ActionId))throw new OperationCanceledException(cancellation);
                narrator.SetAnchor(focus.Id,()=>owner.points.SceneMatrixFor(projection.SourceViewId).MultiplyPoint3x4(positions[positions.Length-1]));
                bool admitted=owner.ShowAssistantWorldPath(positions,projection.Breaks,UiLocalization.Text("Recorded path"),out var viewId);
                try{if(admitted)shown=await owner.AssistantWaitForFrame(()=>owner.AssistantWorldPathPresented(viewId),()=>context.IsCurrent,cancellation);if(shown){pathArtifactRef=request.Reference;pathViewId=viewId;}}
                finally{if(!shown&&viewId!=null)owner.ClearAssistantWorldPaths(viewId);}
            }
            else
            {
                if(!context.TryRegisterAction(request.ActionId))throw new OperationCanceledException(cancellation);
                if(request.Kind==AssistantPresentationKind.Seek)
                {
                    if(request.Reference==null||context.Snapshot.Recording==null||!seeks.TryResolve(request.Reference,context.Snapshot.Recording,out var reference))throw new NotSupportedException("No registered observed or explicitly requested time on this clock");
                    shown=await owner.AssistantSeekExact(reference.Recording.Timeline,reference.Time,()=>context.IsCurrent,cancellation);
                    bool preview=owner.Session?.IsLocal==true&&owner.AssistantPlaybackComplete!=true;
                    evidence=new JObject{["navigation_confirmed"]=shown,["timeline"]=reference.Recording.Timeline,["requested_time"]=reference.Time.ToString(CultureInfo.InvariantCulture),["presented_query_cursor"]=owner.TimelinePresentedCursor?.ToString(CultureInfo.InvariantCulture),["source_payload_exact"]=false,["source_sample_time"]=null,["resolution"]=preview?"prepared_preview_latest_at":"latest_at_source_sample_time_unavailable",["limitation"]="Cursor navigation does not prove that an exact original event frame was displayed. Source payload sample time is unavailable."};
                }
                else if(request.Kind==AssistantPresentationKind.SetPlayback)shown=await owner.AssistantSetPlayback(request.Playing.Value,request.Speed.Value,()=>context.IsCurrent,cancellation);
            }
            return new PresentationReceipt(request.ActionId,context.Stamp,shown?PresentationStatus.Presented:PresentationStatus.Failed,shown?null:"Presentation did not complete for the current intent",evidence);
        }
    }
}
