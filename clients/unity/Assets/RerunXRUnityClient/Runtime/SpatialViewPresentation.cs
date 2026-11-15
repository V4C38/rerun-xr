using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// <summary>Bounded view presentations share source buffers. Each offscreen pass completes
    /// before shared indirect arguments are reused, then the normal hero pass is submitted.</summary>
    [DefaultExecutionOrder(-1000)]
    public sealed partial class SpatialViewPresentation : MonoBehaviour
    {
        public const int OffscreenLayer=31,MaximumViews=8,Width=512,Height=384;
        sealed class View
        {
            public BlueprintView Definition;public uint? FocusedSource;public ViewContext Context;public SceneEntity[] Entities;
            public Canvas Canvas;public CanvasGroup Group;public RawImage Pixels;public RerunPanelChrome Chrome;
            public RenderTexture Target;public Vector3 GridCenter;public Matrix4x4 FitFromView=Matrix4x4.identity; public Matrix4x4 Matrix,GridMatrix;public MaterialPropertyBlock Properties=new MaterialPropertyBlock();
        }
        readonly Dictionary<uint,View> views=new Dictionary<uint,View>();
        readonly Dictionary<uint,ViewContext> contexts=new Dictionary<uint,ViewContext>();
        WorkspacePresenter owner;Camera renderCamera;BlueprintLayout layout;uint? hero,current;
        Mesh grid;Material gridMaterial,backgroundMaterial;
        enum GeometryPass { Hero,RecordedView,LookThrough }
        bool heroPrepared;
        int heroPreparedFrame=-1;
        public bool SubmittingGeometry {get;private set;}
        public WorkspaceCircleClipSnapshot SubmissionClip {get;private set;}
        public Camera CurrentCamera=>cameraPass?lookCamera:Offscreen?renderCamera:owner?.points.view;
        public bool Offscreen=>current.HasValue;
        public uint? HeroView=>hero;
        public int TargetCount=>views.Values.Count(view=>view.Target!=null)+(lookTarget!=null?1:0);
        public long TargetBytes=>TargetCount*(long)Width*Height*8;
        public int CompletedPasses{get;private set;}
        public bool TryTarget(uint viewId,out RenderTexture target){target=views.TryGetValue(viewId,out var view)?view.Target:null;return target!=null;}
        public void Initialize(WorkspacePresenter presenter){owner=presenter;}
        void OnEnable(){RenderPipelineManager.beginCameraRendering+=BeginCamera;RenderPipelineManager.endCameraRendering+=EndCamera;Camera.onPreCull+=BeforeBuiltinCamera;Camera.onPostRender+=AfterBuiltinCamera;}
        void OnDisable(){RenderPipelineManager.beginCameraRendering-=BeginCamera;RenderPipelineManager.endCameraRendering-=EndCamera;Camera.onPreCull-=BeforeBuiltinCamera;Camera.onPostRender-=AfterBuiltinCamera;heroPrepared=false;}
        void BeginCamera(ScriptableRenderContext context,Camera camera){PrepareHero(camera);}
        void EndCamera(ScriptableRenderContext context,Camera camera){FinishHero(camera);}
        void BeforeBuiltinCamera(Camera camera){if(GraphicsSettings.currentRenderPipeline==null)PrepareHero(camera);}
        void AfterBuiltinCamera(Camera camera){if(GraphicsSettings.currentRenderPipeline==null)FinishHero(camera);}
        void PrepareHero(Camera camera)
        {
            if(owner==null||camera!=owner.view||Offscreen||heroPrepared&&heroPreparedFrame==Time.frameCount)return;
            owner.RenderSpatialPresentation();
        }
        void FinishHero(Camera camera){if(owner!=null&&camera==owner.view)heroPrepared=false;}
        /// <summary>Submit the hero at its final presentation pose. Manual captures and
        /// the production camera callback use this same operation, once per camera render.</summary>
        public void SubmitHero()
        {
            if(owner==null||owner.motion==null||Offscreen||heroPrepared&&heroPreparedFrame==Time.frameCount)return;
            heroPrepared=true;heroPreparedFrame=Time.frameCount;
            if(owner.motion.OpeningHeld||!owner.motion.ContentReady){owner.volumes?.LowResolutionDraws.Clear();return;}
            SubmitGeometry(hero??0,owner.view,GeometryPass.Hero);
        }
        void SubmitGeometry(uint viewId,Camera camera,GeometryPass pass)
        {
            SubmissionClip=Offscreen?default:owner.SpatialPresentation?.PresentedClip??default;
            SubmittingGeometry=true;
            try{
                if(pass==GeometryPass.Hero)owner.UpdateCameraMarkers();
                owner.depths?.RenderPass();owner.volumes?.RenderPass();owner.splats?.RenderPass();owner.points?.RenderPass();owner.lines?.RenderPass();owner.meshes?.RenderPass();owner.instances?.RenderPass();owner.grids?.RenderPass();owner.voxels?.RenderPass();
                // Calibrated look-through deliberately excludes its own image plane;
                // it also must not consume an HMD pick queued for the same hero view ID.
                if(pass!=GeometryPass.LookThrough){owner.images?.RenderSpatialPass();owner.videos?.RenderSpatialPass();}
                owner.labels?.RenderPass();owner.GoalMarker?.RenderPass();
                if(pass==GeometryPass.Hero)owner.selection?.RenderPass();
                if(pass!=GeometryPass.LookThrough)owner.picking?.RenderPreparedView(viewId,camera);
            }finally{SubmittingGeometry=false;}
        }
        public void SetScene(BlueprintLayout value,IEnumerable<SceneEntity> entities)
        {
            layout=value;contexts.Clear();var list=entities.ToArray();
            foreach(var entity in list){var context=ViewContext.Read(entity.Parameters);if(!context.Recorded)continue;if(contexts.TryGetValue(entity.view_id,out var old)&&(!old.ViewFromRoot.SequenceEqual(context.ViewFromRoot)||old.Coordinates!=context.Coordinates||old.Origin!=context.Origin))throw new InvalidDataException("Inconsistent origin within one recorded spatial view");contexts[entity.view_id]=context;}
            var active=value?.Recorded==true?value.Resolve().Keys.Where(id=>value.Views[id].Class=="Spatial3D"&&value.Views[id].Reason==null).OrderBy(id=>id).ToArray():Array.Empty<uint>();
            if(active.Length>MaximumViews)throw new InvalidDataException("Too many active recorded spatial views");
            hero=active.Length==0?(uint?)null:active[0];
            owner.MapBase?.SetRecordedStyle(hero.HasValue?new RecordedViewStyle(value.Views[hero.Value].Settings):(RecordedViewStyle?)null);
            foreach(var id in views.Keys.Except(active).ToArray()){Dispose(views[id]);views.Remove(id);}
            foreach(var id in active){if(!views.TryGetValue(id,out var view)){view=new View();views.Add(id,view);}view.Definition=value.Views[id];contexts.TryGetValue(id,out view.Context);view.Entities=list.Where(entity=>entity.view_id==id).ToArray();if(view.FocusedSource.HasValue&&!view.Entities.Any(entity=>entity.entity_idx==view.FocusedSource.Value))view.FocusedSource=null;if(id==hero){DisposePanel(view);continue;}EnsurePanel(view);view.Chrome.SetTitleVisible(view.Definition.Titlebar);}
        }
        /// <summary>Map a physical recorded-3D data-well hit through its actual
        /// render camera. Title bars retain their existing panel-grab behavior.</summary>
        public bool TryPickRay(Ray pointer,out uint viewId,out Ray ray)
        {
            viewId=0;ray=default;float nearest=float.PositiveInfinity;if(renderCamera==null)return false;
            foreach(var pair in views){var view=pair.Value;if(view.Canvas==null||!view.Canvas.enabled||view.Group.alpha<.8f||view.Pixels==null)continue;var root=view.Pixels.rectTransform;var plane=new Plane(root.forward,root.position);if(!plane.Raycast(pointer,out var distance)||distance<0||distance>=nearest)continue;var local=(Vector2)root.InverseTransformPoint(pointer.GetPoint(distance));var area=root.rect;if(!area.Contains(local))continue;var uv=new Vector2((local.x-area.x)/area.width,(local.y-area.y)/area.height);nearest=distance;viewId=pair.Key;ray=renderCamera.ViewportPointToRay(uv);}
            return !float.IsPositiveInfinity(nearest);
        }
        public bool RaycastDistance(Ray pointer,out float distance){distance=float.PositiveInfinity;foreach(var view in views.Values){if(view.Canvas==null||!view.Canvas.enabled||view.Group.alpha<.8f||view.Pixels==null)continue;var root=view.Pixels.rectTransform;var plane=new Plane(root.forward,root.position);if(plane.Raycast(pointer,out var hit)&&hit>=0&&hit<distance&&root.rect.Contains((Vector2)root.InverseTransformPoint(pointer.GetPoint(hit))))distance=hit;}return !float.IsPositiveInfinity(distance);}
        public bool FocusEntity(PresentationKey key){if(views.TryGetValue(key.ViewId,out var view)&&view.Canvas!=null&&view.Entities.Any(entity=>entity.entity_idx==key.EntityIndex)){view.FocusedSource=key.EntityIndex;return true;}return false;}
        public void ResetFocus(uint viewId){if(views.TryGetValue(viewId,out var view))view.FocusedSource=null;}
        public bool Allows(uint id)=>layout?.Recorded!=true||id==(current??hero);
        // Retained complete geometry keeps its authored view basis until its
        // replacement is ready; camera/workspace placement remains current.
        public Matrix4x4 SceneMatrixFor(uint id,Matrix4x4 presentedBasis)
        {
            // Retained groups store the authored Axes * ViewFromRoot basis.
            // Apply the same source-bound orientation as newly admitted geometry.
            presentedBasis=SourceOrientationFor(id)*presentedBasis;
            var points=owner.points;
            if(Offscreen&&!cameraPass&&views.TryGetValue(id,out var view))return view.FitFromView*presentedBasis;
            var center=presentedBasis.MultiplyPoint3x4(points.recordingCenter);
            return points.transform.localToWorldMatrix*Matrix4x4.Translate(-center)*presentedBasis;
        }
        public Matrix4x4 SceneMatrixFor(uint id)
        {
            var points=owner.points;var legacy=points.transform.localToWorldMatrix*points.wireToUnity*Matrix4x4.Translate(-points.recordingCenter);
            if(!contexts.TryGetValue(id,out var context)&&(!hero.HasValue||!contexts.TryGetValue(hero.Value,out context)))return legacy;
            var basis=FitBasisFor(id);
            if(Offscreen&&!cameraPass&&views.TryGetValue(id,out var view))return view.Matrix;
            var center=basis.MultiplyPoint3x4(points.recordingCenter);
            return points.transform.localToWorldMatrix*Matrix4x4.Translate(-center)*basis;
        }
        // The authored floor fit is in Unity coordinates AFTER the original
        // recorded view transform and RDF axes. Source geometry/poses stay intact.
        Matrix4x4 SourceOrientationFor(uint id)
        {
            var floor=owner.ActiveSourceFloorFit;if(floor==null)return Matrix4x4.identity;
            if(!contexts.TryGetValue(id,out var context)&&(!hero.HasValue||!contexts.TryGetValue(hero.Value,out context)))throw new InvalidDataException("Floor fit requires its recorded view context");
            floor.ValidateContext(context);
            return Matrix4x4.Rotate(floor.Rotation);
        }
        public Matrix4x4 FitBasisFor(uint id)
        {
            if(!contexts.TryGetValue(id,out var context)&&(!hero.HasValue||!contexts.TryGetValue(hero.Value,out context)))return owner.points.wireToUnity;
            return SourceOrientationFor(id)*WorkspacePresenter.Axes(context.Coordinates)*RoboticsMeshRenderer.Matrix(context.ViewFromRoot);
        }
        internal bool TrySourceFloorInCenteredView(out float floor)
        {
            floor=0;var basis=FitBasisFor(hero??0);
            var plane=owner.ActivePresentationProfile.SourceFloorPlane;
            if(plane!=null){
                if(!TryCenteredSourceFloor(plane,basis,owner.points.recordingCenter,out floor))throw new InvalidDataException("Source floor plane does not form a finite horizontal presentation floor");
                return true;
            }
            var fit=owner.ActiveSourceFloorFit;if(fit==null)return false;
            // Translating source vertices and then fitting would cancel the offset.
            // Instead provide the actual rotated floor relative to the fit centre
            // to WorkspaceSpatialPresentation's existing BottomPivot contract.
            floor=fit.FloorHeight-basis.MultiplyPoint3x4(owner.points.recordingCenter).y;
            return true;
        }
        /// <summary>Convert the declared source floor through the same recorded view,
        /// axis and centering transforms as the points. Bounds outliers never select gravity.</summary>
        public static bool TryCenteredSourceFloor(RecordingSourceFloorPlane plane,Matrix4x4 basis,Vector3 recordingCenter,out float floor)
        {
            floor=0;if(plane==null)return false;
            var normal=new Vector3(plane.NormalX,plane.NormalY,plane.NormalZ).normalized;
            var mappedNormal=basis.inverse.transpose.MultiplyVector(normal).normalized;
            if(!float.IsFinite(mappedNormal.x)||!float.IsFinite(mappedNormal.y)||!float.IsFinite(mappedNormal.z)||Mathf.Abs(Vector3.Dot(mappedNormal,Vector3.up))<.99999f)return false;
            var point=basis.MultiplyPoint3x4(normal*plane.Height);
            var center=basis.MultiplyPoint3x4(recordingCenter);
            floor=point.y-center.y;return float.IsFinite(floor);
        }
        void EnsurePanel(View view)
        {
            if(view.Canvas!=null)return;
            var root=new GameObject("Recorded 3D view",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));root.transform.SetParent(transform,false);
            view.Canvas=root.GetComponent<Canvas>();view.Canvas.renderMode=RenderMode.WorldSpace;view.Group=root.GetComponent<CanvasGroup>();
            view.Chrome=root.AddComponent<RerunPanelChrome>();view.Chrome.Initialize(owner.theme,PanelIcon.Spatial,view.Definition.Name,new Vector2(640,480));view.Chrome.SetTitleVisible(view.Definition.Titlebar);
            var graphic=new GameObject("Shared scene render",typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));graphic.transform.SetParent(root.transform,false);view.Pixels=graphic.GetComponent<RawImage>();view.Pixels.raycastTarget=false;view.Pixels.rectTransform.anchoredPosition=view.Chrome.ContentRect.center;view.Pixels.rectTransform.sizeDelta=view.Chrome.ContentRect.size;
            view.Target=new RenderTexture(Width,Height,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear){name="Recorded spatial view",useMipMap=false,autoGenerateMips=false,antiAliasing=1};view.Target.Create();view.Pixels.texture=view.Target;
            if(renderCamera==null){var go=new GameObject("Shared recorded-view renderCamera",typeof(Camera));go.transform.SetParent(transform,false);renderCamera=go.GetComponent<Camera>();renderCamera.enabled=false;renderCamera.cullingMask=1<<OffscreenLayer;renderCamera.nearClipPlane=.01f;renderCamera.farClipPlane=100;renderCamera.orthographic=true;renderCamera.orthographicSize=1.5f;renderCamera.clearFlags=CameraClearFlags.SolidColor;renderCamera.allowHDR=false;renderCamera.allowMSAA=false;}
        }
        bool RootBounds(View view,out Bounds bounds)
        {
            var accumulated=new Bounds();var any=false;void Add(Vector3 lo,Vector3 hi){var next=new Bounds((lo+hi)*.5f,hi-lo);if(!any){accumulated=next;any=true;}else accumulated.Encapsulate(next);}
            foreach(var entity in view.Entities.Where(entity=>!view.FocusedSource.HasValue||entity.entity_idx==view.FocusedSource.Value)){if(owner.points.TryRootBounds(entity.Key,out var lo,out var hi))Add(lo,hi);if(owner.meshes.TryRootBounds(entity.Key,out lo,out hi))Add(lo,hi);if(entity.kind=="instances")foreach(var id in entity.blob_ids)if(owner.instances.TryBounds(id,out lo,out hi))Add(lo,hi);if(entity.kind=="lines")foreach(var id in entity.blob_ids){var tile=owner.points.Residency.Line(id)?.Tile;if(tile!=null)Add(new Vector3(tile.Min[0],tile.Min[1],tile.Min[2]),new Vector3(tile.Max[0],tile.Max[1],tile.Max[2]));}
                if(entity.Parameters["image_plane"] is JArray plane)foreach(var corner in plane.OfType<JArray>())if(corner.Count==3){var point=new Vector3((float)corner[0],(float)corner[1],(float)corner[2]);Add(point,point);}
                foreach(var label in entity.labels){var point=new Vector3(label.anchor[0],label.anchor[1],label.anchor[2]);Add(point,point);}
                var p=entity.Parameters;var low=p["bounds_min"] as JArray;var high=p["bounds_max"] as JArray;if(low?.Count==3&&high?.Count==3)Add(new Vector3((float)low[0],(float)low[1],(float)low[2]),new Vector3((float)high[0],(float)high[1],(float)high[2]));}
            bounds=accumulated;return any;
        }
        public void RenderViews()
        {
            CompletedPasses=0;if(owner==null||layout?.Recorded!=true||renderCamera==null)return;
            var rects=layout.Resolve();
            foreach(var pair in views.OrderBy(pair=>pair.Key)){
                var id=pair.Key;var view=pair.Value;if(view.Canvas==null)continue;
                if(!rects.TryGetValue(id,out var area)){view.Canvas.enabled=false;continue;}
                var rect=new Rect((float)area.X,(float)area.Y,(float)area.Width,(float)area.Height);var offset=new Vector3((rect.center.x-.5f)*1.6f,.35f+(.5f-rect.center.y)*.9f,0);
                PanelMotion.ResolveSlot(owner.motion,offset,out var position,out var rotation);var scale=Mathf.Min(rect.width*1.6f/640,rect.height*.9f/480)*.94f;
                PanelMotion.SetViewPersistenceKey(view.Canvas.transform,view.Definition.Id,"canvas3d",null,"recorded3d:"+view.Definition.Id);var animated=PanelMotion.Apply(view.Canvas.transform,owner.motion,position,rotation,scale,owner.motion.requested&&rect.width>0&&rect.height>0,(int)id);PanelWindowController.PresentCanvas(view.Canvas,animated);view.Group.alpha=animated.Opacity;
                if(!owner.motion.ContentReady||!view.Canvas.enabled)continue;
                var basis=FitBasisFor(id);
                var fitted=new Bounds();var first=true;if(RootBounds(view,out var bounds))for(var corner=0;corner<8;corner++){var point=basis.MultiplyPoint3x4(bounds.center+Vector3.Scale(bounds.extents,new Vector3((corner&1)==0?-1:1,(corner&2)==0?-1:1,(corner&4)==0?-1:1)));if(first){fitted=new Bounds(point,Vector3.zero);first=false;}else fitted.Encapsulate(point);}
                var extent=first?1:Mathf.Max(.001f,Mathf.Max(fitted.size.x,Mathf.Max(fitted.size.y,fitted.size.z)));view.FitFromView=Matrix4x4.Scale(Vector3.one*(2/extent))*Matrix4x4.Translate(-fitted.center);view.Matrix=view.FitFromView*basis;view.GridMatrix=Matrix4x4.Scale(Vector3.one*(2/extent))*Matrix4x4.Translate(-fitted.center)*(view.Context==null?owner.points.wireToUnity:WorkspacePresenter.Axes(view.Context.Coordinates));var gridAxes=view.Context==null?owner.points.wireToUnity:WorkspacePresenter.Axes(view.Context.Coordinates);view.GridCenter=gridAxes.inverse.MultiplyPoint3x4(fitted.center);
                renderCamera.transform.SetPositionAndRotation(new Vector3(2,1.6f,-3),Quaternion.LookRotation(new Vector3(-2,-1.6f,3),Vector3.up));renderCamera.targetTexture=view.Target;renderCamera.backgroundColor=Background(view.Definition.Settings);
                current=id;
                try{SubmitGeometry(id,renderCamera,GeometryPass.RecordedView);DrawBackground(view);DrawGrid(view);renderCamera.Render();CompletedPasses++;}
                finally{current=null;renderCamera.targetTexture=null;}
            }
        }
        static Color Background(JObject settings){var style=new RecordedViewStyle(settings);return style.BackgroundKind==0?style.Background.linear:RecordedViewStyle.Gradient(style.BackgroundKind,new Vector3(-2,-1.6f,3));}
        void EnsureQuad()
        {
            if(grid!=null)return;grid=new Mesh{name="Recorded background/grid quad"};grid.vertices=new[]{new Vector3(-1,-1,0),new Vector3(1,-1,0),new Vector3(1,1,0),new Vector3(-1,1,0)};grid.triangles=new[]{0,1,2,0,2,3};grid.UploadMeshData(true);
        }
        void DrawBackground(View view)
        {
            var style=new RecordedViewStyle(view.Definition.Settings);if(style.BackgroundKind==0)return;EnsureQuad();
            if(backgroundMaterial==null){var shader=Shader.Find("RerunXR/RecordedViewBackground");if(shader==null)throw new InvalidOperationException("Recorded-view background shader is missing");backgroundMaterial=new Material(shader);}
            view.Properties.SetInteger("_Kind",style.BackgroundKind);view.Properties.SetVector("_Direction",renderCamera.transform.forward);
            var matrix=Matrix4x4.TRS(renderCamera.transform.position+renderCamera.transform.forward*99,renderCamera.transform.rotation,new Vector3(renderCamera.orthographicSize*renderCamera.aspect,renderCamera.orthographicSize,1));
            Graphics.RenderMesh(new RenderParams(backgroundMaterial){camera=renderCamera,layer=OffscreenLayer,matProps=view.Properties,worldBounds=new Bounds(Vector3.zero,Vector3.one*1000),shadowCastingMode=ShadowCastingMode.Off,receiveShadows=false},grid,0,matrix);
        }
        void DrawGrid(View view)
        {
            var style=new RecordedViewStyle(view.Definition.Settings);if(!style.GridVisible)return;EnsureQuad();
            if(gridMaterial==null){var shader=Shader.Find("RerunXR/RecordedViewGrid");if(shader==null)throw new InvalidOperationException("Recorded-view grid shader is missing");gridMaterial=new Material(shader);}
            var normal=new Vector3(style.Plane.x,style.Plane.y,style.Plane.z);var magnitude=normal.magnitude;normal/=magnitude;var distance=style.Plane.w/magnitude;
            var tangent=Vector3.Cross(normal,Mathf.Abs(normal.y)<.9f?Vector3.up:Vector3.right).normalized;var bitangent=Vector3.Cross(normal,tangent);
            var plane=Matrix4x4.identity;plane.SetColumn(0,new Vector4(tangent.x,tangent.y,tangent.z,0));plane.SetColumn(1,new Vector4(bitangent.x,bitangent.y,bitangent.z,0));plane.SetColumn(2,new Vector4(normal.x,normal.y,normal.z,0));var center=view.GridCenter-normal*(Vector3.Dot(normal,view.GridCenter)-distance);plane.SetColumn(3,new Vector4(center.x,center.y,center.z,1));view.Properties.SetVector("_PlaneOrigin",new Vector4(Vector3.Dot(center,tangent),Vector3.Dot(center,bitangent),0,0));
            view.Properties.SetColor("_Color",style.Grid.linear);view.Properties.SetFloat("_Spacing",style.Spacing);view.Properties.SetFloat("_Width",style.StrokeWidth);
            // Bounded one-quad infinite-grid approximation: enough source extent to cover the fitted view.
            var scale=Mathf.Max(.001f,view.GridMatrix.MultiplyVector(Vector3.right).magnitude);var halfSize=8/scale;view.Properties.SetFloat("_PlaneScale",halfSize);
            Graphics.RenderMesh(new RenderParams(gridMaterial){camera=renderCamera,layer=OffscreenLayer,matProps=view.Properties,worldBounds=new Bounds(Vector3.zero,Vector3.one*1000),shadowCastingMode=ShadowCastingMode.Off,receiveShadows=false},grid,0,view.GridMatrix*plane*Matrix4x4.Scale(new Vector3(halfSize,halfSize,1)));
        }
        void LateUpdate(){RenderViews();RenderLookThrough();}
        static void DisposePanel(View view){if(view.Canvas!=null)Destroy(view.Canvas.gameObject);if(view.Target!=null){view.Target.Release();Destroy(view.Target);}view.Canvas=null;view.Target=null;}
        static void Dispose(View view){DisposePanel(view);}
        void OnDestroy(){CloseLookThrough();foreach(var view in views.Values)Dispose(view);views.Clear();if(renderCamera!=null)Destroy(renderCamera.gameObject);if(grid!=null)Destroy(grid);if(gridMaterial!=null)Destroy(gridMaterial);if(backgroundMaterial!=null)Destroy(backgroundMaterial);}
    }
}
