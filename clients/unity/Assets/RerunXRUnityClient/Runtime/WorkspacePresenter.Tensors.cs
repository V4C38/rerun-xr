using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        public Material tensorMaterial;
        public TensorResidency TensorResources{get;private set;}
        public IEnumerable<TensorPanelRenderer> TensorPanels=>tensorPanels.Values;
        public int LastTensorUploadBytes{get;private set;}
        sealed class TensorPresentation {public SceneEntity Entity;public TensorParameters Parameters;public ulong Blob;}
        readonly Dictionary<PresentationKey,TensorPresentation> tensorRequested=new Dictionary<PresentationKey,TensorPresentation>(),tensorPending=new Dictionary<PresentationKey,TensorPresentation>();
        readonly Dictionary<PresentationKey,TensorPanelRenderer> tensorPanels=new Dictionary<PresentationKey,TensorPanelRenderer>();
        readonly HashSet<ulong> tensorFailed=new HashSet<ulong>();readonly Dictionary<ulong,string> tensorDiagnostics=new Dictionary<ulong,string>();
        long tensorRevision=-1;bool tensorPlaying;
        bool TensorsLoading=>tensorPending.Count>0;
        public IEnumerable<ulong> TensorRequiredIds=>tensorPanels.Values.Where(p=>p.Resource!=null).Select(p=>p.Resource.Tile.Header.BlobId).Concat(tensorPending.Values.Select(p=>p.Blob)).Distinct();
        void ResetTensors()
        {
            queuedTensorControls.Clear();desiredTensorControls.Clear();mriPendingCuts.Clear();mriEnabledCuts.Clear();mriResetSelections.Clear();mriSharedStyle.Clear();sendingTensorControl=false;
            foreach(var panel in tensorPanels.Values)Destroy(panel.gameObject);tensorPanels.Clear();tensorPending.Clear();tensorRequested.Clear();tensorFailed.Clear();tensorDiagnostics.Clear();TensorResources?.Clear();tensorRevision=-1;Session?.ReleasePresentationResources("tensor");
        }
        void CancelObsoleteTensors()
        {
            tensorPending.Clear();tensorFailed.Clear();
            foreach(var key in tensorPanels.Keys.ToArray()){if(!tensorRequested.TryGetValue(key,out var requested)){Destroy(tensorPanels[key].gameObject);tensorPanels.Remove(key);}}
            foreach(var pair in tensorRequested)if(!tensorPanels.TryGetValue(pair.Key,out var shown)||shown.Resource==null)tensorPending[pair.Key]=pair.Value;
            TensorResources?.Retain(TensorRequiredIds);
        }
        void CancelUnavailableTensor(ulong id)
        {
            if(TensorResources?.Get(id)!=null)return;tensorFailed.Add(id);foreach(var key in tensorPending.Keys.Where(k=>tensorPending[k].Blob==id).ToArray())tensorPending.Remove(key);tensorDiagnostics[id]="Tensor scalar resource unavailable; last completed slice retained";TensorResources?.Retain(TensorRequiredIds);
        }
        int ApplyTensors(IEnumerable<SceneEntity> entities,int allowance)
        {
            if(TensorResources==null)TensorResources=new TensorResidency();
            bool playing=Session.Timeline.Current.mode=="playing"||Session.Timeline.Current.mode=="follow_live";if(tensorPlaying&&!playing)CancelObsoleteTensors();tensorPlaying=playing;
            if(tensorRevision!=Session.PresentationSceneRevision||meshMembershipDirty){
                tensorRevision=Session.PresentationSceneRevision;tensorRequested.Clear();foreach(var entity in entities.Where(e=>e.kind=="tensor_panel")){if(entity.blob_ids.Length!=1)throw new InvalidOperationException("Tensor panel requires exactly one scalar resource");tensorRequested.Add(entity.Key,new TensorPresentation{Entity=entity,Parameters=new TensorParameters(entity.Parameters),Blob=entity.blob_ids[0]});}
                if(tensorRequested.Count>64)throw new InvalidOperationException("Tensor panel presentation bound exceeded");
                foreach(var key in tensorPanels.Keys.Where(k=>!tensorRequested.ContainsKey(k)).ToArray()){Destroy(tensorPanels[key].gameObject);tensorPanels.Remove(key);}
                foreach(var key in tensorPending.Keys.Where(k=>!tensorRequested.ContainsKey(k)).ToArray())tensorPending.Remove(key);
                tensorFailed.IntersectWith(tensorRequested.Values.Select(v=>v.Blob));foreach(var id in tensorDiagnostics.Keys.Where(id=>!tensorFailed.Contains(id)).ToArray())tensorDiagnostics.Remove(id);
                foreach(var pair in tensorRequested){
                    if(tensorFailed.Contains(pair.Value.Blob))continue;
                    if(tensorPanels.TryGetValue(pair.Key,out var panel)&&panel.Resource!=null&&panel.Resource.Tile.Header.BlobId==pair.Value.Blob){panel.SetPresentation(pair.Value.Entity,pair.Value.Parameters,panel.Resource);EnsureMriStyle(panel);tensorPending.Remove(pair.Key);continue;}
                    if(!playing||!tensorPending.TryGetValue(pair.Key,out var pending)||pending.Blob==pair.Value.Blob){tensorPending[pair.Key]=pair.Value;}
                }
            }
            TensorResources.Retain(TensorRequiredIds);
            foreach(var requested in tensorPending.Values){if(TensorResources.Get(requested.Blob)!=null)continue;var frame=Session.Blobs.Get(requested.Blob);if(frame==null)continue;var tile=new ScalarImageTile(frame);requested.Parameters.Validate(tile);if(!TensorResources.Admit(tile))tensorDiagnostics[requested.Blob]="Tensor GPU budget cannot retain current and pending scalar slices";}
            int uploaded=TensorResources.Pump(Math.Min(1024*1024,Math.Max(0,allowance)),motion.manipulating?.5:1.5);
            foreach(var pair in tensorPending.ToArray()){
                var resource=TensorResources.Get(pair.Value.Blob);if(resource==null)continue;
                if(!tensorPanels.TryGetValue(pair.Key,out var panel)){
                    var root=new GameObject("Tensor slice panel",typeof(Canvas),typeof(CanvasGroup));root.transform.SetParent(transform,false);panel=root.AddComponent<TensorPanelRenderer>();panel.Initialize(theme,labels.font,tensorMaterial);var sourceSession=Session;panel.ControlsRequested+=(key,controls)=>{if(Session==sourceSession)RequestTensorControls(key,controls);};panel.ResetSlicesRequested+=()=>{if(Session==sourceSession)ResetMriSlices(panel.Entity.entity_idx);};panel.SelectionRequested+=key=>SetSelection(key);tensorPanels.Add(pair.Key,panel);
                    PanelMotion.SetViewPersistenceKey(root.transform,pair.Key.ViewId,"tensor",null,"tensor:"+(string)Session.Recording?["store_id"]+":"+pair.Key);
                }
                panel.SetPresentation(pair.Value.Entity,pair.Value.Parameters,resource);EnsureMriStyle(panel);panel.SetSelected(SelectedEntity);tensorPending.Remove(pair.Key);tensorDiagnostics.Remove(pair.Value.Blob);
            }
            foreach(var pair in tensorRequested)if(!tensorFailed.Contains(pair.Value.Blob)&&!tensorPending.ContainsKey(pair.Key)&&(!tensorPanels.TryGetValue(pair.Key,out var panel)||panel.Resource==null||panel.Resource.Tile.Header.BlobId!=pair.Value.Blob))tensorPending[pair.Key]=pair.Value;
            TensorResources.Retain(TensorRequiredIds);Session.RetainPresentationResources("tensor",TensorRequiredIds);return uploaded;
        }
        readonly Dictionary<PresentationKey,JObject> queuedTensorControls=new Dictionary<PresentationKey,JObject>(),desiredTensorControls=new Dictionary<PresentationKey,JObject>();bool sendingTensorControl;
        readonly Dictionary<PresentationKey,JObject> mriPendingCuts=new Dictionary<PresentationKey,JObject>();
        readonly Dictionary<uint,int> mriEnabledCuts=new Dictionary<uint,int>();
        readonly Dictionary<uint,Dictionary<PresentationKey,JObject>> mriResetSelections=new Dictionary<uint,Dictionary<PresentationKey,JObject>>();
        readonly Dictionary<uint,JObject> mriSharedStyle=new Dictionary<uint,JObject>();
        static readonly string[] MriStyleFields={"colormap","gamma","filter","value_range"};
        bool IsMriPanel(TensorPanelRenderer panel)=>ActiveExampleId=="openneuro-mri"&&panel?.Entity!=null&&(string)panel.Entity.Parameters["source_component"]=="Volume3D:values";
        JObject DesiredTensorControls(TensorPanelRenderer panel)=>desiredTensorControls.TryGetValue(panel.Entity.Key,out var queued)?(JObject)queued.DeepClone():panel.Parameters.Controls();
        void QueueTensorControls(TensorPanelRenderer panel,JObject controls)
        {
            RememberRecoveryIntent("tensor",(string)panel.Entity.Parameters["entity_path"],panel.ViewId,controls);
            desiredTensorControls[panel.Entity.Key]=(JObject)controls.DeepClone();if(Session.SubscribedViews.Contains(panel.ViewId))queuedTensorControls[panel.Entity.Key]=(JObject)controls.DeepClone();
        }
        void EnsureMriStyle(TensorPanelRenderer panel)
        {
            if(!IsMriPanel(panel)||!mriSharedStyle.TryGetValue(panel.Entity.entity_idx,out var style))return;
            // Raw value_range is the effective data extent; canonical controls retain
            // null for automatic range. Compare requests to acknowledgements, not data.
            var accepted=panel.Parameters.Controls();if(MriStyleFields.All(field=>JToken.DeepEquals(accepted[field],style[field])))return;
            var controls=DesiredTensorControls(panel);foreach(var field in MriStyleFields)controls[field]=style[field]?.DeepClone();QueueTensorControls(panel,controls);if(!sendingTensorControl)SendTensorControls();
        }
        void RequestTensorControls(PresentationKey key,JObject controls)
        {
            if(!tensorPanels.TryGetValue(key,out var panel))return;
            if(IsMriPanel(panel)){
                var accepted=panel.Parameters.Controls();bool style=MriStyleFields.Any(field=>!JToken.DeepEquals(accepted[field],controls[field]));
                if(style){mriSharedStyle[panel.Entity.entity_idx]=new JObject(MriStyleFields.Select(field=>new JProperty(field,controls[field]?.DeepClone())));foreach(var sibling in tensorPanels.Values.Where(peer=>IsMriPanel(peer)&&peer.Entity.entity_idx==panel.Entity.entity_idx)){var desired=DesiredTensorControls(sibling);foreach(var field in MriStyleFields)desired[field]=controls[field]?.DeepClone();QueueTensorControls(sibling,desired);}}
                else{var desired=DesiredTensorControls(panel);desired["selection"]=controls["selection"].DeepClone();QueueTensorControls(panel,desired);mriPendingCuts[key]=(JObject)controls["selection"].DeepClone();mriResetSelections.Remove(panel.Entity.entity_idx);}
            }else QueueTensorControls(panel,controls);
            if(!sendingTensorControl)SendTensorControls();
        }
        void ResetMriSlices(uint entity)
        {
            var expected=new Dictionary<PresentationKey,JObject>();
            foreach(var panel in tensorPanels.Values.Where(peer=>IsMriPanel(peer)&&peer.Entity.entity_idx==entity)){
                var controls=DesiredTensorControls(panel);var selection=(JObject)controls["selection"];
                foreach(var dimension in ((JArray)selection["sliders"]).Values<int>())selection["indices"][dimension.ToString()]=panel.Parameters.Dimensions[dimension]["size"].Value<long>()/2;
                QueueTensorControls(panel,controls);expected[panel.Entity.Key]=(JObject)selection.DeepClone();mriPendingCuts.Remove(panel.Entity.Key);
            }
            if(expected.Count==0)return;mriResetSelections[entity]=expected;if(!sendingTensorControl)SendTensorControls();
        }
        async void SendTensorControls()
        {
            sendingTensorControl=true;var session=Session;var generation=session.SourceGeneration;var cancellation=lifetime?.Token??System.Threading.CancellationToken.None;
            try{while(queuedTensorControls.Count>0&&Session==session&&session.SourceGeneration==generation&&!cancellation.IsCancellationRequested){var controls=queuedTensorControls.Where(pair=>session.SubscribedViews.Contains(pair.Key.ViewId)).ToDictionary(pair=>pair.Key,pair=>(JObject)pair.Value.DeepClone());queuedTensorControls.Clear();if(controls.Count==0)continue;CancelObsoleteTensors();await session.SetTensorControlsBatchAsync(controls,cancellation);}}
            catch(OperationCanceledException){}catch(Exception error){if(Session==session&&!cancellation.IsCancellationRequested)Status=error.Message;}
            finally{if(Session==session&&session.SourceGeneration==generation)sendingTensorControl=false;}
        }
        void ObserveMriCuts()
        {
            // Match the same canonical controls used by requests. Presentation-only
            // source_width/source_height metadata must not prevent acknowledgement.
            foreach(var pending in mriPendingCuts.ToArray())if(tensorPanels.TryGetValue(pending.Key,out var panel)&&JToken.DeepEquals(panel.Parameters.Controls()["selection"],pending.Value)){
                int axis=((JArray)panel.Parameters.Selection["sliders"])[0].Value<int>();mriEnabledCuts.TryGetValue(panel.Entity.entity_idx,out var mask);mriEnabledCuts[panel.Entity.entity_idx]=mask|(1<<axis);mriPendingCuts.Remove(pending.Key);
            }
            foreach(var reset in mriResetSelections.ToArray())if(reset.Value.All(pair=>tensorPanels.TryGetValue(pair.Key,out var panel)&&JToken.DeepEquals(panel.Parameters.Controls()["selection"],pair.Value))){mriEnabledCuts.Remove(reset.Key);mriResetSelections.Remove(reset.Key);}
        }
        public VolumeSliceClip[] VolumeSourceCuts(PresentationKey volume)
        {
            if(ActiveExampleId!="openneuro-mri"||!mriEnabledCuts.TryGetValue(volume.EntityIndex,out var mask))return Array.Empty<VolumeSliceClip>();
            return tensorPanels.Values.Where(panel=>IsMriPanel(panel)&&panel.Entity.entity_idx==volume.EntityIndex&&panel.HasLayers)
                .Where(panel=>(mask&(1<<((JArray)panel.Parameters.Selection["sliders"])[0].Value<int>()))!=0)
                .Select(panel=>VolumeSliceClip.ForSourceDimension(((JArray)panel.Parameters.Selection["sliders"])[0].Value<int>(),panel.LayerIndex,panel.LayerCount)).ToArray();
        }
        internal TensorPanelRenderer VolumeLayers{get{var sources=Session?.Scene.Representations.Where(e=>e.kind=="volume").Select(e=>e.entity_idx).Distinct().ToArray();return sources==null?null:tensorPanels.Values.Where(panel=>panel.HasLayers&&sources.Contains(panel.Entity.entity_idx)).OrderBy(panel=>panel.ViewId).FirstOrDefault();}}
        float VolumeVisibleHeight(PresentationKey volume)
        {
            if(ActiveExampleId=="openneuro-mri")return 1;
            var layer=tensorPanels.Values.Where(panel=>panel.Entity.entity_idx==volume.EntityIndex&&panel.HasLayers).OrderBy(panel=>panel.ViewId).FirstOrDefault();
            return layer==null||layer.LayerCount<=1?1:layer.LayerIndex/(float)(layer.LayerCount-1);
        }
        void UpdateTensorPanels()
        {
            ObserveMriCuts();
            if(volumes!=null&&volumes.VisibleHeightFractionProvider==null)volumes.VisibleHeightFractionProvider=VolumeVisibleHeight;
            if(volumes!=null&&volumes.SourceSliceClipsProvider==null)volumes.SourceSliceClipsProvider=VolumeSourceCuts;
            int order=0;foreach(var panel in tensorPanels.Values.OrderBy(p=>p.ViewId)){
                bool visible=motion.Visibility!=WorkspaceVisibility.Hidden&&(WorkspacePanels==null||WorkspacePanels.VisibleViews.Contains(panel.ViewId));float scale=.000625f*theme.xrScale;var position=new Vector3(.4f,.35f,0);
                if(WorkspacePanels!=null&&WorkspacePanels.TryGetViewRect(panel.ViewId,out var rect)){visible&=rect.width>0&&rect.height>0;position=new Vector3((rect.center.x-.5f)*1.6f,.35f+(.5f-rect.center.y)*.9f,0);scale=Mathf.Min(rect.width*1.6f/720,rect.height*.9f/580)*.94f;}
                PanelMotion.ResolveSlot(motion,position,out var world,out var rotation);var animated=PanelMotion.Apply(panel.transform,motion,world,rotation,scale,visible,order++);PanelWindowController.PresentCanvas(panel.GetComponent<Canvas>(),animated);panel.GetComponent<CanvasGroup>().alpha=animated.Opacity;
            }
        }
    }
}
