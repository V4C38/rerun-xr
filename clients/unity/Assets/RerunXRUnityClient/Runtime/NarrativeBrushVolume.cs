using UnityEngine;
namespace RerunXR.Presentation
{
    // The startup stroke field sampled across depth; layer transmittance preserves its reference opacity.
    public sealed class NarrativeBrushVolume:MonoBehaviour
    {
        const int Layers=5;
        Mesh mesh;Material material;Vector2 size;CanvasGroup opacity;
        public Material Material=>material;
        public void Initialize(int seed){material=new Material(Resources.Load<Shader>("StartupStrokes")){renderQueue=3999};material.SetFloat("_LayerCount",Layers);material.SetFloat("_Seed",Mathf.Abs(seed%997)*.173f);material.SetFloat("_TimeProgress",1);var go=new GameObject("Startup stroke volume",typeof(MeshFilter),typeof(MeshRenderer));go.transform.SetParent(transform,false);go.GetComponent<MeshRenderer>().sharedMaterial=material;mesh=new Mesh();go.GetComponent<MeshFilter>().sharedMesh=mesh;opacity=GetComponentInParent<CanvasGroup>();}
        public void Resize(Vector2 value){if(mesh==null||size==value)return;size=value;var vertices=new Vector3[Layers*4];var uv=new Vector2[vertices.Length];var colors=new Color[vertices.Length];var triangles=new int[Layers*6];
            for(int layer=0;layer<Layers;layer++){float z=12+layer*8;int i=layer*4;vertices[i]=new Vector3(-size.x/2,-size.y*1.55f/2,z);vertices[i+1]=new Vector3(size.x/2,-size.y*1.55f/2,z);vertices[i+2]=new Vector3(size.x/2,size.y*1.55f/2,z);vertices[i+3]=new Vector3(-size.x/2,size.y*1.55f/2,z);uv[i]=Vector2.zero;uv[i+1]=Vector2.right;uv[i+2]=Vector2.one;uv[i+3]=Vector2.up;for(int n=0;n<4;n++)colors[i+n]=Color.white;int t=layer*6;triangles[t]=i;triangles[t+1]=i+1;triangles[t+2]=i+2;triangles[t+3]=i;triangles[t+4]=i+2;triangles[t+5]=i+3;}
            mesh.Clear();mesh.vertices=vertices;mesh.uv=uv;mesh.colors=colors;mesh.triangles=triangles;mesh.RecalculateBounds();}
        void LateUpdate(){material.SetFloat("_Opacity",opacity!=null?opacity.alpha:1);}
        void OnDestroy(){if(mesh!=null)Destroy(mesh);if(material!=null)Destroy(material);}
    }
}
