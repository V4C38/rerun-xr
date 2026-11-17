using System.Collections.Generic;
using System.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.Rendering;

namespace RerunXR.Presentation
{
    public sealed class RoboticsLineRenderer : MonoBehaviour
    {
        public Material material;
        public int RenderLayer;
        public PointRenderer points;
        public MotionSystem motion;
        public readonly List<ulong> Visible = new List<ulong>();
        readonly Dictionary<(PresentationKey,ulong),AxisPresentation> axisMetadata=new Dictionary<(PresentationKey,ulong),AxisPresentation>();
        WorkspacePresenter workspace;
        readonly Dictionary<uint,(int Frame,float Length)> regions=new Dictionary<uint,(int,float)>();
        readonly Dictionary<(PresentationKey,ulong),Matrix4x4[]> axisPlacements=new Dictionary<(PresentationKey,ulong),Matrix4x4[]>();
        SceneEntity[] presentations;readonly Dictionary<PresentationKey,Matrix4x4> placements=new Dictionary<PresentationKey,Matrix4x4>();
        public void SetScene(IEnumerable<SceneEntity> entities){
            var incoming=entities.Where(entity=>(entity.kind=="lines"||entity.kind=="skeleton")).ToArray();
            var axes=new Dictionary<(PresentationKey,ulong),Matrix4x4[]>();var metadata=new Dictionary<(PresentationKey,ulong),AxisPresentation>();
            foreach(var entity in incoming)foreach(var draw in AxisPresentation.ReadDraws(entity.Parameters,entity.blob_ids)){axes.Add((entity.Key,draw.Key),draw.Value.RootFromAxes.Select(RoboticsMeshRenderer.Matrix).ToArray());metadata.Add((entity.Key,draw.Key),draw.Value);}
            presentations=incoming;placements.Clear();axisPlacements.Clear();axisMetadata.Clear();regions.Clear();foreach(var item in axes)axisPlacements.Add(item.Key,item.Value);foreach(var item in metadata)axisMetadata.Add(item.Key,item.Value);
            foreach(var entity in presentations)placements[entity.Key]=RoboticsMeshRenderer.Matrix(PoseDrawParameters.Read(entity.Parameters,entity.resource_blob_ids).RootFromGeometry);
        }
        IEnumerable<(Matrix4x4 Matrix,uint Instance,bool Axis)> Placements(SceneEntity entity,ulong blob){if(axisPlacements.TryGetValue((entity.Key,blob),out var draws)){var metadata=axisMetadata[(entity.Key,blob)];float region=metadata.SceneFallback?RegionLength(entity.view_id):0;float scale=metadata.SceneFallback&&region>0?region*metadata.FallbackScale/metadata.Length:1;for(int i=0;i<draws.Length;i++)yield return(draws[i]*Matrix4x4.Scale(Vector3.one*scale),(uint)i,true);}else yield return(Placement(entity),0,false);}
        public IEnumerable<PickDraw> PickDraws(uint viewId)
        {
            if(presentations==null)yield break;
            foreach(var entity in presentations){if(entity.view_id!=viewId)continue;foreach(var id in entity.blob_ids)foreach(var draw in Placements(entity,id)){if(!Visible.Contains(id))continue;var resource=points.Residency.Line(id);if(resource==null)continue;var tile=resource.Tile;var lo=new Vector3(tile.Min[0],tile.Min[1],tile.Min[2]);var hi=new Vector3(tile.Max[0],tile.Max[1],tile.Max[2]);yield return new PickDraw{Entity=entity,BlobId=id,Kind=PickPrimitiveKind.Line,Buffer=resource.Buffer,Count=tile.Segments,RadiusScale=LineRadiusScale(points.SceneMatrixFor(viewId),draw.Matrix,(string)entity.Parameters["role"]=="pinhole_frustum",(float?)entity.Parameters["radius_scale"]),RootFromGeometry=draw.Matrix,Scene=points.SceneMatrixFor(viewId),LocalBounds=new Bounds((lo+hi)*.5f,hi-lo),MaxWorldRadius=tile.MaxWorldRadius*(draw.Axis?3:1),MaxScreenRadius=tile.MaxScreenRadius*(draw.Axis?3:1),AxisArrows=draw.Axis,PoseIndex=0};}}
        }
        /// Conservative recorded-root bounds, including transformed world radii. UI radii
        /// stay camera-dependent and are admitted separately by the production pick envelope.
        public bool TryRootBounds(uint? entityIndex,out Bounds result)
        {
            result=default;bool found=false;
            if(presentations==null)return false;
            foreach(var entity in presentations){if(entityIndex.HasValue&&entity.entity_idx!=entityIndex.Value)continue;
                foreach(var id in entity.blob_ids)foreach(var draw in Placements(entity,id)){if(!Visible.Contains(id))continue;var tile=points.Residency.Line(id)?.Tile;if(tile==null)continue;
                    var animated=points.Motion.Get(entity,id);var matrix=draw.Matrix;var lo=new Vector3(tile.Min[0],tile.Min[1],tile.Min[2]);var hi=new Vector3(tile.Max[0],tile.Max[1],tile.Max[2]);
                    if(animated!=null){lo=animated.Bounds.min;hi=animated.Bounds.max;}
                    var radius=tile.MaxWorldRadius*(LineRadiusScale(Matrix4x4.identity,matrix,(string)entity.Parameters["role"]=="pinhole_frustum",(float?)entity.Parameters["radius_scale"]));
                    if(draw.Axis&&axisMetadata[(entity.Key,id)].Fallback){lo=hi=Vector3.zero;}
                    var bounds=new Bounds(matrix.MultiplyPoint3x4((lo+hi)*.5f),Vector3.zero);
                    for(int corner=0;corner<8;corner++)bounds.Encapsulate(matrix.MultiplyPoint3x4(new Vector3((corner&1)==0?lo.x:hi.x,(corner&2)==0?lo.y:hi.y,(corner&4)==0?lo.z:hi.z)));
                    bounds.Expand(radius*2);if(!found){result=bounds;found=true;}else result.Encapsulate(bounds);
                }
            }
            return found;
        }
        void Awake() { workspace=points!=null?points.GetComponentInParent<WorkspacePresenter>():null;material = Instantiate(material); material.enableInstancing = true; }
        void LateUpdate(){if(points?.SpatialViews==null&&!PresentationTime.Capturing)RenderPass();}
        public void RenderPass()
        {
            if (motion.Visibility == WorkspaceVisibility.Hidden) return;
            material.SetMatrix("_Scene", transform.localToWorldMatrix * points.wireToUnity * Matrix4x4.Translate(-points.recordingCenter));
            material.SetFloat("_Opacity", motion.Opacity);
            foreach (var draw in Draws())
            {
                var id=draw.Item2;
                if(!points.Allows(draw.Item1))continue;
                var resource = points.Residency.Line(id); if (resource == null) continue;
                var source=presentations?.FirstOrDefault(e=>e.view_id==draw.Item1&&e.blob_ids.Contains(id));var drawMaterial=points.Motion.Bind(resource.Properties,source,id,material);points.BindCircleClip(resource.Properties);resource.Properties.SetInteger("_AxisArrows",draw.Item6?1:0);var viewScene=points.SceneMatrixFor(draw.Item1);resource.Properties.SetMatrix("_Scene",viewScene*draw.Item3);resource.Properties.SetFloat("_RadiusScale",LineRadiusScale(viewScene,draw.Item3,draw.Item4,draw.Item5));
                var parameters = new RenderParams(drawMaterial) { camera=points.RenderCamera, layer = points.DrawLayer, matProps = resource.Properties, worldBounds = new Bounds(motion.targetPosition, Vector3.one * 10000), shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false };
                Graphics.RenderPrimitives(parameters, MeshTopology.Triangles, checked(resource.Tile.Segments * 21));
            }
        }
        float RegionLength(uint view){
            if(regions.TryGetValue(view,out var entry)&&entry.Frame==Time.frameCount)return entry.Length;
            bool found=false;var region=new Bounds();
            void Add(PickDraw draw){var matrix=draw.RootFromGeometry;var lo=draw.LocalBounds.min;var hi=draw.LocalBounds.max;for(int c=0;c<8;c++){var point=matrix.MultiplyPoint3x4(new Vector3((c&1)==0?lo.x:hi.x,(c&2)==0?lo.y:hi.y,(c&4)==0?lo.z:hi.z));if(!found){region=new Bounds(point,Vector3.zero);found=true;}else region.Encapsulate(point);}}
            if(points!=null)foreach(var draw in points.PickDraws(view))Add(draw);
            if(workspace==null&&points!=null)workspace=points.GetComponentInParent<WorkspacePresenter>();
            if(workspace?.meshes!=null)foreach(var draw in workspace.meshes.PickDraws(view))Add(draw);
            if(workspace?.instances!=null&&points.RenderCamera!=null)foreach(var draw in workspace.instances.PickDraws(view,points.RenderCamera))Add(draw);
            if(workspace?.depths!=null)foreach(var draw in workspace.depths.PickDraws(view))Add(draw);
            if(workspace?.voxels!=null)foreach(var draw in workspace.voxels.PickDraws(view))Add(draw);
            if(workspace?.Session?.Scene!=null)foreach(var entity in workspace.Session.Scene.Representations){if(entity.view_id!=view||entity.Parameters["axes_draws"]!=null)continue;var low=entity.Parameters["bounds_min"]as Newtonsoft.Json.Linq.JArray;var high=entity.Parameters["bounds_max"]as Newtonsoft.Json.Linq.JArray;if(low?.Count==3&&high?.Count==3){var lo=new Vector3((float)low[0],(float)low[1],(float)low[2]);var hi=new Vector3((float)high[0],(float)high[1],(float)high[2]);Add(new PickDraw{RootFromGeometry=Matrix4x4.identity,LocalBounds=new Bounds((lo+hi)*.5f,hi-lo)});}}
            if(presentations!=null)foreach(var entity in presentations)if(entity.view_id==view)foreach(var id in entity.blob_ids){if(axisPlacements.TryGetValue((entity.Key,id),out var axisFrames)){var axisTile=points.Residency.Line(id)?.Tile;if(axisTile!=null){var metadata=axisMetadata[(entity.Key,id)];var lo=metadata.Fallback?Vector3.zero:new Vector3(axisTile.Min[0],axisTile.Min[1],axisTile.Min[2]);var hi=metadata.Fallback?Vector3.zero:new Vector3(axisTile.Max[0],axisTile.Max[1],axisTile.Max[2]);foreach(var frame in axisFrames)Add(new PickDraw{RootFromGeometry=frame,LocalBounds=new Bounds((lo+hi)*.5f,hi-lo)});}continue;}var tile=points.Residency.Line(id)?.Tile;if(tile!=null)Add(new PickDraw{RootFromGeometry=Placement(entity),LocalBounds=new Bounds((new Vector3(tile.Min[0],tile.Min[1],tile.Min[2])+new Vector3(tile.Max[0],tile.Max[1],tile.Max[2]))*.5f,new Vector3(tile.Max[0]-tile.Min[0],tile.Max[1]-tile.Min[1],tile.Max[2]-tile.Min[2]))});}
            float size=region.size.magnitude;float length=found&&size>0&&!float.IsInfinity(size)?size:0;regions[view]=(Time.frameCount,length);return length;
        }
        static float LineRadiusScale(Matrix4x4 scene,Matrix4x4 placement,bool radiusInRoot=false,float? sourceScale=null) {
            var workspace=new Vector3(scene.m00,scene.m01,scene.m02).magnitude;
            var x=placement.MultiplyVector(Vector3.right).magnitude;var y=placement.MultiplyVector(Vector3.up).magnitude;var z=placement.MultiplyVector(Vector3.forward).magnitude;
            return sourceScale.HasValue?workspace*sourceScale.Value:radiusInRoot?workspace:workspace*(float)System.Math.Pow((double)x*y*z,1d/3);
        }
        Matrix4x4 Placement(SceneEntity entity)=>points.Motion.Placement(entity,placements.TryGetValue(entity.Key,out var matrix)?matrix:Matrix4x4.identity);
        IEnumerable<(uint,ulong,Matrix4x4,bool,float?,bool)> Draws(){if(presentations==null){foreach(var id in Visible)yield return (0,id,Matrix4x4.identity,false,null,false);yield break;}foreach(var entity in presentations)foreach(var id in entity.blob_ids)foreach(var draw in Placements(entity,id))if(Visible.Contains(id)&&!(points.SpatialViews?.LookThroughCameraPath==(string)entity.Parameters["entity_path"]&&(string)entity.Parameters["role"]=="pinhole_frustum"))yield return (entity.view_id,id,draw.Matrix,(string)entity.Parameters["role"]=="pinhole_frustum",(float?)entity.Parameters["radius_scale"],draw.Axis);}
        void OnDestroy() { Destroy(material); }
    }
}
