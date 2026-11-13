using UnityEngine;
using System.Collections.Generic;
namespace RerunXR.Presentation
{
    // The startup stroke field sampled across depth; layer transmittance preserves its reference opacity.
    public sealed class NarrativeBrushVolume:MonoBehaviour
    {
        const int Layers=5;
        public const float StrokeDepth=80,StrokeDepthStep=12,RefractionDepth=144;
        static readonly List<NarrativeBrushVolume> active=new List<NarrativeBrushVolume>();
        Mesh mesh;Material material,ink;Vector2 size;CanvasGroup opacity;Canvas canvas;MeshRenderer brushRenderer;
        public Material Material=>material;
        bool Visible=>isActiveAndEnabled&&(opacity==null||opacity.alpha>.001f)&&(canvas==null||canvas.isActiveAndEnabled);
        public static bool RefractionVisible=>active.Exists(volume=>volume!=null&&volume.ink!=null&&volume.Visible);
        void OnEnable(){if(!active.Contains(this))active.Add(this);}
        void OnDisable(){active.Remove(this);}
        public void Initialize(int seed,bool readable=false){material=new Material(Resources.Load<Shader>("StartupStrokes")){renderQueue=3999};material.SetFloat("_ShadowStrength",readable?.12f:0);material.SetFloat("_LayerCount",Layers);material.SetFloat("_Seed",Mathf.Abs(seed%997)*.173f);material.SetFloat("_TimeProgress",1);var go=new GameObject("Startup stroke volume",typeof(MeshFilter),typeof(MeshRenderer));go.transform.SetParent(transform,false);go.layer=gameObject.layer;go.GetComponent<MeshRenderer>().sharedMaterial=material;if(readable){ink=new Material(Resources.Load<Shader>("NarrativeInk")){renderQueue=3998};ink.SetFloat("_Seed",Mathf.Abs(seed%997)*.173f);ink.SetFloat("_TimeProgress",1);go.GetComponent<MeshRenderer>().sharedMaterials=new[]{material,ink};}mesh=new Mesh();go.GetComponent<MeshFilter>().sharedMesh=mesh;opacity=GetComponentInParent<CanvasGroup>();canvas=GetComponentInParent<Canvas>();RefreshVisibility();}
        public void SetProgress(float value){material.SetFloat("_TimeProgress",value);if(ink!=null)ink.SetFloat("_TimeProgress",value);}
        public void Resize(Vector2 value){if(mesh==null||size==value)return;size=value;var vertices=new Vector3[(Layers+(ink!=null?1:0))*4];var uv=new Vector2[vertices.Length];var colors=new Color[vertices.Length];var triangles=new int[Layers*6];
            for(int layer=0;layer<vertices.Length/4;layer++){float z=layer==Layers?RefractionDepth:StrokeDepth+layer*StrokeDepthStep;float height=1.55f;int i=layer*4;vertices[i]=new Vector3(-size.x/2,-size.y*height/2,z);vertices[i+1]=new Vector3(size.x/2,-size.y*height/2,z);vertices[i+2]=new Vector3(size.x/2,size.y*height/2,z);vertices[i+3]=new Vector3(-size.x/2,size.y*height/2,z);uv[i]=Vector2.zero;uv[i+1]=Vector2.right;uv[i+2]=Vector2.one;uv[i+3]=Vector2.up;for(int n=0;n<4;n++)colors[i+n]=Color.white;if(layer==Layers)continue;int t=layer*6;triangles[t]=i;triangles[t+1]=i+1;triangles[t+2]=i+2;triangles[t+3]=i;triangles[t+4]=i+2;triangles[t+5]=i+3;}
            mesh.Clear();mesh.vertices=vertices;mesh.uv=uv;mesh.colors=colors;mesh.subMeshCount=ink!=null?2:1;mesh.SetTriangles(triangles,0);if(ink!=null){int i=Layers*4;mesh.SetTriangles(new[]{i,i+1,i+2,i,i+2,i+3},1);}mesh.RecalculateBounds();}
        public void RefreshVisibility(){if(material==null)return;float alpha=Visible?(opacity!=null?opacity.alpha:1):0;if(brushRenderer==null)brushRenderer=GetComponentInChildren<MeshRenderer>();if(brushRenderer!=null)brushRenderer.enabled=alpha>.001f;material.SetFloat("_Opacity",alpha);if(ink!=null)ink.SetFloat("_Opacity",alpha);}
        void LateUpdate()=>RefreshVisibility();
        void OnDestroy(){if(mesh!=null)Destroy(mesh);if(material!=null)Destroy(material);if(ink!=null)Destroy(ink);}
    }
}
