using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using RerunXR.Client;
using UnityEngine.Rendering;

namespace RerunXR.Presentation
{
    public sealed class RoboticsMeshRenderer : MonoBehaviour
    {
        public Material material;
        public int RenderLayer;
        public PointRenderer points;
        public MotionSystem motion;
        public readonly List<ulong> Visible = new List<ulong>();
        ImagePanelRenderer images;
        sealed class Group
        {
            public MeshDrawParameters Parameters;
            public SceneEntity Source;
            public readonly HashSet<ulong> Validated = new HashSet<ulong>();
        }
        sealed class Draw
        {
            public PresentationKey Key; public ulong BlobId; public Matrix4x4 RootFromMesh;
            public int Rank,Generation; public Group Group; public MeshDraw Source;
            public readonly MaterialPropertyBlock Properties = new MaterialPropertyBlock();
        }
        readonly Dictionary<(PresentationKey,int),Draw> retained = new Dictionary<(PresentationKey,int),Draw>();
        readonly List<Draw> active = new List<Draw>();
        readonly HashSet<ulong> visibleMembership = new HashSet<ulong>();
        readonly Stack<Draw> recycled = new Stack<Draw>();
        IEnumerable<SceneEntity> lastScene;
        int generation;
        public int PresentationDraws => active.Count;
        public int LastRenderedDraws { get; private set; }
        public void SetScene(IEnumerable<SceneEntity> values, ImagePanelRenderer imageRenderer)
        {
            if(ReferenceEquals(lastScene,values)&&images==imageRenderer)return;
            var staged=new List<(PresentationKey,MeshDraw,Group)>();
            foreach(var entity in values){
                if(entity.kind!="mesh")continue;
                var parameters=MeshDrawParameters.Read(entity.Parameters,entity.blob_ids,entity.resource_blob_ids);
                if(staged.Count+parameters.Draws.Count>MeshDrawParameters.MaximumDraws)throw new InvalidDataException("Visible canonical mesh placements exceed32768");
                var group=new Group{Parameters=parameters,Source=entity};
                foreach(var draw in parameters.Draws)staged.Add((entity.Key,draw,group));
            }
            images=imageRenderer;lastScene=values;
            if(generation==int.MaxValue){foreach(var state in retained.Values)state.Generation=0;generation=0;}
            generation++;active.Clear();Visible.Clear();visibleMembership.Clear();
            var ordinals=new Dictionary<PresentationKey,int>();
            foreach(var item in staged){
                ordinals.TryGetValue(item.Item1,out var ordinal);ordinals[item.Item1]=ordinal+1;
                var key=(item.Item1,ordinal);
                if(!retained.TryGetValue(key,out var state)){state=recycled.Count>0?recycled.Pop():new Draw();retained.Add(key,state);}
                state.Key=item.Item1;state.Source=item.Item2;state.BlobId=item.Item2.BlobId;state.RootFromMesh=Matrix(item.Item2.RootFromMesh);state.Rank=item.Item2.LinearRank;state.Group=item.Item3;state.Generation=generation;active.Add(state);
                if(visibleMembership.Add(state.BlobId))Visible.Add(state.BlobId);
            }
            var stale=new List<(PresentationKey,int)>();foreach(var item in retained)if(item.Value.Generation!=generation)stale.Add(item.Key);
            foreach(var key in stale){var state=retained[key];retained.Remove(key);state.Properties.Clear();state.Group=null;if(recycled.Count<256)recycled.Push(state);}
        }
        Material opaqueMaterial;
        void Awake() {opaqueMaterial=new Material(Resources.Load<Shader>("MeshesOpaque")){enableInstancing=true}; material=material==null?new Material(Shader.Find("RerunXR/Meshes")):Instantiate(material);material.enableInstancing=true; }
        void UpdateMembership(){visibleMembership.Clear();foreach(var id in Visible)visibleMembership.Add(id);}
        void LateUpdate(){if(points?.SpatialViews==null&&!PresentationTime.Capturing)RenderPass();}
        public void RenderPass()
        {
            LastRenderedDraws=0;
            if(points==null||motion==null||motion.Visibility==WorkspaceVisibility.Hidden)return;

            UpdateMembership();
            foreach(var draw in active){
                if(!points.Allows(draw.Key.ViewId)||!visibleMembership.Contains(draw.BlobId)||(draw.Source.Poses==null&&draw.Rank<2))continue;
                var scene=points.SceneMatrixFor(draw.Key.ViewId);
                var resource=points.Residency.Mesh(draw.BlobId);if(resource==null)continue;
                var pose=Resolve(draw);if(draw.Source.Poses!=null&&pose==null)continue;
                if(!draw.Group.Validated.Contains(draw.BlobId)){
                    // Wait for every pose used by this immutable geometry before caching validation.
                    var complete=true;foreach(var placement in draw.Group.Parameters.Draws)if(placement.BlobId==draw.BlobId&&placement.Poses?.PoseBlobId is ulong needed&&points.PoseResources.Get(needed)==null){complete=false;break;}
                    if(!complete)continue;
                    draw.Group.Parameters.ValidateTile(draw.BlobId,resource.Tile,id=>points.PoseResources.Get(id)?.Wire);draw.Group.Validated.Add(draw.BlobId);
                }
                var texture=resource.Tile.TextureBlobId==0?null:images?.Get(resource.Tile.TextureBlobId)?.Texture;
                if(resource.Tile.TextureBlobId!=0&&texture==null)continue;
                var source=draw.Source;var posed=source.Poses!=null;
                BindDraw(draw.Properties,resource,texture,scene*(posed?Matrix(source.Poses.RootFromGeometry):draw.RootFromMesh),motion.Opacity,Mirrored(scene));
                points.BindCircleClip(draw.Properties);
                draw.Properties.SetInteger("_PoseEnabled",posed?1:0);
                draw.Properties.SetMatrix("_GeometryFromMesh",posed?Matrix(source.GeometryFromMesh):Matrix4x4.identity);
                InstancePoseResources.Bind(draw.Properties,points.PoseResources,pose);
                var bounds=DrawBounds(draw,resource.Tile,pose,scene);
                var parameters=new RenderParams(motion.Opacity>=.999f&&resource.Tile.AlbedoFactor[3]==255&&(resource.Tile.TextureBlobId==0||images?.Get(resource.Tile.TextureBlobId)?.Tile.Format==ImageTile.Jpeg)?opaqueMaterial:material){layer=points.DrawLayer,camera=points.RenderCamera,matProps=draw.Properties,worldBounds=bounds,shadowCastingMode=ShadowCastingMode.Off,receiveShadows=false};
                DrawIndexed(parameters,resource,Math.Max(1,pose?.Wire.Count??0));LastRenderedDraws++;
            }
        }
        /// <summary>Use the original index stream so shared vertices can hit the GPU post-transform cache.</summary>
        public static void DrawIndexed(RenderParams parameters,GpuResidency.MeshResource resource,int instances=1)
        {
            parameters.matProps.SetInteger("_MeshIndexed",1);
            Graphics.RenderPrimitivesIndexed(parameters,MeshTopology.Triangles,resource.Buffer,resource.Tile.Indices,resource.Tile.IndicesOffset/4,instances);
        }
        public IEnumerable<PickDraw> PickDraws(uint viewId)
        {
            UpdateMembership();foreach(var draw in active){if(draw.Key.ViewId!=viewId||!visibleMembership.Contains(draw.BlobId)||(draw.Source.Poses==null&&draw.Rank<2))continue;
                var resource=points.Residency.Mesh(draw.BlobId);if(resource==null||resource.Tile.AlbedoFactor[3]==0)continue;var pose=Resolve(draw);if(draw.Source.Poses!=null&&pose==null)continue;
                var count=Math.Max(1,pose?.Wire.Count??0);for(var i=0;i<count;i++){
                    var root=draw.RootFromMesh;if(draw.Source.Poses!=null){var affine=new double[12];if(pose!=null&&pose.Wire.Count>0)pose.Wire.Affine(i,affine);else Array.Copy(PoseDrawParameters.Identity,affine,12);root=Matrix(draw.Source.Poses.RootFromGeometry)*Matrix(affine)*Matrix(draw.Source.GeometryFromMesh);}
                    var tile=resource.Tile;var lo=new Vector3(tile.Min[0],tile.Min[1],tile.Min[2]);var hi=new Vector3(tile.Max[0],tile.Max[1],tile.Max[2]);yield return new PickDraw{Entity=draw.Group.Source,BlobId=draw.BlobId,Kind=PickPrimitiveKind.Mesh,Mesh=tile,Texture=tile.TextureBlobId==0?null:images?.Get(tile.TextureBlobId)?.Texture,TextureBlobId=tile.TextureBlobId,TextureOpaque=tile.TextureBlobId!=0&&images?.Get(tile.TextureBlobId)?.Tile.Format==ImageTile.Jpeg,Buffer=resource.Buffer,Count=tile.Indices/3,RootFromGeometry=root,Scene=points.SceneMatrixFor(viewId),LocalBounds=new Bounds((lo+hi)*.5f,hi-lo),PoseIndex=(uint)i};
                }
            }
        }
        public bool TryRootBounds(out Vector3 min,out Vector3 max)=>TryRootBounds(null,null,out min,out max);
        public bool TryRootBounds(PresentationKey key,out Vector3 min,out Vector3 max)=>TryRootBounds(key,null,out min,out max);
        public bool TryRootBounds(uint entityIndex,out Vector3 min,out Vector3 max)=>TryRootBounds(null,entityIndex,out min,out max);
        bool TryRootBounds(PresentationKey? key,uint? entityIndex,out Vector3 min,out Vector3 max)
        {
            min=Vector3.one*float.PositiveInfinity;max=Vector3.one*float.NegativeInfinity;var found=false;UpdateMembership();
            foreach(var draw in active){
                if(!visibleMembership.Contains(draw.BlobId)||key.HasValue&&!draw.Key.Equals(key.Value)||entityIndex.HasValue&&draw.Key.EntityIndex!=entityIndex.Value)continue;
                var resource=points?.Residency.Mesh(draw.BlobId);if(resource==null)continue;
                var pose=Resolve(draw);if(draw.Source.Poses!=null&&pose==null)continue;
                var bounds=DrawBounds(draw,resource.Tile,pose,Matrix4x4.identity);min=Vector3.Min(min,bounds.min);max=Vector3.Max(max,bounds.max);found=true;
            }
            if(!found)min=max=default;return found;
        }
        InstancePoseResources.Resource Resolve(Draw draw)
        {
            if(!(draw.Source.Poses?.PoseBlobId is ulong id))return null;
            var resource=points?.PoseResources.Get(id);if(resource!=null)draw.Source.Poses.Validate(resource.Wire);return resource;
        }
        readonly double[] local=new double[12],rootPose=new double[12],composed=new double[12];
        Bounds DrawBounds(Draw draw,MeshTile tile,InstancePoseResources.Resource resource,Matrix4x4 presentation)
        {
            if(draw.Source.Poses==null)return BoundsOf(presentation*draw.RootFromMesh,tile.Min,tile.Max);
            var result=new Bounds();var first=true;
            for(var index=0;index<Math.Max(1,resource.Wire.Count);index++){
                if(resource.Wire.Count==0)Array.Copy(PoseDrawParameters.Identity,local,12);else resource.Wire.Affine(index,local);
                PoseDrawParameters.Compose(draw.Source.Poses.RootFromGeometry,local,rootPose);
                PoseDrawParameters.Compose(rootPose,draw.Source.GeometryFromMesh,composed);
                var bounds=BoundsOf(presentation*Matrix(composed),tile.Min,tile.Max);
                if(first){result=bounds;first=false;}else result.Encapsulate(bounds);
            }
            return result;
        }
        static bool Mirrored(Matrix4x4 value)
        {
            double a=value.m00,b=value.m01,c=value.m02,d=value.m10,e=value.m11,f=value.m12,g=value.m20,h=value.m21,i=value.m22;
            return a*(e*i-f*h)-b*(d*i-f*g)+c*(d*h-e*g)<0;
        }
        public static Matrix4x4 Matrix(double[] values)
        {
            if(values==null||values.Length!=12)throw new InvalidDataException("Mesh affine needs12 values");
            var matrix=Matrix4x4.identity;for(var column=0;column<4;column++)for(var row=0;row<3;row++)matrix[row,column]=(float)values[column*3+row];return matrix;
        }
        static Bounds BoundsOf(Matrix4x4 affine,float[] min,float[] max)
        {
            var lo=Vector3.one*float.PositiveInfinity;var hi=Vector3.one*float.NegativeInfinity;
            for(var corner=0;corner<8;corner++){
                var p=affine.MultiplyPoint3x4(new Vector3((corner&1)==0?min[0]:max[0],(corner&2)==0?min[1]:max[1],(corner&4)==0?min[2]:max[2]));
                if(float.IsNaN(p.x)||float.IsInfinity(p.x)||float.IsNaN(p.y)||float.IsInfinity(p.y)||float.IsNaN(p.z)||float.IsInfinity(p.z))throw new InvalidDataException("Transformed mesh bounds exceed render precision");
                lo=Vector3.Min(lo,p);hi=Vector3.Max(hi,p);
            }
            var center=lo*.5f+hi*.5f;var size=hi-lo;if(float.IsInfinity(size.x)||float.IsInfinity(size.y)||float.IsInfinity(size.z))throw new InvalidDataException("Mesh bounds extent exceeds render precision");return new Bounds(center,size);
        }
        /// <summary>Per-placement bindings, shared immutable geometry; basis correction excludes node reflections.</summary>
        public static void BindDraw(MaterialPropertyBlock properties,GpuResidency.MeshResource resource,Texture texture,Matrix4x4 scene,float opacity,bool presentationMirrored)
        {
            properties.SetInteger("_MeshIndexed",0);properties.SetInteger("_PoseEnabled",0);properties.SetInteger("_PoseCount",0);properties.SetBuffer("_Poses",resource.Buffer);properties.SetBuffer("_Mesh",resource.Buffer);properties.SetMatrix("_Scene",scene);properties.SetFloat("_Opacity",opacity);
            properties.SetInteger("_MeshFrontMode",presentationMirrored?2:1);BindMaterial(properties,resource.Tile,texture);
        }
        /// <summary>Production mesh bindings; true integer setters match uint shader uniforms.</summary>
        public static void BindMaterial(MaterialPropertyBlock properties,MeshTile tile,Texture texture)
        {
            properties.SetInteger("_MeshFlags",(int)tile.OptionalFlags);properties.SetInteger("_MeshUvOffset",tile.TexcoordsOffset);properties.SetInteger("_MeshFaceMode",tile.FaceMode);
            var factor=tile.AlbedoFactor;properties.SetColor("_MeshFactor",new Color(factor[0]/255f,factor[1]/255f,factor[2]/255f,factor[3]/255f).linear);properties.SetTexture("_MeshTexture",texture==null?Texture2D.whiteTexture:texture);
        }
        void OnDestroy(){retained.Clear();active.Clear();recycled.Clear();Destroy(material);Destroy(opaqueMaterial);}
    }
}
