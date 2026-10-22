using System;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        public ComputeShader pickShader;
        public PickPass picking;
        public SelectionPanelRenderer SelectionPanel{get;private set;}
        /// <summary>Raised only after the server validates the resolved source,
        /// view and origin. Write-back adapters remain separate capability owners.</summary>
        public event Action<PickResult> PickResolved;
        long pickingEpoch,pickInputGeneration;ulong rateSerial;bool suppressSourceInspection;PickResult awaitingHit;string inspectedClass;
        public SourceSelection SelectedSource=>SelectionPanel?.Selection;
        void InitializePicking()
        {
            var root=new GameObject("Selection inspector",typeof(RectTransform));root.transform.SetParent(panelMotion.transform,false);SelectionPanel=root.AddComponent<SelectionPanelRenderer>();SelectionPanel.Initialize(motion,theme);SelectionPanel.RateStepRequested+=ChangeEntityRate;SelectionPanel.InheritRequested+=()=>SetEntityRate(null);SelectionPanel.ClassRequested+=ChangeInspectionClass;SelectionPanel.TransformSourceRequested+=InspectTransformSource;
            if(pickShader==null||!SystemInfo.supportsComputeShaders||!SystemInfo.supportsAsyncGPUReadback){Status="GPU geometry picking is unavailable on this graphics device";return;}
            if(picking==null)picking=gameObject.AddComponent<PickPass>();picking.shader=pickShader;picking.points=points;picking.depths=depths;picking.lines=lines;picking.instances=instances;picking.meshes=meshes;picking.voxels=voxels;picking.images=images;
            picking.Initialize();picking.Completed+=ResolvePick;picking.HoverCompleted+=ResolvePointHover;picking.HoverMissed+=ClearPointHover;picking.Missed+=_=>SetSelection(null);picking.Failed+=reason=>{Status=reason;SelectionPanel.SetPending(false);};picking.StateChanged+=()=>{dirty=true;RetainPickResources();};
        }
        void ConfigurePicking(RerunXRSession session)
        {
            session.SelectionReceived+=source=>{if(Session!=session)return;suppressSourceInspection=true;try{SetSelection(source.Key);}finally{suppressSourceInspection=false;}inspectedClass=source.Rate?.Class;SelectionPanel?.Present(source);if(awaitingHit!=null&&awaitingHit.RequestId==source.RequestId){var hit=awaitingHit;awaitingHit=null;PickResolved?.Invoke(hit);}};
            session.EntityRateReceived+=(id,entity,rate)=>{if(Session==session&&id==rateSerial&&SelectionPanel?.Selection?.Key.EntityIndex==entity){SelectionPanel.SetRate(rate);InspectSelectedSource(inspectedClass);}};
            session.SelectionControlRejected+=(code,id,reason)=>{if(Session!=session)return;if(code=="rate_request_failed"&&id==rateSerial)SelectionPanel?.SetPending(false);if(code=="selection_request_failed"&&awaitingHit?.RequestId==id)awaitingHit=null;Status=reason;};
        }
        public void CancelPickInput(){ClearPointHover();pickInputGeneration++;picking?.Cancel();awaitingHit=null;Session?.InvalidatePendingSelection();}
        void ResetPicking(){ClearPointHover();pickingEpoch++;awaitingHit=null;rateSerial=0;inspectedClass=null;picking?.Clear();SelectionPanel?.ResetScene();Session?.RetainPresentationResources("picking",Array.Empty<ulong>());}
        void RetainPickResources(){Session?.RetainPresentationResources("picking",picking!=null?picking.RetainedBlobIdsForEpoch(pickingEpoch):Array.Empty<ulong>());}
        public ulong RequestScenePick(Ray pointerRay)
        {
            if(!Ready||picking==null||Session==null||!motion.Interactive||motion.manipulating)return 0;
            uint id=points.SpatialViews?.HeroView??0;var ray=pointerRay;
            if(points.SpatialViews!=null&&points.SpatialViews.TryPickRay(pointerRay,out var panelView,out var mappedRay)){id=panelView;ray=mappedRay;}
            return RequestPickForView(id,ray);
        }
        public ulong RequestPickForView(uint viewId,Ray renderRay)
        {
            var session=Session;if(session==null||!Ready||picking==null)return 0;var representation=session.Scene.Representations.FirstOrDefault(entity=>entity.view_id==viewId&&WorkspacePanels.SourceVisible(entity.entity_idx));if(representation==null)return 0;
            if(!session.Scene.SelectionOffer.HasValue){Status="This scene exceeds offered-selection metadata bounds or did not negotiate picking";return 0;}
            var context=ViewContext.Read(representation.Parameters);var epoch=pickingEpoch;var generation=pickInputGeneration;var time=session.Scene.Cursor??session.Timeline.Current.t;var request=session.ReserveSelectionRequestId();SelectionPanel?.ResetScene();awaitingHit=null;
            return picking.RequestPick(viewId,context.Origin,RoboticsMeshRenderer.Matrix(context.ViewFromRoot),renderRay,time,()=>Session==session&&pickingEpoch==epoch&&pickInputGeneration==generation&&!pendingTime.HasValue&&motion.requested&&!motion.manipulating,request,epoch,session.Scene.SelectionOffer.Value);
        }
        async void ResolvePick(PickResult result)
        {
            var session=Session;if(session==null||lifetime==null)return;awaitingHit=result;
            try{await session.SelectAsync(result,lifetime.Token);}catch(OperationCanceledException){}catch(Exception error){if(Session==session){awaitingHit=null;Status=error.Message;}}
        }
        void SourceSelectionChanged(PresentationKey? key)
        {
            if(suppressSourceInspection)return;CancelPickInput();
            SelectionPanel?.ResetScene();if(!key.HasValue)return;inspectedClass=null;InspectSelectedSource(null);
        }
        async void InspectSelectedSource(string rateClass)
        {
            var session=Session;if(session==null||!Ready||lifetime==null||!SelectedEntity.HasValue||(session.Hello?["extensions"]as JArray)?.Values<string>().Contains("selection")!=true)return;
            var key=SelectedEntity.Value;var map=GeoForSource(key);var source=session.Scene.Representations.FirstOrDefault(entity=>entity.Key.Equals(key));var path=(string)source?.Parameters["entity_path"];
            if(source==null){bool grouped=map!=null||session.Scene.Representations.Any(entity=>entity.view_id==key.ViewId&&(entity.Parameters["transform_sources"] as JArray)?.Any(item=>item["entity_idx"]!=null&&StrictJson.Unsigned64(item["entity_idx"])==key.EntityIndex)==true)||session.Scene.Representations.Any(entity=>entity.view_id==key.ViewId&&((entity.kind=="graph"&&new[]{"nodes","edges"}.Any(field=>(entity.Parameters["graph"]?[field]as JArray)?.Any(item=>item["entity_idx"]!=null&&StrictJson.Unsigned64(item["entity_idx"])==key.EntityIndex)==true))||((entity.kind=="states"||entity.kind=="bars")&&new[]{"groups","charts"}.Any(field=>(entity.Parameters["categorical"]?[field]as JArray)?.Any(item=>item["entity_idx"]!=null&&StrictJson.Unsigned64(item["entity_idx"])==key.EntityIndex)==true))));
                if(grouped)path=(session.Recording?["entities"]as JArray)?.FirstOrDefault(item=>item["entity_idx"]!=null&&StrictJson.Unsigned64(item["entity_idx"])==key.EntityIndex)?["path"]?.Value<string>();
                else {source=session.Scene.Representations.FirstOrDefault(entity=>entity.entity_idx==key.EntityIndex);path=(string)source?.Parameters["entity_path"];}}
            if(path==null)return;
            try{await session.InspectAsync(session.ReserveSelectionRequestId(),source?.Key??key,path,session.Scene.Cursor??session.Timeline.Current.t,lifetime.Token,rateClass);}catch(OperationCanceledException){}catch(Exception error){if(Session==session){Status=error.Message;SelectionPanel?.SetPending(false);}}
        }
        async void InspectTransformSource(uint entity,string path) {
            var session=Session;var selected=SelectionPanel?.Selection;if(session==null||selected==null||lifetime==null)return;
            SelectionPanel.SetPending(true);inspectedClass="transforms";
            try{await session.InspectAsync(session.ReserveSelectionRequestId(),new PresentationKey(selected.Key.ViewId,entity),path,session.Scene.Cursor??session.Timeline.Current.t,lifetime.Token,"transforms");}catch(OperationCanceledException){}catch(Exception error){if(Session==session){Status=error.Message;SelectionPanel.SetPending(false);}}
        }
        void ChangeInspectionClass(string name){inspectedClass=name;SelectionPanel?.SetPending(true);InspectSelectedSource(name);}
        public void ChangeEntityRate(int direction)
        {
            var rate=SelectionPanel?.CurrentRate;if(rate==null||Session==null)return;var next=(uint)Mathf.Clamp((int)(rate.Desired??rate.ClassCap)+(direction<0?-1:1),Mathf.CeilToInt((float)Session.Scene.MinimumRate),30);SetEntityRate(next);
        }
        public async void SetEntityRate(uint? hz)
        {
            var session=Session;var source=SelectionPanel?.Selection;if(session==null||source?.Rate==null||lifetime==null)return;SelectionPanel.SetPending(true);
            RememberRecoveryIntent("entity_rate",source.Path,null,new JObject{["class"]=source.Rate.Class,["hz"]=hz.HasValue?new JValue(hz.Value):JValue.CreateNull()});
            try{await session.SetEntityRateAsync(++rateSerial,source.Key.EntityIndex,source.Rate.Class,hz,lifetime.Token);}catch(OperationCanceledException){}catch(Exception error){if(Session==session){SelectionPanel.SetPending(false);Status=error.Message;}}
        }
    }
}
