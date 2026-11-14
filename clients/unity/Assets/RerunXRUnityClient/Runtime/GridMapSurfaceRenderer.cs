using System;
using System.Collections.Generic;
using System.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Presentation
{
    /// <summary>GridMap surfaces borrow the shared bounded IMG cache. A tiled
    /// update becomes visible atomically after every tile is complete.</summary>
    public sealed class GridMapSurfaceRenderer:MonoBehaviour
    {
        public Material material;
        public PointRenderer points;
        public MotionSystem motion;
        public int RenderLayer;
        public Camera RenderCamera;
        public long Revision{get;private set;}=-1;
        public long CompletedPresentationCount{get;private set;}
        public int VisibleDrawCount{get;private set;}
        public int PresentationCount=>presented.Count;
        public IEnumerable<ulong> RetainedImageBlobIds=>presented.Values.SelectMany(frame=>frame.Ids).Distinct();
        public IEnumerable<ulong> PendingImageBlobIds=>pending.Values.SelectMany(frame=>frame.Ids).Distinct();
        public IEnumerable<ulong> ImageBlobIds=>RetainedImageBlobIds.Concat(PendingImageBlobIds).Distinct();
        sealed class Frame
        {
            public SceneEntity Entity;
            public GridParameters Parameters;
            public ulong[] Ids;
            public MaterialPropertyBlock[] Properties;
        }
        readonly Dictionary<PresentationKey,Frame> desired=new Dictionary<PresentationKey,Frame>();
        readonly Dictionary<PresentationKey,Frame> pending=new Dictionary<PresentationKey,Frame>();
        readonly Dictionary<PresentationKey,Frame> presented=new Dictionary<PresentationKey,Frame>();
        readonly HashSet<ulong> unavailable=new HashSet<ulong>();
        ImagePanelRenderer images;
        bool playing;
        public bool Playing{get=>playing;set{if(playing==value)return;playing=value;CancelObsoletePlayback();}}
        void Awake()
        {
            if(material!=null)material=Instantiate(material);
            else{var shader=Shader.Find("RerunXR/GridMap");if(shader!=null)material=new Material(shader);}
            if(material!=null)material.enableInstancing=true;
        }
        static Frame Create(SceneEntity entity)
        {
            var p=GridParameters.Read(entity.Parameters,entity.blob_ids);
            return new Frame{Entity=entity,Parameters=p,Ids=p.Tiles.Select(tile=>tile.BlobId).Distinct().ToArray(),Properties=p.Tiles.Select(_=>new MaterialPropertyBlock()).ToArray()};
        }
        static bool Same(Frame first,Frame second)=>first.Ids.SequenceEqual(second.Ids);
        void Stage()
        {
            foreach(var pair in desired)
            {
                if(presented.TryGetValue(pair.Key,out var old)&&Same(old,pair.Value))
                {
                    // A held immutable texture follows current Rerun transform/style.
                    // When showing an older texture, its calibration stays immutable.
                    presented[pair.Key]=pair.Value;continue;
                }
                if(!pending.ContainsKey(pair.Key)&&!pair.Value.Ids.Any(id=>unavailable.Contains(id)))pending[pair.Key]=pair.Value;
            }
            images?.SetPriorityReferences(this,PendingImageBlobIds);
        }
        public void SetScene(IEnumerable<SceneEntity> entities,long revision)
        {
            desired.Clear();foreach(var entity in entities)desired.Add(entity.Key,Create(entity));
            foreach(var key in pending.Keys.Where(key=>!desired.ContainsKey(key)).ToArray())pending.Remove(key);
            foreach(var key in presented.Keys.Where(key=>!desired.ContainsKey(key)).ToArray())presented.Remove(key);
            if(!Playing){pending.Clear();presented.Clear();}
            var required=new HashSet<ulong>(desired.Values.Concat(pending.Values).Concat(presented.Values).SelectMany(frame=>frame.Ids));
            unavailable.RemoveWhere(id=>!required.Contains(id));
            Revision=revision;Stage();RefreshBorrows();
        }
        public void CancelObsoletePlayback()
        {
            pending.Clear();presented.Clear();unavailable.Clear();images?.ReleaseBorrowed(this);Stage();
        }
        public void CancelUnavailable(ulong id)
        {
            var affected=pending.Where(pair=>pair.Value.Ids.Contains(id)).Select(pair=>pair.Key).ToArray();
            if(affected.Length==0)return;
            unavailable.Add(id);foreach(var key in affected)pending.Remove(key);Stage();
        }
        void RefreshBorrows()
        {
            if(images==null)return;
            images.ReleaseBorrowed(this);
            foreach(var id in RetainedImageBlobIds)images.Borrow(this,id);
        }
        public void ApplyTextures(ImagePanelRenderer owner)
        {
            if(images!=owner){images?.ReleaseBorrowed(this);images?.SetPriorityReferences(this,Array.Empty<ulong>());images=owner;}
            Stage();
            foreach(var pair in pending.ToArray())
            {
                var frame=pair.Value;
                var failed=frame.Ids.FirstOrDefault(id=>images.Failure(id)!=null);
                if(failed!=0){unavailable.Add(failed);pending.Remove(pair.Key);continue;}
                if(frame.Ids.Any(id=>images.Get(id)==null))continue;
                presented[pair.Key]=desired.TryGetValue(pair.Key,out var current)&&Same(frame,current)?current:frame;
                pending.Remove(pair.Key);CompletedPresentationCount++;
            }
            Stage();RefreshBorrows();
        }
        public bool TryPresented(PresentationKey key,out SceneEntity entity)
        {
            entity=null;if(!presented.TryGetValue(key,out var frame))return false;entity=frame.Entity;return true;
        }
        public bool TryRootBounds(out Bounds bounds)=>TryRootBounds(null,out bounds);
        public bool TryRootBounds(uint? source,out Bounds bounds)
        {
            bounds=default;bool any=false;foreach(var frame in presented.Values){if(source.HasValue&&source.Value!=frame.Entity.entity_idx)continue;foreach(var corner in frame.Parameters.Quad){var point=Point(corner);if(!any){bounds=new Bounds(point,Vector3.zero);any=true;}else bounds.Encapsulate(point);}}return any;
        }
        static Vector3 Point(double[] values)=>new Vector3((float)values[0],(float)values[1],(float)values[2]);
        public static Bounds BoundsFor(GridParameters.Tile tile,Matrix4x4 display)
        {
            var bounds=new Bounds(display.MultiplyPoint3x4(Point(tile.Quad[0])),Vector3.zero);
            foreach(var corner in tile.Quad.Skip(1))bounds.Encapsulate(display.MultiplyPoint3x4(Point(corner)));
            bounds.Expand(.001f);return bounds;
        }
        void LateUpdate(){if(points?.SpatialViews==null&&!PresentationTime.Capturing)RenderPass();}
        public void RenderPass()
        {
            VisibleDrawCount=0;if(images!=null)ApplyTextures(images);
            if(material==null||points==null||motion==null||!motion.ContentReady||motion.Visibility==WorkspaceVisibility.Hidden)return;

            var orders=presented.Values.Select(frame=>frame.Parameters.DrawOrder).Distinct().OrderBy(order=>order).ToArray();
            var zero=orders.Count(order=>order<0);
            foreach(var frame in presented.Values.OrderBy(frame=>frame.Parameters.DrawOrder))
            {
                if(!points.Allows(frame.Entity.view_id))continue;var display=points.SceneMatrixFor(frame.Entity.view_id);
                var p=frame.Parameters;
                var depthRank=p.DepthOffset??(p.DrawOrder==0?0:Array.IndexOf(orders,p.DrawOrder)-zero+(p.DrawOrder>0&&!orders.Contains(0)?1:0));
                for(int index=0;index<p.Tiles.Length;index++)
                {
                    var tile=p.Tiles[index];var resource=images.Get(tile.BlobId);if(resource==null)continue;
                    var props=frame.Properties[index];props.SetMatrix("_Scene",display);points.BindCircleClip(props,RenderCamera);
                    for(int corner=0;corner<4;corner++)props.SetVector("_P"+corner,new Vector4((float)tile.Quad[corner][0],(float)tile.Quad[corner][1],(float)tile.Quad[corner][2],1));
                    props.SetVector("_UvRect",new Vector4(tile.UvRect[0],tile.UvRect[1],tile.UvRect[2],tile.UvRect[3]));
                    props.SetTexture("_MainTex",resource.Texture);props.SetVector("_TextureSize",new Vector4(resource.Texture.width,resource.Texture.height,0,0));
                    props.SetInteger("_FilterMin",p.FilterMin);props.SetInteger("_FilterMag",p.FilterMag);
                    props.SetFloat("_Opacity",p.Opacity*motion.Opacity);props.SetFloat("_DrawOrder",depthRank);
                    Graphics.RenderPrimitives(new RenderParams(material){matProps=props,worldBounds=BoundsFor(tile,display),camera=(RenderCamera!=null?RenderCamera:points.RenderCamera),layer=RenderCamera!=null?RenderLayer:points.DrawLayer,shadowCastingMode=ShadowCastingMode.Off,receiveShadows=false},MeshTopology.Triangles,6);VisibleDrawCount++;
                }
            }
        }
        public void InvalidateScene(){Revision=-1;}
        public void ResetScene()
        {
            desired.Clear();pending.Clear();presented.Clear();unavailable.Clear();images?.ReleaseBorrowed(this);images?.SetPriorityReferences(this,Array.Empty<ulong>());Revision=-1;VisibleDrawCount=0;CompletedPresentationCount=0;
        }
        void OnDestroy(){ResetScene();if(material!=null)Destroy(material);}
    }
}
