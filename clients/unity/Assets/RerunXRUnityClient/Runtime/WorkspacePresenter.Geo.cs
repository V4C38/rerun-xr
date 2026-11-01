using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    public partial class WorkspacePresenter
    {
        public Shader geoFeatureShader;GeoFeatureBatchPool geoBatchPool;
        readonly Dictionary<uint,GeoMapPanelRenderer> geoPanels=new Dictionary<uint,GeoMapPanelRenderer>();
        public IEnumerable<GeoMapPanelRenderer> GeoPanels=>geoPanels.Values;public int GeoGraphicPoolCount=>geoBatchPool?.Allocated??0;public int GeoGraphicsLeased=>geoBatchPool?.Leased??0;
        sealed class GeoRequest{public uint View;public double[] Center;public double Zoom;public bool Reset;public ulong Id;}
        readonly Dictionary<uint,GeoRequest> pendingGeo=new Dictionary<uint,GeoRequest>();bool geoSending;ulong geoControl;float nextGeoSend;long geoRevision=-1,geoSceneRevision=-1,geoCancelSceneRevision;bool geoAwaitingSource;
        void ResetMaps(){foreach(var panel in geoPanels.Values)if(panel!=null){panel.ReleaseGeometry();Destroy(panel.gameObject);}geoPanels.Clear();geoBatchPool?.Dispose();geoBatchPool=null;pendingGeo.Clear();geoSending=false;geoRevision=geoSceneRevision=-1;geoAwaitingSource=false;Session?.ReleasePresentationResources("geo");}
        SceneEntity GeoForSource(PresentationKey key)=>Session?.Scene.Representations.FirstOrDefault(e=>e.kind=="geo"&&e.view_id==key.ViewId&&(e.Parameters["member_ids"]as Newtonsoft.Json.Linq.JArray)?.Any(id=>StrictJson.Unsigned64(id)==key.EntityIndex)==true);
        IEnumerable<ulong> GeoImageIds=>Session==null?Enumerable.Empty<ulong>():Session.Maps.RequiredBlobIds.Concat(geoPanels.Values.Where(p=>p.Data!=null).SelectMany(p=>p.Data.RequiredBlobIds)).Distinct();
        ulong QueueGeo(uint view,double[] center,double zoom,bool reset){RememberRecoveryIntent("map","",view,new Newtonsoft.Json.Linq.JObject{["center"]=new Newtonsoft.Json.Linq.JArray(center),["zoom"]=zoom,["reset"]=reset});if(!pendingGeo.ContainsKey(view)&&pendingGeo.Count>=8)throw new InvalidOperationException("Map control waiting-view admission is8");var id=checked(++geoControl);pendingGeo[view]=new GeoRequest{View=view,Center=center,Zoom=zoom,Reset=reset,Id=id};return id;}
        async void FlushGeo(){if(geoSending||pendingGeo.Count==0||Session==null||lifetime==null||Time.unscaledTime<nextGeoSend)return;var session=Session;var request=pendingGeo.OrderBy(p=>p.Value.Id).First().Value;pendingGeo.Remove(request.View);geoSending=true;nextGeoSend=Time.unscaledTime+.1f;try{await session.SetGeoViewportAsync(request.View,request.Center,request.Zoom,request.Id,request.Reset,lifetime.Token);}catch(OperationCanceledException){}catch(Exception error){if(Session==session)Status="Map: "+error.Message;}finally{if(Session==session)geoSending=false;}}
        void ApplyMaps(IEnumerable<SceneEntity> entities)
        {
            if(geoAwaitingSource){if(Session.SceneRevision<=geoCancelSceneRevision)return;geoAwaitingSource=false;}
            var parts=entities.Where(e=>e.kind=="geo").ToArray();var wanted=new HashSet<uint>(parts.Select(e=>e.view_id));if(wanted.Count!=parts.Length||wanted.Count>8)throw new InvalidOperationException("Map view admission exceeded");foreach(var id in geoPanels.Keys.Where(v=>!wanted.Contains(v)).ToArray()){geoPanels[id].ReleaseGeometry();Destroy(geoPanels[id].gameObject);geoPanels.Remove(id);pendingGeo.Remove(id);}
            bool changed=geoRevision!=Session.Maps.Revision||geoSceneRevision!=Session.SceneRevision||meshMembershipDirty;geoRevision=Session.Maps.Revision;geoSceneRevision=Session.SceneRevision;if(!changed)return;
            // Retire every superseded source epoch before renting any current batches.
            // This bounds the shared arena across views during asynchronous source delivery.
            foreach(var part in parts)if(geoPanels.TryGetValue(part.view_id,out var previous)&&previous.Data!=null&&previous.Data.FeatureRevision!=StrictJson.Unsigned64(part.Parameters["geo_revision"]))previous.Clear();
            foreach(var part in parts){var revision=StrictJson.Unsigned64(part.Parameters["geo_revision"]);if(!Session.Maps.TryGet(part.view_id,revision,out var data)){if(geoPanels.TryGetValue(part.view_id,out var old))old.Clear();continue;}
                if(!geoPanels.TryGetValue(part.view_id,out var panel)){if(geoFeatureShader==null)throw new InvalidOperationException("Geo feature shader missing from packaged scene");var go=new GameObject("Recorded geographic map",typeof(Canvas),typeof(CanvasGroup));go.transform.SetParent(transform,false);panel=go.AddComponent<GeoMapPanelRenderer>();geoBatchPool=geoBatchPool??new GeoFeatureBatchPool(transform,geoFeatureShader);panel.Initialize(theme,labels.font,geoFeatureShader,id=>images.Get(id)?.Texture,"Map",geoBatchPool);panel.ViewRequested=QueueGeo;geoPanels.Add(part.view_id,panel);PanelMotion.SetViewPersistenceKey(go.transform,part.view_id,"geo",legacyKey:"geo:"+(string)Session.Recording?["store_id"]+":"+part.view_id);}
                var title=(Session.Blueprint?["views"]as Newtonsoft.Json.Linq.JArray)?.FirstOrDefault(v=>(uint?)v["view_id"]==part.view_id)?["name"]?.ToString()??"Map";panel.Apply(data.VisibleSources(id=>WorkspacePanels==null||WorkspacePanels.SourceVisible(id)),title);
            }
            Session.RetainPresentationResources("geo",GeoImageIds);
        }
        void UpdateMaps(){FlushGeo();int order=0;foreach(var panel in geoPanels.Values.OrderBy(p=>p.ViewId)){bool visible=motion.Visibility!=WorkspaceVisibility.Hidden&&(WorkspacePanels==null||WorkspacePanels.VisibleViews.Contains(panel.ViewId));var offset=new Vector3(.4f,.35f,0);float scale=.000625f*theme.xrScale;if(WorkspacePanels!=null&&WorkspacePanels.TryGetViewRect(panel.ViewId,out var rect)){visible&=rect.width>0&&rect.height>0;offset=new Vector3((rect.center.x-.5f)*1.6f,.35f+(.5f-rect.center.y)*.9f,0);scale=Mathf.Min(rect.width*1.6f/GeoMapPanelRenderer.PanelSize.x,rect.height*.9f/GeoMapPanelRenderer.PanelSize.y)*.94f;}PanelMotion.ResolveSlot(motion,offset,out var position,out var rotation);var animation=PanelMotion.Apply(panel.transform,motion,position,rotation,scale,visible,order++);panel.GetComponent<Canvas>().enabled=animation.Visibility!=WorkspaceVisibility.Hidden;panel.GetComponent<CanvasGroup>().alpha=animation.Opacity;panel.RefreshTiles();}}
        void CancelMapPresentation(){geoAwaitingSource=true;geoCancelSceneRevision=Session?.SceneRevision??0;foreach(var panel in geoPanels.Values)panel.Clear();Session?.ReleasePresentationResources("geo");geoRevision=geoSceneRevision=-1;}
        public bool SubmitMapGesture(Ray left,Ray right,bool held){foreach(var panel in geoPanels.Values)if(panel.Gesture(left,right,held))return true;return false;}
    }
}
