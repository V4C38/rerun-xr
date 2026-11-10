using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    public sealed partial class SpatialViewPresentation
    {
        Camera lookCamera;RenderTexture lookTarget;Canvas lookCanvas;CanvasGroup lookGroup;RerunPanelChrome lookChrome;RawImage lookPixels;
        uint lookSceneView;
        PresentationKey? lookSource;string lookPath,lookStore,lookTimeline;bool cameraPass;
        public bool LookingThrough=>lookSource.HasValue;
        public bool LookInteractive=>lookCanvas!=null&&lookCanvas.enabled&&lookGroup.alpha>=.8f;
        public uint LookSceneView=>lookSceneView;
        public string LookThroughCameraPath=>cameraPass?lookPath:null;
        public string LookCameraPath=>lookPath;
        public Camera LookCamera=>lookCamera;
        public RenderTexture LookTarget=>lookTarget;
        public RerunPanelChrome LookChrome=>lookChrome;
        public PresentationKey? LookSource=>lookSource;
        public void OpenLookThrough(PresentationKey key,string cameraPath)
        {
            if(owner?.Session==null)return;
            // One fixed-size target regardless of camera resolution or source count.
            if(lookCanvas==null){
                var root=new GameObject("Look through camera",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));root.transform.SetParent(transform,false);
                lookCanvas=root.GetComponent<Canvas>();lookCanvas.renderMode=RenderMode.WorldSpace;lookGroup=root.GetComponent<CanvasGroup>();
                lookChrome=root.AddComponent<RerunPanelChrome>();lookChrome.Initialize(owner.theme,PanelIcon.Spatial,UiLocalization.Text("Look through camera"),new Vector2(640,480));lookChrome.Metadata.text=UiLocalization.Text("Close camera");
                var pixels=new GameObject("Calibrated scene",typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));pixels.transform.SetParent(root.transform,false);lookPixels=pixels.GetComponent<RawImage>();lookPixels.raycastTarget=false;
                lookTarget=new RenderTexture(Width,Height,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear){name="Calibrated camera view",antiAliasing=1,useMipMap=false,autoGenerateMips=false};lookTarget.Create();lookPixels.texture=lookTarget;
                var cameraObject=new GameObject("Calibrated source camera",typeof(Camera));cameraObject.transform.SetParent(transform,false);lookCamera=cameraObject.GetComponent<Camera>();lookCamera.enabled=false;lookCamera.cullingMask=1<<OffscreenLayer;lookCamera.clearFlags=CameraClearFlags.SolidColor;lookCamera.backgroundColor=owner.theme.dataWell.linear;lookCamera.allowHDR=false;lookCamera.allowMSAA=false;
            }
            lookSceneView=views.Where(pair=>pair.Value.Entities.Any(entity=>(string)entity.Parameters["entity_path"]==cameraPath)).Select(pair=>pair.Key).DefaultIfEmpty(hero??0).First();
            lookSource=key;lookPath=cameraPath;lookStore=(string)owner.Session.Recording?["store_id"];lookTimeline=owner.Session.Timeline.Current.timeline;
            lookChrome.Title.text="Camera: "+cameraPath;lookCanvas.enabled=false;
        }
        public void CloseLookThrough()
        {
            lookSource=null;lookPath=lookStore=lookTimeline=null;
            if(lookCanvas!=null)Destroy(lookCanvas.gameObject);if(lookCamera!=null)Destroy(lookCamera.gameObject);if(lookTarget!=null){lookTarget.Release();Destroy(lookTarget);}
            lookCanvas=null;lookCamera=null;lookTarget=null;lookChrome=null;lookPixels=null;
        }
        public static Matrix4x4 CameraMatrix(CameraProjection calibration,Matrix4x4 scene,out Matrix4x4 projection)
        {
            const float near=.01f,far=1000;
            var k=calibration.Intrinsics;var size=calibration.Resolution;
            projection=Matrix4x4.zero;projection.m00=2*k[0]/size[0];projection.m02=1-2*k[2]/size[0];projection.m11=2*k[1]/size[1];projection.m12=2*k[3]/size[1]-1;projection.m22=-(far+near)/(far-near);projection.m23=-2*far*near/(far-near);projection.m32=-1;
            return Matrix4x4.Scale(new Vector3(1,-1,-1))*RoboticsMeshRenderer.Matrix(Array.ConvertAll(calibration.RootFromRdf,value=>(double)value)).inverse*scene.inverse;
        }
        void RenderLookThrough()
        {
            if(!lookSource.HasValue||owner?.Session==null)return;
            var session=owner.Session;var key=lookSource.Value;
            if((string)session.Recording?["store_id"]!=lookStore||session.Timeline.Current.timeline!=lookTimeline||!session.Scene.Representations.Any(entity=>entity.Key.Equals(key))||owner.WorkspacePanels?.SourceVisible(key.EntityIndex)==false||owner.WorkspacePanels!=null&&!owner.WorkspacePanels.VisibleViews.Contains(key.ViewId)){CloseLookThrough();return;}
            if(!owner.Ready||owner.Loading||!owner.motion.ContentReady){lookCanvas.enabled=false;return;}
            var pinhole=session.Scene.Pinholes.OfType<JObject>().FirstOrDefault(value=>(string)value["entity_path"]==lookPath);
            CameraProjection calibration;
            try{calibration=CameraProjection.Read(pinhole?["projection"]);}catch(System.IO.InvalidDataException error){owner.CameraUnavailable(error.Message);CloseLookThrough();return;}
            PanelMotion.ResolveSlot(owner.motion,new Vector3(0,.48f,-.15f),out var position,out var rotation);
            var animation=PanelMotion.Apply(lookCanvas.transform,owner.motion,position,rotation,.001f*owner.theme.xrScale,owner.motion.requested,0);
            lookCanvas.enabled=animation.Visibility!=WorkspaceVisibility.Hidden;lookGroup.alpha=animation.Opacity;
            if(!lookCanvas.enabled)return;
            var area=lookChrome.ContentRect;var aspect=calibration.Resolution[0]/calibration.Resolution[1];var size=area.size;
            if(size.x/size.y>aspect)size.x=size.y*aspect;else size.y=size.x/aspect;
            lookPixels.rectTransform.anchoredPosition=area.center;lookPixels.rectTransform.sizeDelta=size;
            // Keep all shared source geometry in its normal workspace basis. Only this
            // monoscopic panel camera changes; headset pose, room and workspace stay put.
            cameraPass=true;current=lookSceneView;
            try{
                var scene=SceneMatrixFor(lookSceneView);var matrix=CameraMatrix(calibration,scene,out var projection);
                var world=scene*RoboticsMeshRenderer.Matrix(Array.ConvertAll(calibration.RootFromRdf,value=>(double)value));var origin=world.MultiplyPoint3x4(Vector3.zero);var forward=world.MultiplyVector(Vector3.forward);var up=-world.MultiplyVector(Vector3.up);
                lookCamera.transform.SetPositionAndRotation(origin,Quaternion.LookRotation(forward,up));lookCamera.nearClipPlane=.01f;lookCamera.farClipPlane=1000;lookCamera.worldToCameraMatrix=matrix;lookCamera.projectionMatrix=projection;lookCamera.targetTexture=lookTarget;
                owner.depths.RenderPass();owner.volumes?.RenderPass();owner.splats?.RenderPass();owner.points.RenderPass();owner.lines.RenderPass();owner.meshes.RenderPass();owner.instances.RenderPass();owner.grids.RenderPass();owner.voxels.RenderPass();owner.labels.RenderPass();owner.GoalMarker?.RenderPass();lookCamera.Render();
            }
            finally{current=null;cameraPass=false;lookCamera.targetTexture=null;owner.labels.RenderPass();}
        }
        public bool LookRaycastDistance(Ray ray,out float distance)
        {
            distance=0;if(lookCanvas==null||!lookCanvas.enabled||lookGroup.alpha<.8f)return false;
            var root=lookCanvas.transform;if(!new Plane(root.forward,root.position).Raycast(ray,out distance)||distance<0||distance>5)return false;
            return root.GetComponent<RectTransform>().rect.Contains((Vector2)root.InverseTransformPoint(ray.GetPoint(distance)));
        }
        public bool LookNearSurface(Vector3 tip,out Ray ray,out float distance)
        {
            ray=default;distance=float.PositiveInfinity;if(lookCanvas==null||!lookCanvas.enabled)return false;var root=lookCanvas.transform;distance=Mathf.Abs(Vector3.Dot(tip-root.position,root.forward));if(distance>.012f||!root.GetComponent<RectTransform>().rect.Contains((Vector2)root.InverseTransformPoint(tip)))return false;ray=new Ray(tip-root.forward*.1f,root.forward);return true;
        }
        public bool LookCloseHit(Ray ray){if(!LookRaycastDistance(ray,out var distance))return false;var local=(Vector2)lookCanvas.transform.InverseTransformPoint(ray.GetPoint(distance));return lookChrome.TitleRect.Contains(local)&&local.x>170;}
        public void LookPointer(Ray ray,bool pressed)
        {
            if(!pressed||!LookRaycastDistance(ray,out var distance))return;
            var local=(Vector2)lookCanvas.transform.InverseTransformPoint(ray.GetPoint(distance));
            if(lookChrome.TitleRect.Contains(local)&&local.x>170)CloseLookThrough();
        }
    }
}
