using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// <summary>One bounded decoder and immutable completed Y/UV pair per source; views share textures.</summary>
    public sealed class VideoPanelRenderer:MonoBehaviour
    {
        public readonly HashSet<uint> ComposedViews=new HashSet<uint>();
        public PointRenderer points;
        public MotionSystem motion;public RerunTheme theme;public Material material;public int MaxVideoPixels=921600;public int MaxUploadBytesPerFrame=4*1024*1024;
        int lastPumpFrame=-1,nextSource;
        public event Action<uint,ulong> SampleConsumed;
        public Func<PresentationKey,bool> CameraAvailable;
        public event Action<PresentationKey> FocusRequested,SelectionRequested,CameraRequested;
        public event Action<PresentationKey?> HoverChanged;
        public bool Captured{get;private set;}public long Revision{get;private set;}=-1;
        public bool Playing;
        public ImagePanelRenderer Images;
        readonly VideoCanvasSnapshots snapshots=new VideoCanvasSnapshots();public long OverlaySnapshotBytes=>snapshots.Bytes;
        public long CompletedFrames{get;private set;}public int VisibleCount=>panels.Count;
        sealed class Source
        {
            public VideoStreamConfiguration Config;public IVideoDecoder Decoder;public DecodedVideoFrame Future,Pending;
            public Texture2D Y,UV;public Material Material,PlaneMaterial;public long PresentedPts;public bool Presented;public bool Known;public int Matrix,Range;
        }
        sealed class Panel{public ImageLayerPresenter Layers;public SceneEntity OverlayIdentity;public SceneEntity Entity;public Canvas Canvas;public CanvasGroup Group;public RerunPanelChrome Chrome;public RawImage Pixels;}
        readonly Dictionary<uint,Source> sources=new Dictionary<uint,Source>();readonly Dictionary<PresentationKey,Panel> panels=new Dictionary<PresentationKey,Panel>();readonly Dictionary<uint,Rect> rectangles=new Dictionary<uint,Rect>();
        PresentationKey? selected,hovered;
        public void Configure(VideoStreamConfiguration configuration)
        {
            foreach(var old in sources.Where(pair=>pair.Value.Config.EntityIdx==configuration.EntityIdx).Select(pair=>pair.Key).ToArray())Stop(old);
            if(sources.Count>=2)throw new InvalidOperationException("Video decoder count exceeds negotiated two-stream limit");
            if(MaxVideoPixels<1||MaxVideoPixels>2304000||(long)configuration.Width*configuration.Height>MaxVideoPixels)throw new InvalidOperationException("Video source exceeds negotiated pixel limit");
            IVideoDecoder decoder;
#if UNITY_ANDROID && !UNITY_EDITOR
            decoder=new AndroidVideoDecoder(configuration,MaxVideoPixels);
#else
            decoder=new SoftwareVideoDecoder(configuration,MaxVideoPixels);
#endif
            decoder.SampleConsumed+=id=>SampleConsumed?.Invoke(configuration.StreamId,id);
            var shader=material!=null?material.shader:Shader.Find("RerunXR/VideoYuv");if(shader==null){decoder.Dispose();throw new InvalidOperationException("VideoYuv shader missing");}
            sources.Add(configuration.StreamId,new Source{Config=configuration,Decoder=decoder,Material=new Material(shader){name="Shared video YUV"},PlaneMaterial=new Material(shader){name="Shared video YUV frustum"}});
            foreach(var panel in panels.Values.Where(panel=>panel.Entity.entity_idx==configuration.EntityIdx))if((long)panel.Entity.Parameters["target_pts"]==configuration.TargetPts)AddSnapshot(panel,panel.Entity);
        }
        public bool Enqueue(VideoSample sample)=>sources.TryGetValue(sample.StreamId,out var source)&&source.Decoder.Enqueue(sample);
        public void End(uint streamId){if(sources.TryGetValue(streamId,out var source))source.Decoder.End();}
        public void SetTarget(uint streamId,long pts){/* Configuration.TargetPts is updated atomically on the session owner context. */}
        public bool HasStream(uint streamId)=>sources.ContainsKey(streamId);
        public bool Drained(uint streamId)=>!sources.TryGetValue(streamId,out var source)||source.Decoder.Drained;
        public string DecoderError(uint streamId)=>sources.TryGetValue(streamId,out var source)?source.Decoder.Error:null;
        public long? PresentedPts(uint streamId)=>sources.TryGetValue(streamId,out var source)&&source.Presented?(long?)source.PresentedPts:null;
        public Texture2D PresentedY(uint streamId)=>sources.TryGetValue(streamId,out var source)?source.Y:null;
        public Texture2D PresentedUV(uint streamId)=>sources.TryGetValue(streamId,out var source)?source.UV:null;
        public Material PresentedMaterial(uint streamId)=>sources.TryGetValue(streamId,out var source)?source.Material:null;
        public int ResidentTextureBytes=>sources.Values.Sum(source=>source.Y==null?0:source.Y.width*source.Y.height+source.UV.width*source.UV.height*2);
        public void Stop(uint streamId){if(!sources.TryGetValue(streamId,out var source))return;source.Decoder.Dispose();if(source.Y!=null)Destroy(source.Y);if(source.UV!=null)Destroy(source.UV);Destroy(source.Material);Destroy(source.PlaneMaterial);sources.Remove(streamId);foreach(var panel in panels.Values.Where(panel=>panel.Entity.entity_idx==source.Config.EntityIdx)){panel.Pixels.enabled=false;RemoveSnapshots(panel);}}
        public void SetScene(IEnumerable<SceneEntity> entities,long revision)
        {
            var visible=entities.ToArray();var keep=new HashSet<PresentationKey>(visible.Select(entity=>entity.Key));
            foreach(var key in planes.Keys.Where(key=>!keep.Contains(key)).ToArray()){Destroy(planes[key]);planes.Remove(key);}
            foreach(var key in panels.Keys.Where(key=>!keep.Contains(key)).ToArray()){RemoveSnapshots(panels[key]);Destroy(panels[key].Canvas.gameObject);panels.Remove(key);}
            foreach(var entity in visible)
            {
                if(!panels.TryGetValue(entity.Key,out var panel))
                {
                    var root=new GameObject("Video panel",typeof(Canvas),typeof(CanvasGroup));root.transform.SetParent(transform,false);var canvas=root.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;canvas.enabled=false;root.GetComponent<RectTransform>().sizeDelta=new Vector2(640,480);
                    var chrome=root.AddComponent<RerunPanelChrome>();chrome.Initialize(theme,PanelIcon.Image,"Video",new Vector2(640,480));
                    var pixels=new GameObject("YUV pixels",typeof(RectTransform),typeof(CanvasRenderer),typeof(AffineVideoGraphic));pixels.transform.SetParent(root.transform,false);var image=pixels.GetComponent<RawImage>();image.raycastTarget=false;image.uvRect=new Rect(0,1,1,-1);
                    panel=new Panel{Canvas=canvas,Group=root.GetComponent<CanvasGroup>(),Chrome=chrome,Pixels=image};panel.Layers=root.AddComponent<ImageLayerPresenter>();panel.Layers.InitializeExternal(image,theme);panels.Add(entity.Key,panel);
                    panel.Chrome.GetComponent<PanelWindowController>().SetPrimaryAction("Camera",()=>{SelectionRequested?.Invoke(panel.Entity.Key);CameraRequested?.Invoke(panel.Entity.Key);},()=>panel.Entity!=null&&CameraAvailable?.Invoke(panel.Entity.Key)==true);
                }
                AddSnapshot(panel,entity);panel.Entity=entity;panel.Chrome.Title.text=(string)entity.Parameters["entity_path"];
            }
            Revision=revision;RefreshChrome();
        }
        void RemoveSnapshots(Panel panel){if(panel.Entity!=null)snapshots.Remove(panel.Entity.Key);panel.Layers?.ResetPresentation();}
        void AddSnapshot(Panel panel,SceneEntity entity){var composition=ImageComposition.ReadNative(entity.Parameters);snapshots.Add(entity.Key,(long)entity.Parameters["target_pts"],composition);panel.OverlayIdentity=new SceneEntity{view_id=entity.view_id,entity_idx=entity.entity_idx,kind="video",Parameters=new JObject()};}
        Source For(Panel panel)=>sources.Values.FirstOrDefault(source=>source.Config.EntityIdx==panel.Entity.entity_idx);
        public int Pump()
        {
            if(lastPumpFrame==Time.frameCount)return 0;lastPumpFrame=Time.frameCount;
            var used=0;var start=System.Diagnostics.Stopwatch.GetTimestamp();
            var active=sources.Values.ToArray();var first=nextSource;
            for(var turn=0;turn<active.Length;turn++)
            {
                var source=active[(first+turn)%active.Length];
                if(source.Decoder.Error!=null)continue;
                // The codec returns presentation order. Keep only the newest eligible output and hold its first future sibling.
                for(var i=0;i<3;i++)
                {
                    var frame=source.Future;if(frame==null&&!source.Decoder.TryAcquire(out frame))break;
                    if(frame.Pts>source.Config.TargetPts){source.Future=frame;break;}
                    source.Future=null;if(source.Pending!=null)source.Decoder.Release(source.Pending);source.Pending=frame;
                }
                if(source.Pending==null)continue;
                var candidate=source.Pending;var bytes=candidate.Width*candidate.Height+candidate.UvStride*((candidate.Height+1)/2);
                if(bytes>MaxUploadBytesPerFrame-used)continue;
                source.Pending=null;try{Upload(source,candidate);used+=bytes;nextSource=(first+turn+1)%active.Length;}finally{source.Decoder.Release(candidate);}
                if((System.Diagnostics.Stopwatch.GetTimestamp()-start)*1000.0/System.Diagnostics.Stopwatch.Frequency>=1)break;
            }
            return used;
        }
        void Upload(Source source,DecodedVideoFrame frame)
        {
            if(source.Presented&&frame.Pts<source.PresentedPts)return;
            var width=frame.Width;var height=frame.Height;var cw=(width+1)/2;var ch=(height+1)/2;
            if(frame.YStride!=width||frame.UvStride!=cw*2)throw new InvalidOperationException("Video decoder must return bounded packed planes after crop");
            if(source.Y==null||source.Y.width!=width||source.Y.height!=height)
            {
                if(source.Y!=null)Destroy(source.Y);if(source.UV!=null)Destroy(source.UV);
                source.Y=new Texture2D(width,height,TextureFormat.R8,false,true){name="Video Y",filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp};source.UV=new Texture2D(cw,ch,TextureFormat.RG16,false,true){name="Video UV",filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp};
            }
            source.Y.LoadRawTextureData(frame.Y,width*height);source.UV.LoadRawTextureData(frame.UV,cw*ch*2);source.Y.Apply(false,false);source.UV.Apply(false,false);
            VideoColor.Resolve(source.Config,frame,out var matrix,out var range,out var known);
            source.PlaneMaterial.SetTexture("_MainTex",source.Y);source.PlaneMaterial.SetTexture("_UvTex",source.UV);source.PlaneMaterial.SetInteger("_Matrix",matrix);source.PlaneMaterial.SetInteger("_FullRange",range);
            source.Material.SetTexture("_MainTex",source.Y);source.Material.SetTexture("_UvTex",source.UV);source.Material.SetInteger("_Matrix",matrix);source.Material.SetInteger("_FullRange",range);
            source.Known=known;source.Matrix=matrix;source.Range=range;source.PresentedPts=frame.Pts;source.Presented=true;CompletedFrames++;
            foreach(var panel in panels.Values.Where(panel=>panel.Entity.entity_idx==source.Config.EntityIdx))
            {
                panel.Pixels.texture=source.Y;panel.Pixels.material=source.Material;panel.Pixels.SetMaterialDirty();var delta=(decimal)source.Config.TargetPts-frame.Pts;
                var lag=source.Config.Timescale>0?$"{delta/source.Config.Timescale:0.000}s":$"{delta:0} source ticks";
                panel.Chrome.Metadata.text=CameraAvailable?.Invoke(panel.Entity.Key)==true?"Look through camera":$"video · PTS {frame.Pts} · {(matrix==2?"709":"601")} {(range!=0?"full":"limited")}{(source.Known?"":" inferred")} · lag {lag}";
            }
        }
        void LateUpdate()
        {
            Pump();RenderSpatialPass();var order=0;foreach(var panel in panels.Values.OrderBy(panel=>panel.Entity.view_id).ThenBy(panel=>panel.Entity.entity_idx))
            {
                var source=For(panel);var visible=source!=null&&source.Presented;
                if(visible&&!Playing){var expected=(long)panel.Entity.Parameters["target_pts"];visible=source.Config.TargetPts==expected&&source.PresentedPts==expected;}var position=new Vector3(0,.35f,0);var scale=.000625f*theme.xrScale;
                if(rectangles.TryGetValue(panel.Entity.view_id,out var rectangle)){visible&=rectangle.width>0&&rectangle.height>0;position=new Vector3((rectangle.center.x-.5f)*1.6f,.35f+(.5f-rectangle.center.y)*.9f,0);scale=Mathf.Max(0,Mathf.Min(rectangle.width*1.6f/640,rectangle.height*.9f/480)*.94f);}
                PanelMotion.SetViewPersistenceKey(panel.Canvas.transform,panel.Entity.view_id,"video",(string)panel.Entity.Parameters["entity_path"],"video:"+(string)panel.Entity.Parameters["entity_path"]+":"+panel.Entity.view_id);PanelMotion.ResolveSlot(motion,position,out var world,out var rotation);var animated=PanelMotion.Apply(panel.Canvas.transform,motion,world,rotation,scale,visible&&panel.Entity.Parameters["panel_visible"]?.Value<bool>()!=false,order++);panel.Canvas.enabled=animated.Visibility!=WorkspaceVisibility.Hidden&&!ComposedViews.Contains(panel.Entity.view_id);panel.Group.alpha=animated.Opacity;
                if(source==null)continue;panel.Pixels.enabled=visible;var content=panel.Chrome.ContentRect;var aspect=(float)source.Config.Width/source.Config.Height;var size=new Vector2(content.width,content.width/aspect);if(size.y>content.height)size=new Vector2(content.height*aspect,content.height);if(!ComposedViews.Contains(panel.Entity.view_id)&&source.Presented&&snapshots.TryGet(panel.Entity.Key,source.PresentedPts,out var snapshot))panel.Layers.Present(panel.OverlayIdentity,snapshot.Composition,Images,content);else{panel.Layers.HideOverlays();((AffineVideoGraphic)panel.Pixels).ResetQuad();panel.Pixels.rectTransform.sizeDelta=size;panel.Pixels.rectTransform.anchoredPosition=Vector2.zero;}
                if(source.Presented&&panel.Pixels.texture!=source.Y){panel.Pixels.texture=source.Y;panel.Pixels.material=source.Material;}
            }
        }
        readonly Dictionary<PresentationKey,Mesh> planes=new Dictionary<PresentationKey,Mesh>();
        readonly Vector3[] planeVertices=new Vector3[4];readonly Color[] planeColors=new Color[4];
        public void RenderSpatialPass(){if(points==null||!motion.ContentReady||motion.Visibility==WorkspaceVisibility.Hidden)return;
            foreach(var panel in panels.Values){if(!points.Allows(panel.Entity.view_id)||panel.Entity.Parameters["plane_visible"]?.Value<bool>()==false||panel.Entity.Parameters["image_plane"] is not JArray corners||corners.Count!=4)continue;var source=For(panel);if(source==null||!source.Presented)continue;
                if(!planes.TryGetValue(panel.Entity.Key,out var mesh)){mesh=new Mesh{name="Native video calibrated plane"};mesh.MarkDynamic();mesh.vertices=new Vector3[4];mesh.uv=new[]{Vector2.up,Vector2.one,Vector2.right,Vector2.zero};mesh.triangles=new[]{0,1,2,0,2,3};planes.Add(panel.Entity.Key,mesh);}
                for(var i=0;i<4;i++){planeVertices[i]=new Vector3((float)corners[i][0],(float)corners[i][1],(float)corners[i][2]);planeColors[i]=new Color(1,1,1,motion.Opacity);}mesh.vertices=planeVertices;mesh.colors=planeColors;mesh.RecalculateBounds();Graphics.RenderMesh(new RenderParams(source.PlaneMaterial){camera=points.RenderCamera,layer=points.DrawLayer,worldBounds=new Bounds(motion.targetPosition,Vector3.one*10000),shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off,receiveShadows=false},mesh,0,points.SceneMatrixFor(panel.Entity.view_id));
            }
        }
        public void SetViewRect(uint viewId,Rect rectangle)=>rectangles[viewId]=rectangle;
        public void SetSelected(PresentationKey? key){selected=key;RefreshChrome();}
        public bool PanelVisible(PresentationKey key)=>panels.TryGetValue(key,out var panel)&&panel.Canvas.enabled;
        public bool TryPresentedComposition(PresentationKey key,out ImageComposition composition,out RawImage graphic)=>TryPresentedComposition(key,out composition,out graphic,out _);
        public bool TryPresentedComposition(PresentationKey key,out ImageComposition composition,out RawImage graphic,out long pts){composition=null;graphic=null;pts=0;if(!panels.TryGetValue(key,out var panel))return false;var source=For(panel);if(source==null||!source.Presented||!snapshots.TryGet(key,source.PresentedPts,out var snapshot))return false;if(!Playing&&((long)panel.Entity.Parameters["target_pts"]!=source.Config.TargetPts||source.PresentedPts!=source.Config.TargetPts))return false;composition=snapshot.Composition;graphic=panel.Pixels;pts=source.PresentedPts;return true;}
        public RawImage PanelGraphic(PresentationKey key)=>panels.TryGetValue(key,out var panel)?panel.Pixels:null;
        public RerunPanelChrome PanelChrome(PresentationKey key)=>panels.TryGetValue(key,out var panel)?panel.Chrome:null;
        public Vector3[] PanelWorldCorners(PresentationKey key){if(!panels.TryGetValue(key,out var panel))return Array.Empty<Vector3>();var corners=new Vector3[4];panel.Canvas.GetComponent<RectTransform>().GetWorldCorners(corners);return corners;}
        bool Hit(Panel panel,Ray ray,out float distance){distance=0;if(!panel.Canvas.enabled||panel.Group.alpha<.8f)return false;var t=panel.Canvas.transform;return new Plane(t.forward,t.position).Raycast(ray,out distance)&&distance>=0&&distance<=5&&new Rect(-320,-240,640,480).Contains((Vector2)t.InverseTransformPoint(ray.GetPoint(distance)));}
        public bool RaycastDistance(Ray ray,out float distance){distance=float.PositiveInfinity;foreach(var panel in panels.Values)if(Hit(panel,ray,out var hit)&&hit<distance)distance=hit;return !float.IsPositiveInfinity(distance);}
        public bool TryNearSurface(Vector3 tip,out Ray ray,out float distance){ray=default;distance=float.PositiveInfinity;foreach(var panel in panels.Values){if(!panel.Canvas.enabled||panel.Group.alpha<.8f)continue;var t=panel.Canvas.transform;var delta=Mathf.Abs(Vector3.Dot(tip-t.position,t.forward));if(delta>.012f||delta>=distance||!new Rect(-320,-240,640,480).Contains((Vector2)t.InverseTransformPoint(tip)))continue;distance=delta;ray=new Ray(tip-t.forward*.1f,t.forward);}return !float.IsPositiveInfinity(distance);}
        public bool CameraActionHit(Ray ray){foreach(var panel in panels.Values)if(CameraAvailable?.Invoke(panel.Entity.Key)==true&&Hit(panel,ray,out var distance)){var local=(Vector2)panel.Canvas.transform.InverseTransformPoint(ray.GetPoint(distance));if(panel.Chrome.TitleRect.Contains(local)&&local.x>170)return true;}return false;}
        public void Pointer(Ray ray,bool pressed,bool held){Panel target=null;var nearest=float.PositiveInfinity;foreach(var panel in panels.Values)if(Hit(panel,ray,out var hit)&&hit<nearest){nearest=hit;target=panel;}var key=target?.Entity.Key;if(!Nullable.Equals(key,hovered)){hovered=key;RefreshChrome();HoverChanged?.Invoke(key);}if(!held){Captured=false;return;}if(!pressed||target==null)return;Captured=true;SelectionRequested?.Invoke(target.Entity.Key);var local=(Vector2)target.Canvas.transform.InverseTransformPoint(ray.GetPoint(nearest));if(target.Chrome.TitleRect.Contains(local)&&local.x>170&&CameraAvailable?.Invoke(target.Entity.Key)==true)CameraRequested?.Invoke(target.Entity.Key);else FocusRequested?.Invoke(target.Entity.Key);}
        public void Release(){Captured=false;hovered=null;RefreshChrome();HoverChanged?.Invoke(null);}
        void RefreshChrome(){foreach(var panel in panels.Values)panel.Chrome.SetState(hovered.HasValue&&hovered.Value.Equals(panel.Entity.Key),selected.HasValue&&selected.Value.EntityIndex==panel.Entity.entity_idx);}
        public void HidePresentation(){foreach(var panel in panels.Values)panel.Canvas.enabled=false;}
        public void ResetScene(){Release();foreach(var mesh in planes.Values)Destroy(mesh);planes.Clear();foreach(var id in sources.Keys.ToArray())Stop(id);foreach(var panel in panels.Values){RemoveSnapshots(panel);Destroy(panel.Canvas.gameObject);}panels.Clear();snapshots.Clear();rectangles.Clear();Revision=-1;}
        void OnDestroy()=>ResetScene();
    }
}
