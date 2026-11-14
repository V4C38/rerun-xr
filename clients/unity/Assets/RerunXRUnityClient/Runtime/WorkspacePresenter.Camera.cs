using System;
using System.Linq;
using System.IO;
using System.Globalization;
using System.Collections.Generic;
using UnityEngine;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        readonly Dictionary<PresentationKey,LineRenderer> cameraMarkers=new Dictionary<PresentationKey,LineRenderer>();
        readonly Dictionary<PresentationKey,double> cameraMarkerStarted=new Dictionary<PresentationKey,double>();
        readonly Dictionary<PresentationKey,int> cameraMarkerSeen=new Dictionary<PresentationKey,int>();
        Material cameraMarkerMaterial;MaterialPropertyBlock cameraMarkerProperties;Transform cameraMarkerRoot;RerunXR.Client.RerunXRSession cameraMarkerSession;
        internal void UpdateCameraMarkers(){
            if(!ReferenceEquals(cameraMarkerSession,Session)){if(cameraMarkerRoot!=null)Destroy(cameraMarkerRoot.gameObject);cameraMarkers.Clear();cameraMarkerStarted.Clear();cameraMarkerSeen.Clear();cameraMarkerRoot=null;cameraMarkerMaterial=null;cameraMarkerSession=Session;}
            foreach(var ring in cameraMarkers.Values)if(ring!=null)ring.enabled=false;
            if(Session==null||!Ready||!motion.ContentReady||motion.OpeningHeld||motion.Visibility==WorkspaceVisibility.Hidden)return;
            foreach(var entity in Session.Scene.Representations){
                if((string)entity.Parameters["role"]!="pinhole_frustum"||!points.Allows(entity.view_id)||WorkspacePanels?.SourceVisible(entity.entity_idx)==false||WorkspacePanels!=null&&!WorkspacePanels.VisibleViews.Contains(entity.view_id)||!entity.blob_ids.Any(id=>lines.Visible.Contains(id)))continue;
                var path=(string)entity.Parameters["entity_path"];
                var pinhole=Session.Scene.Pinholes.OfType<JObject>().FirstOrDefault(value=>(string)value["entity_path"]==path);
                if(pinhole==null)continue;
                CameraProjection calibration;try{calibration=CameraProjection.Read(pinhole["projection"]);}catch(InvalidDataException){continue;}
                var matrix=points.SceneMatrixFor(entity.view_id)*RoboticsMeshRenderer.Matrix(Array.ConvertAll(calibration.RootFromRdf,value=>(double)value));
                var center=matrix.MultiplyPoint3x4(Vector3.zero);if(view.WorldToViewportPoint(center).z<=view.nearClipPlane)continue;
                if(!cameraMarkers.TryGetValue(entity.Key,out var ring)){
                    if(cameraMarkers.Count>=32)continue;
                    if(cameraMarkerRoot==null){var root=new GameObject("Recorded camera highlights");root.transform.SetParent(transform,false);cameraMarkerRoot=root.transform;cameraMarkerMaterial=new Material(Resources.Load<Shader>("WorkspaceDataStroke"));cameraMarkerMaterial.SetInt("_ZTest",(int)UnityEngine.Rendering.CompareFunction.Always);root.AddComponent<OwnedUiMaterial>().Value=cameraMarkerMaterial;}
                    var node=new GameObject("Camera highlight "+path);node.transform.SetParent(cameraMarkerRoot,false);ring=node.AddComponent<LineRenderer>();ring.sharedMaterial=cameraMarkerMaterial;ring.useWorldSpace=true;ring.positionCount=65;ring.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;ring.receiveShadows=false;cameraMarkers.Add(entity.Key,ring);
                }
                if(!cameraMarkerSeen.TryGetValue(entity.Key,out var seen)||seen<Time.frameCount-1)cameraMarkerStarted[entity.Key]=PresentationTime.Seconds;cameraMarkerSeen[entity.Key]=Time.frameCount;int segments=Mathf.Max(2,Mathf.CeilToInt(65*Mathf.Clamp01((float)(PresentationTime.Seconds-cameraMarkerStarted[entity.Key])/.5f)));ring.positionCount=segments;
                var distance=Vector3.Distance(view.transform.position,center);float reveal=Mathf.Clamp01(motion.transform.localScale.x/Mathf.Max(.000001f,motion.targetScale));float radius=Mathf.Clamp(distance*.006f,.003f,.0125f)*reveal;
                cameraMarkerProperties??=new MaterialPropertyBlock();points.BindCircleClip(cameraMarkerProperties);ring.SetPropertyBlock(cameraMarkerProperties);
                ring.enabled=reveal>.01f;ring.startWidth=ring.endWidth=Mathf.Clamp(distance*.0013f,.001f,.003f);var color=theme.selection;color.a=motion.Opacity*reveal;ring.startColor=ring.endColor=color;
                for(int i=0;i<segments;i++){float a=i/64f*Mathf.PI*2;ring.SetPosition(i,center+(view.transform.right*Mathf.Cos(a)+view.transform.up*Mathf.Sin(a))*radius);}
            }
        }
        public bool TryCameraHighlight(out Vector3 center)=>TryCameraHighlight(out center,out _);
        internal bool TryCameraHighlight(out Vector3 center,out uint sourceView){
            center=default;sourceView=0;if(Session==null||!Ready)return false;
            foreach(var entity in Session.Scene.Representations){
                if((string)entity.Parameters["role"]!="pinhole_frustum"||!points.Allows(entity.view_id))continue;
                var pinhole=SourceCamera(entity.Key);if(pinhole==null)continue;
                try{var calibration=CameraProjection.Read(pinhole["projection"]);var matrix=points.SceneMatrixFor(entity.view_id)*RoboticsMeshRenderer.Matrix(Array.ConvertAll(calibration.RootFromRdf,value=>(double)value));center=matrix.MultiplyPoint3x4(Vector3.zero);sourceView=entity.view_id;return true;}catch(InvalidDataException){continue;}
            }return false;
        }
        JObject SourceCamera(PresentationKey key)
        {
            var entity=Session?.Scene.Representations.FirstOrDefault(value=>value.Key.Equals(key));if(entity==null)return null;
            var path=(string)entity.Parameters["camera_path"]??(string)entity.Parameters["entity_path"];
            return Session.Scene.Pinholes.OfType<JObject>().FirstOrDefault(value=>value["entity_path"]?.Type==JTokenType.String&&((string)value["entity_path"]==path||(value["image_entity_idx"] is JArray linked&&linked.Count<=1024&&linked.Any(id=>id.Type==JTokenType.Integer&&uint.TryParse(id.ToString(),NumberStyles.None,CultureInfo.InvariantCulture,out var index)&&index==key.EntityIndex))));
        }
        internal void CameraUnavailable(string reason){Status="Camera view unavailable: "+reason;}
        public bool CameraAvailable(PresentationKey key)=>SourceCamera(key)!=null;
        public void LookThroughCamera(PresentationKey key)
        {
            if(Session==null||!Ready||Loading)return;
            var entity=Session.Scene.Representations.FirstOrDefault(value=>value.Key.Equals(key));
            if(entity==null||WorkspacePanels?.SourceVisible(key.EntityIndex)==false)return;
            var path=(string)entity.Parameters["camera_path"]??(string)entity.Parameters["entity_path"];
            var pinhole=SourceCamera(key);
            if(pinhole!=null)path=(string)pinhole["entity_path"];
            try{
                if(pinhole==null)throw new InvalidDataException("No delivered calibrated pinhole for this source");
                CameraProjection.Read(pinhole["projection"]);
                points.SpatialViews?.OpenLookThrough(key,path);
                SetSelection(key);
            }
            catch(InvalidDataException error){Status="Camera view unavailable: "+error.Message;}
        }
    }
}
