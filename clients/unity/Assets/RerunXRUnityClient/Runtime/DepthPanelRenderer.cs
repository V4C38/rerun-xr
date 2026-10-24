using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// <summary>Independent 2D depth presentations sharing the cloud's resident scalar buffer.</summary>
    public sealed class DepthPanelRenderer:MonoBehaviour
    {
        public readonly HashSet<uint> ComposedViews=new HashSet<uint>();
        public PointRenderer points;
        public MotionSystem motion;
        public RerunTheme theme;
        public Material material;
        public event Action<PresentationKey> FocusRequested,SelectionRequested,CameraRequested;
        public Func<PresentationKey,bool> CameraAvailable;
        public event Action<PresentationKey?> HoverChanged;
        public bool Captured{get;private set;}
        public long Revision{get;private set;}=-1;
        public int VisibleCount=>panels.Count;
        public int ResidentPanelCount=>panels.Values.Count(panel=>panel.Resource!=null);
        sealed class Panel
        {
            public SceneEntity Entity;
            public DepthPanelParameters Parameters;
            public Canvas Canvas;
            public CanvasGroup Group;
            public RerunPanelChrome Chrome;
            public DepthPanelGraphic Pixels;
            public Material Material;
            public GpuResidency.DepthResource Resource,ValidatedResource;
            public bool MaterialDirty;
        }
        readonly Dictionary<PresentationKey,Panel> panels=new Dictionary<PresentationKey,Panel>();
        readonly Dictionary<uint,Rect> rectangles=new Dictionary<uint,Rect>();
        PresentationKey? selected,hovered;
        public void SetSelected(PresentationKey? key){selected=key;RefreshChrome();}
        public void SetViewRect(uint viewId,Rect rectangle)=>rectangles[viewId]=rectangle;
        public void HidePresentation(){foreach(var panel in panels.Values)panel.Canvas.enabled=false;}
        public bool PanelVisible(PresentationKey key)=>panels.TryGetValue(key,out var panel)&&panel.Canvas.enabled;
        public GpuResidency.DepthResource PanelResource(PresentationKey key)=>panels.TryGetValue(key,out var panel)?panel.Resource:null;
        public DepthPanelGraphic PanelGraphic(PresentationKey key)=>panels.TryGetValue(key,out var panel)?panel.Pixels:null;
        public RerunPanelChrome PanelChrome(PresentationKey key)=>panels.TryGetValue(key,out var panel)?panel.Chrome:null;
        public Vector3[] PanelWorldCorners(PresentationKey key){if(!panels.TryGetValue(key,out var panel))return Array.Empty<Vector3>();var corners=new Vector3[4];panel.Canvas.GetComponent<RectTransform>().GetWorldCorners(corners);return corners;}
        public void SetScene(IEnumerable<SceneEntity> entities,long revision)
        {
            var visible=entities.ToArray();var keep=new HashSet<PresentationKey>(visible.Select(entity=>entity.Key));
            foreach(var key in panels.Keys.Where(key=>!keep.Contains(key)).ToArray()){Dispose(panels[key]);panels.Remove(key);}
            foreach(var entity in visible)
            {
                if(entity.blob_ids.Length!=1)throw new InvalidOperationException("Depth panel requires one shared DPTH resource");
                var parameters=DepthPanelParameters.Read(entity.Parameters);
                if(!panels.TryGetValue(entity.Key,out var panel))
                {
                    var root=new GameObject("Depth panel",typeof(Canvas),typeof(CanvasGroup));root.transform.SetParent(transform,false);
                    var canvas=root.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;canvas.enabled=false;
                    root.GetComponent<RectTransform>().sizeDelta=new Vector2(640,480);
                    var chrome=root.AddComponent<RerunPanelChrome>();chrome.Initialize(theme,PanelIcon.Image,"Depth",new Vector2(640,480));
                    var pixels=new GameObject("Scalar pixels",typeof(RectTransform),typeof(CanvasRenderer),typeof(DepthPanelGraphic));pixels.transform.SetParent(root.transform,false);
                    var shader=material!=null?material.shader:Shader.Find("RerunXR/DepthPanel");if(shader==null)throw new InvalidOperationException("DepthPanel shader missing from build");
                    var owned=new Material(shader){name="Shared DPTH panel"};
                    panel=new Panel{Canvas=canvas,Group=root.GetComponent<CanvasGroup>(),Chrome=chrome,Pixels=pixels.GetComponent<DepthPanelGraphic>(),Material=owned};panel.Pixels.material=owned;panel.Pixels.raycastTarget=false;panel.Pixels.rectTransform.sizeDelta=new Vector2(640,480);panels.Add(entity.Key,panel);
                    panel.Chrome.GetComponent<PanelWindowController>().SetPrimaryAction("Camera",()=>{SelectionRequested?.Invoke(panel.Entity.Key);CameraRequested?.Invoke(panel.Entity.Key);},()=>panel.Entity!=null&&CameraAvailable?.Invoke(panel.Entity.Key)==true);
                }
                panel.Entity=entity;panel.Parameters=parameters;panel.ValidatedResource=null;panel.MaterialDirty=true;panel.Canvas.sortingOrder=Mathf.RoundToInt(entity.Parameters["draw_order"]?.Value<float>()??0);panel.Chrome.Title.text=(string)entity.Parameters["entity_path"];
                panel.Chrome.Metadata.text=CameraAvailable?.Invoke(panel.Entity.Key)==true?"Look through camera":$"depth · {entity.rate.delivered_hz:0.#}/{entity.rate.source_hz:0.#} Hz";
                panel.Pixels.SetGeometry(parameters,chrome:panel.Chrome.ContentRect);
            }
            Revision=revision;RefreshChrome();
        }
        void LateUpdate()
        {
            var order=0;
            foreach(var panel in panels.Values.OrderBy(panel=>panel.Entity.view_id).ThenBy(panel=>panel.Entity.entity_idx))
            {
                panel.Resource=points.Residency.Depth(panel.Entity.blob_ids[0]);
                var visible=panel.Resource!=null;var position=new Vector3(0,.35f,0);var scale=.000625f*theme.xrScale;
                if(rectangles.TryGetValue(panel.Entity.view_id,out var rectangle)){visible&=rectangle.width>0&&rectangle.height>0;position=new Vector3((rectangle.center.x-.5f)*1.6f,.35f+(.5f-rectangle.center.y)*.9f,0);scale=Mathf.Max(0,Mathf.Min(rectangle.width*1.6f/640,rectangle.height*.9f/480)*.94f);}
                PanelMotion.SetViewPersistenceKey(panel.Canvas.transform,panel.Entity.view_id,"depth",(string)panel.Entity.Parameters["entity_path"],"depth:"+(string)panel.Entity.Parameters["entity_path"]+":"+panel.Entity.view_id);
                PanelMotion.ResolveSlot(motion,position,out var world,out var rotation);var animated=PanelMotion.Apply(panel.Canvas.transform,motion,world,rotation,scale,visible&&panel.Entity.Parameters["panel_visible"]?.Value<bool>()!=false,order++);
                panel.Canvas.enabled=animated.Visibility!=WorkspaceVisibility.Hidden&&!ComposedViews.Contains(panel.Entity.view_id);panel.Group.alpha=animated.Opacity;
                if(panel.Resource==null)continue;
                if(panel.ValidatedResource!=panel.Resource){panel.Parameters.Validate(panel.Resource.Tile);panel.ValidatedResource=panel.Resource;panel.MaterialDirty=true;}DepthGpu.Bind(panel.Material,panel.Resource);
                // Pinned Rerun GPU narrows scalar samples and range endpoints directly to f32.
                var range=panel.Parameters.source_range;panel.Material.SetInteger("_ScalarExponent",0);panel.Material.SetVector("_DepthRange",new Vector4((float)range[0],(float)range[1],0,0));
                panel.Material.SetInteger("_Colormap",panel.Parameters.colormap);panel.Material.SetInteger("_Filter",panel.Parameters.filter);
                panel.Pixels.color=new Color(1,1,1,panel.Entity.Parameters["opacity"]?.Value<float>()??1);
                if(panel.MaterialDirty){panel.Pixels.SetMaterialDirty();panel.MaterialDirty=false;}
            }
        }
        bool Hit(Panel panel,Ray ray,out float distance)
        {
            distance=0;if(!panel.Canvas.enabled||panel.Group.alpha<.8f)return false;var surface=panel.Canvas.transform;
            return new Plane(surface.forward,surface.position).Raycast(ray,out distance)&&distance>=0&&distance<=5&&new Rect(-320,-240,640,480).Contains((Vector2)surface.InverseTransformPoint(ray.GetPoint(distance)));
        }
        public bool RaycastDistance(Ray ray,out float distance){distance=float.PositiveInfinity;foreach(var panel in panels.Values)if(Hit(panel,ray,out var hit)&&hit<distance)distance=hit;return !float.IsPositiveInfinity(distance);}
        public bool TryNearSurface(Vector3 tip,out Ray ray,out float distance)
        {
            ray=default;distance=float.PositiveInfinity;foreach(var panel in panels.Values){if(!panel.Canvas.enabled||panel.Group.alpha<.8f)continue;var surface=panel.Canvas.transform;var delta=Mathf.Abs(Vector3.Dot(tip-surface.position,surface.forward));if(delta>.012f||delta>=distance||!new Rect(-320,-240,640,480).Contains((Vector2)surface.InverseTransformPoint(tip)))continue;distance=delta;ray=new Ray(tip-surface.forward*.1f,surface.forward);}return !float.IsPositiveInfinity(distance);
        }
        public bool CameraActionHit(Ray ray){foreach(var panel in panels.Values)if(CameraAvailable?.Invoke(panel.Entity.Key)==true&&Hit(panel,ray,out var distance)){var local=(Vector2)panel.Canvas.transform.InverseTransformPoint(ray.GetPoint(distance));if(panel.Chrome.TitleRect.Contains(local)&&local.x>170)return true;}return false;}
        public void Pointer(Ray ray,bool pressed,bool held)
        {
            Panel target=null;var nearest=float.PositiveInfinity;foreach(var panel in panels.Values)if(Hit(panel,ray,out var hit)&&hit<nearest){nearest=hit;target=panel;}
            var key=target?.Entity.Key;if(!Nullable.Equals(key,hovered)){hovered=key;RefreshChrome();HoverChanged?.Invoke(key);}
            if(!held){Captured=false;return;}if(!pressed||target==null)return;Captured=true;SelectionRequested?.Invoke(target.Entity.Key);var local=(Vector2)target.Canvas.transform.InverseTransformPoint(ray.GetPoint(nearest));if(target.Chrome.TitleRect.Contains(local)&&local.x>170&&CameraAvailable?.Invoke(target.Entity.Key)==true)CameraRequested?.Invoke(target.Entity.Key);else FocusRequested?.Invoke(target.Entity.Key);
        }
        public void Release(){Captured=false;hovered=null;RefreshChrome();HoverChanged?.Invoke(null);}
        void RefreshChrome(){foreach(var panel in panels.Values)panel.Chrome.SetState(hovered.HasValue&&hovered.Value.Equals(panel.Entity.Key),selected.HasValue&&selected.Value.EntityIndex==panel.Entity.entity_idx);}
        void Dispose(Panel panel){Destroy(panel.Material);Destroy(panel.Canvas.gameObject);}
        public void ResetScene(){Release();foreach(var panel in panels.Values)Dispose(panel);panels.Clear();rectangles.Clear();Revision=-1;}
        void OnDestroy()=>ResetScene();
    }
    /// <summary>Four transformed image corners; regular reduced cells keep source image extent.</summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class DepthPanelGraphic:MaskableGraphic
    {
        readonly Vector2[] corners=new Vector2[4];
        public void SetGeometry(DepthPanelParameters parameters,Rect chrome,Rect? viewport=null)
        {
            var matrix=parameters.image_from_pixel;var size=parameters.source_resolution;
            var source=new[]{Vector2.zero,new Vector2(size[0],0),new Vector2(size[0],size[1]),new Vector2(0,size[1])};var min=new Vector2(float.PositiveInfinity,float.PositiveInfinity);var max=new Vector2(float.NegativeInfinity,float.NegativeInfinity);
            for(var i=0;i<4;i++){var p=source[i];corners[i]=new Vector2(matrix[0]*p.x+matrix[2]*p.y+matrix[4],matrix[1]*p.x+matrix[3]*p.y+matrix[5]);min=Vector2.Min(min,corners[i]);max=Vector2.Max(max,corners[i]);}
            if(viewport is Rect bounds){min=bounds.min;max=bounds.max;}
            var extent=max-min;var scale=Mathf.Min(chrome.width/extent.x,chrome.height/extent.y);var center=(min+max)*.5f;
            for(var i=0;i<4;i++){var point=(corners[i]-center)*scale;corners[i]=chrome.center+new Vector2(point.x,-point.y);}SetVerticesDirty();
        }
        protected override void OnPopulateMesh(VertexHelper vertices)
        {
            vertices.Clear();var uv=new[]{Vector2.zero,Vector2.right,Vector2.one,Vector2.up};for(var i=0;i<4;i++)vertices.AddVert(corners[i],color,uv[i]);vertices.AddTriangle(0,1,2);vertices.AddTriangle(0,2,3);
        }
    }
}
