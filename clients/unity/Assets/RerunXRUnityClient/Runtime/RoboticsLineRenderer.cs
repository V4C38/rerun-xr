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
        SceneEntity[] presentations;readonly Dictionary<PresentationKey,Matrix4x4> placements=new Dictionary<PresentationKey,Matrix4x4>();
        public void SetScene(IEnumerable<SceneEntity> entities){presentations=entities.Where(entity=>(entity.kind=="lines"||entity.kind=="skeleton")).ToArray();placements.Clear();foreach(var entity in presentations)placements[entity.Key]=RoboticsMeshRenderer.Matrix(PoseDrawParameters.Read(entity.Parameters,entity.resource_blob_ids).RootFromGeometry);}
        public IEnumerable<PickDraw> PickDraws(uint viewId)
        {
            if(presentations==null)yield break;
            foreach(var entity in presentations){if(entity.view_id!=viewId)continue;foreach(var id in entity.blob_ids){if(!Visible.Contains(id))continue;var resource=points.Residency.Line(id);if(resource==null)continue;var tile=resource.Tile;var lo=new Vector3(tile.Min[0],tile.Min[1],tile.Min[2]);var hi=new Vector3(tile.Max[0],tile.Max[1],tile.Max[2]);yield return new PickDraw{Entity=entity,BlobId=id,Kind=PickPrimitiveKind.Line,Buffer=resource.Buffer,Count=tile.Segments,RadiusScale=LineRadiusScale(points.SceneMatrixFor(viewId),Placement(entity),(string)entity.Parameters["role"]=="pinhole_frustum",(float?)entity.Parameters["radius_scale"]),RootFromGeometry=Placement(entity),Scene=points.SceneMatrixFor(viewId),LocalBounds=new Bounds((lo+hi)*.5f,hi-lo),MaxWorldRadius=tile.ScreenSpace?0:tile.Radius,MaxScreenRadius=tile.ScreenSpace?tile.Radius:0};}}
        }
        void Awake() { material = Instantiate(material); material.enableInstancing = true; }
        void LateUpdate(){RenderPass();}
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
                var viewScene=points.SceneMatrixFor(draw.Item1);resource.Properties.SetMatrix("_Scene",viewScene*draw.Item3);resource.Properties.SetFloat("_RadiusScale",LineRadiusScale(viewScene,draw.Item3,draw.Item4,draw.Item5));
                var parameters = new RenderParams(material) { camera=points.RenderCamera, layer = points.DrawLayer, matProps = resource.Properties, worldBounds = new Bounds(motion.targetPosition, Vector3.one * 10000), shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false };
                Graphics.RenderPrimitives(parameters, MeshTopology.Triangles, resource.Tile.Segments * 6);
            }
        }
        static float LineRadiusScale(Matrix4x4 scene,Matrix4x4 placement,bool radiusInRoot=false,float? sourceScale=null) {
            var workspace=new Vector3(scene.m00,scene.m01,scene.m02).magnitude;
            var x=placement.MultiplyVector(Vector3.right).magnitude;var y=placement.MultiplyVector(Vector3.up).magnitude;var z=placement.MultiplyVector(Vector3.forward).magnitude;
            return sourceScale.HasValue?workspace*sourceScale.Value:radiusInRoot?workspace:workspace*Mathf.Pow(x*y*z,.3333f);
        }
        Matrix4x4 Placement(SceneEntity entity)=>placements.TryGetValue(entity.Key,out var matrix)?matrix:Matrix4x4.identity;
        IEnumerable<(uint,ulong,Matrix4x4,bool,float?)> Draws(){if(presentations==null){foreach(var id in Visible)yield return (0,id,Matrix4x4.identity,false,null);yield break;}foreach(var entity in presentations)foreach(var id in entity.blob_ids)if(Visible.Contains(id))yield return (entity.view_id,id,Placement(entity),(string)entity.Parameters["role"]=="pinhole_frustum",(float?)entity.Parameters["radius_scale"]);}
        void OnDestroy() { Destroy(material); }
    }
}
