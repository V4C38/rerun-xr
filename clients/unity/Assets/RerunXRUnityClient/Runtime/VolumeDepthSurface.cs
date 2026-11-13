using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    // CanvasRenderer's live native mesh can be recycled before RenderGraph executes.
    // Keep a renderable owned buffer, refreshing only when the UI geometry changes.
    internal sealed class VolumeDepthSurface:MonoBehaviour
    {
        Graphic source;Mesh mesh;bool dirty=true;
        readonly List<Vector3> vertices=new List<Vector3>();
        readonly List<Color32> colors=new List<Color32>();
        readonly List<Vector2> uvs=new List<Vector2>();
        readonly List<int> indices=new List<int>();
        VolumePanelDepth.Draw draw;
        void MarkDirty()=>dirty=true;
        internal static VolumePanelDepth.Draw Capture(Graphic graphic,bool overlay,float opacity)
        {
            var owner=graphic.GetComponent<VolumeDepthSurface>();if(owner==null)owner=graphic.gameObject.AddComponent<VolumeDepthSurface>();
            if(owner.source==null){owner.source=graphic;graphic.RegisterDirtyVerticesCallback(owner.MarkDirty);graphic.RegisterDirtyMaterialCallback(owner.MarkDirty);}
            return owner.Snapshot(overlay,opacity);
        }
        VolumePanelDepth.Draw Snapshot(bool overlay,float opacity)
        {
            if(draw==null)draw=new VolumePanelDepth.Draw{Properties=new MaterialPropertyBlock()};
            if(mesh==null||dirty){
                var live=source.canvasRenderer.GetMesh();if(live==null||live.vertexCount==0)return null;
                if(mesh==null){mesh=new Mesh{name="Owned volume occlusion surface"};mesh.MarkDynamic();}
                live.GetVertices(vertices);live.GetColors(colors);live.GetUVs(0,uvs);live.GetTriangles(indices,0);
                mesh.Clear();mesh.SetVertices(vertices);mesh.SetColors(colors);mesh.SetUVs(0,uvs);mesh.SetTriangles(indices,0);mesh.RecalculateBounds();dirty=false;
            }
            draw.Mesh=mesh;draw.Matrix=source.transform.localToWorldMatrix;
            draw.Properties.SetTexture("_MainTex",source.mainTexture);draw.Properties.SetFloat("_InheritedAlpha",opacity);draw.Properties.SetFloat("_Overlay",overlay?1:0);
            return draw;
        }
        void OnEnable()=>dirty=true;
        void OnDestroy()
        {
            if(source!=null){source.UnregisterDirtyVerticesCallback(MarkDirty);source.UnregisterDirtyMaterialCallback(MarkDirty);}
            if(mesh!=null){if(Application.isPlaying)Destroy(mesh);else DestroyImmediate(mesh);}
        }
    }
}
