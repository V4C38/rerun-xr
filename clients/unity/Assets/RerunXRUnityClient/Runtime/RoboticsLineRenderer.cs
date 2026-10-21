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
        SceneEntity[] presentations;
        public void SetScene(IEnumerable<SceneEntity> entities){presentations=entities.Where(entity=>(entity.kind=="lines"||entity.kind=="skeleton")).ToArray();}
        public IEnumerable<PickDraw> PickDraws(uint viewId)
        {
            if(presentations==null)yield break;
            foreach(var entity in presentations){if(entity.view_id!=viewId)continue;foreach(var id in entity.blob_ids){if(!Visible.Contains(id))continue;var resource=points.Residency.Line(id);if(resource==null)continue;var tile=resource.Tile;var lo=new Vector3(tile.Min[0],tile.Min[1],tile.Min[2]);var hi=new Vector3(tile.Max[0],tile.Max[1],tile.Max[2]);yield return new PickDraw{Entity=entity,BlobId=id,Kind=PickPrimitiveKind.Line,Buffer=resource.Buffer,Count=tile.Segments,RootFromGeometry=Matrix4x4.identity,Scene=points.SceneMatrixFor(viewId),LocalBounds=new Bounds((lo+hi)*.5f,hi-lo),MaxWorldRadius=tile.ScreenSpace?0:tile.Radius,MaxScreenRadius=tile.ScreenSpace?tile.Radius:0};}}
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
                resource.Properties.SetMatrix("_Scene",points.SceneMatrixFor(draw.Item1));
                var parameters = new RenderParams(material) { camera=points.RenderCamera, layer = points.DrawLayer, matProps = resource.Properties, worldBounds = new Bounds(motion.targetPosition, Vector3.one * 10000), shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false };
                Graphics.RenderPrimitives(parameters, MeshTopology.Triangles, resource.Tile.Segments * 6);
            }
        }
        IEnumerable<(uint,ulong)> Draws(){if(presentations==null){foreach(var id in Visible)yield return (0,id);yield break;}foreach(var entity in presentations)foreach(var id in entity.blob_ids)if(Visible.Contains(id))yield return (entity.view_id,id);}
        void OnDestroy() { Destroy(material); }
    }
}
