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
            queuedTensorControl=null;queuedTensorSettings=null;sendingTensorControl=false;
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
                    if(tensorPanels.TryGetValue(pair.Key,out var panel)&&panel.Resource!=null&&panel.Resource.Tile.Header.BlobId==pair.Value.Blob){panel.SetPresentation(pair.Value.Entity,pair.Value.Parameters,panel.Resource);tensorPending.Remove(pair.Key);continue;}
                    if(!playing||!tensorPending.TryGetValue(pair.Key,out var pending)||pending.Blob==pair.Value.Blob){tensorPending[pair.Key]=pair.Value;}
                }
            }
            TensorResources.Retain(TensorRequiredIds);
            foreach(var requested in tensorPending.Values){if(TensorResources.Get(requested.Blob)!=null)continue;var frame=Session.Blobs.Get(requested.Blob);if(frame==null)continue;var tile=new ScalarImageTile(frame);requested.Parameters.Validate(tile);if(!TensorResources.Admit(tile))tensorDiagnostics[requested.Blob]="Tensor GPU budget cannot retain current and pending scalar slices";}
            int uploaded=TensorResources.Pump(Math.Min(1024*1024,Math.Max(0,allowance)),motion.manipulating?.5:1.5);
            foreach(var pair in tensorPending.ToArray()){
                var resource=TensorResources.Get(pair.Value.Blob);if(resource==null)continue;
                if(!tensorPanels.TryGetValue(pair.Key,out var panel)){
                    var root=new GameObject("Tensor slice panel",typeof(Canvas),typeof(CanvasGroup));root.transform.SetParent(transform,false);panel=root.AddComponent<TensorPanelRenderer>();panel.Initialize(theme,labels.font,tensorMaterial);var sourceSession=Session;panel.ControlsRequested+=(key,controls)=>{if(Session==sourceSession)RequestTensorControls(key,controls);};panel.SelectionRequested+=key=>SetSelection(key);tensorPanels.Add(pair.Key,panel);
                    PanelMotion.SetViewPersistenceKey(root.transform,pair.Key.ViewId,"tensor",null,"tensor:"+(string)Session.Recording?["store_id"]+":"+pair.Key);
                }
                panel.SetPresentation(pair.Value.Entity,pair.Value.Parameters,resource);panel.SetSelected(SelectedEntity);tensorPending.Remove(pair.Key);tensorDiagnostics.Remove(pair.Value.Blob);
            }
            foreach(var pair in tensorRequested)if(!tensorFailed.Contains(pair.Value.Blob)&&!tensorPending.ContainsKey(pair.Key)&&(!tensorPanels.TryGetValue(pair.Key,out var panel)||panel.Resource==null||panel.Resource.Tile.Header.BlobId!=pair.Value.Blob))tensorPending[pair.Key]=pair.Value;
            TensorResources.Retain(TensorRequiredIds);Session.RetainPresentationResources("tensor",TensorRequiredIds);return uploaded;
        }
        PresentationKey? queuedTensorControl;JObject queuedTensorSettings;bool sendingTensorControl;
        void RequestTensorControls(PresentationKey key,JObject controls)
        {
            RememberRecoveryIntent("tensor",(string)Session?.Scene.Representations.FirstOrDefault(e=>e.Key.Equals(key)&&e.kind=="tensor_panel")?.Parameters["entity_path"],key.ViewId,controls);
            queuedTensorControl=key;queuedTensorSettings=(JObject)controls.DeepClone();if(!sendingTensorControl)SendTensorControls();
        }
        async void SendTensorControls()
        {
            sendingTensorControl=true;var session=Session;var cancellation=lifetime?.Token??System.Threading.CancellationToken.None;
            try{while(queuedTensorControl.HasValue&&Session==session&&!cancellation.IsCancellationRequested){var key=queuedTensorControl.Value;var controls=queuedTensorSettings;queuedTensorControl=null;queuedTensorSettings=null;CancelObsoleteTensors();await session.SetTensorControlsAsync(key,controls,cancellation);}}
            catch(OperationCanceledException){}catch(Exception error){if(Session==session&&!cancellation.IsCancellationRequested)Status=error.Message;}
            finally{if(Session==session)sendingTensorControl=false;}
        }
        internal TensorPanelRenderer VolumeLayers{get{var sources=Session?.Scene.Representations.Where(e=>e.kind=="volume").Select(e=>e.entity_idx).Distinct().ToArray();return sources==null?null:tensorPanels.Values.Where(panel=>panel.HasLayers&&sources.Contains(panel.Entity.entity_idx)).OrderBy(panel=>panel.ViewId).FirstOrDefault();}}
        float VolumeVisibleHeight(PresentationKey volume)
        {
            var layer=tensorPanels.Values.Where(panel=>panel.Entity.entity_idx==volume.EntityIndex&&panel.HasLayers).OrderBy(panel=>panel.ViewId).FirstOrDefault();
            return layer==null||layer.LayerCount<=1?1:layer.LayerIndex/(float)(layer.LayerCount-1);
        }
        void UpdateTensorPanels()
        {
            if(volumes!=null&&volumes.VisibleHeightFractionProvider==null)volumes.VisibleHeightFractionProvider=VolumeVisibleHeight;
            int order=0;foreach(var panel in tensorPanels.Values.OrderBy(p=>p.ViewId)){
                bool visible=motion.Visibility!=WorkspaceVisibility.Hidden&&(WorkspacePanels==null||WorkspacePanels.VisibleViews.Contains(panel.ViewId));float scale=.000625f*theme.xrScale;var position=new Vector3(.4f,.35f,0);
                if(WorkspacePanels!=null&&WorkspacePanels.TryGetViewRect(panel.ViewId,out var rect)){visible&=rect.width>0&&rect.height>0;position=new Vector3((rect.center.x-.5f)*1.6f,.35f+(.5f-rect.center.y)*.9f,0);scale=Mathf.Min(rect.width*1.6f/720,rect.height*.9f/580)*.94f;}
                PanelMotion.ResolveSlot(motion,position,out var world,out var rotation);var animated=PanelMotion.Apply(panel.transform,motion,world,rotation,scale,visible,order++);panel.GetComponent<Canvas>().enabled=animated.Visibility!=WorkspaceVisibility.Hidden;panel.GetComponent<CanvasGroup>().alpha=animated.Opacity;
            }
        }
    }
}
