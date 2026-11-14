using System;
using System.Collections.Generic;
using System.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Presentation
{
    /// <summary>Draw placement belongs to (view, source, brick), while immutable
    /// local MESH buffers are shared by content ID. Promote complete snapshots.</summary>
    public sealed class VoxelBrickRenderer:MonoBehaviour
    {
        public Material material;public PointRenderer points;public MotionSystem motion;public int RenderLayer;
        public Camera RenderCamera;
        public int VisibleDrawCount{get;private set;}
        public int PresentationCount=>presented.Values.Sum(frame=>frame.Draws.Length);
        public long Revision{get;private set;}=-1;
        public long CompletedPresentationCount{get;private set;}
        public IEnumerable<ulong> BlobIds=>presented.Values.Concat(pending.Values).SelectMany(frame=>frame.Ids).Distinct();
        sealed class Draw { public ulong BlobId;public Vector3Int Coordinate;public Matrix4x4 RootFromBrick;public MaterialPropertyBlock Properties=new MaterialPropertyBlock(); }
        sealed class Frame {public SceneEntity Entity;public VoxelParameters Parameters;public ulong[] Ids;public Draw[] Draws;}
        readonly Dictionary<PresentationKey,Frame> desired=new Dictionary<PresentationKey,Frame>(),pending=new Dictionary<PresentationKey,Frame>(),presented=new Dictionary<PresentationKey,Frame>();
        readonly HashSet<ulong> unavailable=new HashSet<ulong>();
        bool playing;
        public bool Playing{get=>playing;set{if(playing==value)return;playing=value;CancelObsoletePlayback();}}
        void Awake(){if(material!=null)material=Instantiate(material);else{var shader=Shader.Find("RerunXR/Voxels");if(shader!=null)material=new Material(shader);}if(material!=null)material.enableInstancing=true;}
        static Frame Create(SceneEntity entity)
        {
            var parameters=VoxelParameters.Read(entity.Parameters);parameters.ValidateReferences(entity.blob_ids);
            var root=Matrix(parameters.RootFromGrid);var scale=Matrix4x4.Scale(new Vector3((float)parameters.VoxelSize[0],(float)parameters.VoxelSize[1],(float)parameters.VoxelSize[2]));
            var draws=parameters.Bricks.Select(brick=>new Draw{BlobId=brick.BlobId,Coordinate=new Vector3Int(brick.Coordinate[0],brick.Coordinate[1],brick.Coordinate[2]),RootFromBrick=root*scale*Matrix4x4.Translate(new Vector3(brick.Coordinate[0]*32f,brick.Coordinate[1]*32f,brick.Coordinate[2]*32f))}).ToArray();
            return new Frame{Entity=entity,Parameters=parameters,Ids=draws.Select(draw=>draw.BlobId).Distinct().ToArray(),Draws=draws};
        }
        static bool Same(Frame a,Frame b)=>a.Draws.Length==b.Draws.Length&&a.Draws.Zip(b.Draws,(x,y)=>x.BlobId==y.BlobId&&x.Coordinate==y.Coordinate).All(equal=>equal);
        void Stage()
        {
            foreach(var pair in desired)
            {
                if(presented.TryGetValue(pair.Key,out var current)&&Same(current,pair.Value)){presented[pair.Key]=pair.Value;continue;}
                if(!pending.ContainsKey(pair.Key)&&!pair.Value.Ids.Any(id=>unavailable.Contains(id)))pending[pair.Key]=pair.Value;
            }
        }
        public void SetScene(IEnumerable<SceneEntity> entities,long revision)
        {
            desired.Clear();foreach(var entity in entities)desired.Add(entity.Key,Create(entity));
            foreach(var key in pending.Keys.Where(key=>!desired.ContainsKey(key)).ToArray())pending.Remove(key);
            foreach(var key in presented.Keys.Where(key=>!desired.ContainsKey(key)).ToArray())presented.Remove(key);
            if(!Playing){pending.Clear();presented.Clear();}
            var required=new HashSet<ulong>(desired.Values.Concat(pending.Values).Concat(presented.Values).SelectMany(frame=>frame.Ids));unavailable.RemoveWhere(id=>!required.Contains(id));Revision=revision;Stage();
        }
        public void CancelObsoletePlayback(){pending.Clear();presented.Clear();unavailable.Clear();Stage();}
        public void CancelUnavailable(ulong id)
        {
            var affected=pending.Where(pair=>pair.Value.Ids.Contains(id)).Select(pair=>pair.Key).ToArray();if(affected.Length==0)return;
            unavailable.Add(id);foreach(var key in affected)pending.Remove(key);Stage();
        }
        public void ApplyResources()
        {
            Stage();foreach(var pair in pending.ToArray())
            {
                if(pair.Value.Ids.Any(id=>points.Residency.Mesh(id)==null))continue;
                presented[pair.Key]=desired.TryGetValue(pair.Key,out var current)&&Same(pair.Value,current)?current:pair.Value;
                pending.Remove(pair.Key);CompletedPresentationCount++;
            }
            Stage();
        }
        public static Matrix4x4 Matrix(double[] columns){var result=Matrix4x4.identity;for(int col=0;col<4;col++)for(int row=0;row<3;row++)result[row,col]=(float)columns[col*3+row];return result;}
        public static Bounds BoundsFor(MeshTile tile,Matrix4x4 matrix){var bounds=new Bounds();for(int corner=0;corner<8;corner++){var p=new Vector3((corner&1)==0?tile.Min[0]:tile.Max[0],(corner&2)==0?tile.Min[1]:tile.Max[1],(corner&4)==0?tile.Min[2]:tile.Max[2]);p=matrix.MultiplyPoint3x4(p);if(corner==0)bounds=new Bounds(p,Vector3.zero);else bounds.Encapsulate(p);}return bounds;}
        public bool TryRootBounds(out Bounds bounds)=>TryRootBounds(null,out bounds);
        public bool TryRootBounds(uint? source,out Bounds bounds)
        {
            bounds=default;bool any=false;foreach(var frame in presented.Values)
            {
                if(source.HasValue&&source.Value!=frame.Entity.entity_idx)continue;
                if(frame.Draws.Length>0&&frame.Parameters.BoundsMin.Length==3)
                {
                    var lo=frame.Parameters.BoundsMin;var hi=frame.Parameters.BoundsMax;var next=new Bounds(new Vector3((float)lo[0],(float)lo[1],(float)lo[2]),Vector3.zero);next.Encapsulate(new Vector3((float)hi[0],(float)hi[1],(float)hi[2]));if(!any){bounds=next;any=true;}else bounds.Encapsulate(next);continue;
                }
                foreach(var draw in frame.Draws){var resource=points.Residency.Mesh(draw.BlobId);if(resource==null)continue;var next=BoundsFor(resource.Tile,draw.RootFromBrick);if(!any){bounds=next;any=true;}else bounds.Encapsulate(next);}
            }
            return any;
        }
        public IEnumerable<PickDraw> PickDraws(uint viewId)
        {
            foreach(var frame in presented.Values){if(frame.Entity.view_id!=viewId||frame.Parameters.Opacity<=0)continue;foreach(var draw in frame.Draws){var resource=points.Residency.Mesh(draw.BlobId);if(resource==null)continue;var tile=resource.Tile;var lo=new Vector3(tile.Min[0],tile.Min[1],tile.Min[2]);var hi=new Vector3(tile.Max[0],tile.Max[1],tile.Max[2]);yield return new PickDraw{Entity=frame.Entity,BlobId=draw.BlobId,Kind=PickPrimitiveKind.Voxel,Mesh=tile,Buffer=resource.Buffer,Count=tile.Indices/3,RootFromGeometry=draw.RootFromBrick,Scene=points.SceneMatrixFor(viewId),LocalBounds=new Bounds((lo+hi)*.5f,hi-lo)};}}
        }
        void LateUpdate(){if(points?.SpatialViews==null&&!PresentationTime.Capturing)RenderPass();}
        public void RenderPass()
        {
            VisibleDrawCount=0;if(points==null||motion==null)return;ApplyResources();
            if(material==null||!motion.ContentReady||motion.Visibility==WorkspaceVisibility.Hidden)return;

            foreach(var frame in presented.Values)foreach(var draw in frame.Draws)
            {
                if(!points.Allows(frame.Entity.view_id))continue;
                var resource=points.Residency.Mesh(draw.BlobId);if(resource==null)continue;
                var matrix=points.SceneMatrixFor(frame.Entity.view_id)*draw.RootFromBrick;draw.Properties.SetBuffer("_Mesh",resource.Buffer);draw.Properties.SetMatrix("_Scene",matrix);draw.Properties.SetFloat("_Opacity",motion.Opacity*frame.Parameters.Opacity);points.BindCircleClip(draw.Properties,RenderCamera);
                Graphics.RenderPrimitives(new RenderParams(material){matProps=draw.Properties,worldBounds=BoundsFor(resource.Tile,matrix),camera=(RenderCamera!=null?RenderCamera:points.RenderCamera),layer=RenderCamera!=null?RenderLayer:points.DrawLayer,shadowCastingMode=ShadowCastingMode.Off,receiveShadows=false},MeshTopology.Triangles,resource.Tile.Indices);VisibleDrawCount++;
            }
        }
        public void InvalidateScene(){Revision=-1;}
        public void ResetScene(){desired.Clear();pending.Clear();presented.Clear();unavailable.Clear();VisibleDrawCount=0;CompletedPresentationCount=0;Revision=-1;}
        void OnDestroy(){ResetScene();if(material!=null)Destroy(material);}
    }
}
