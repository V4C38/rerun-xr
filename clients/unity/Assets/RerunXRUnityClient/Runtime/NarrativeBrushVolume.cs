using System;
using System.Collections.Generic;
using UnityEngine;
namespace RerunXR.Presentation
{
    public sealed class NarrativeBrushVolume:MonoBehaviour
    {
        Mesh mesh;Material material;Vector2 size;int seed;CanvasGroup opacity;
        public void Initialize(int value){seed=value;material=new Material(Resources.Load<Shader>("NarrativeInk")){renderQueue=3999};var go=new GameObject("Procedural brush volume",typeof(MeshFilter),typeof(MeshRenderer));go.transform.SetParent(transform,false);go.GetComponent<MeshRenderer>().sharedMaterial=material;mesh=new Mesh();go.GetComponent<MeshFilter>().sharedMesh=mesh;opacity=GetComponentInParent<CanvasGroup>();}
        public void Resize(Vector2 value){if(mesh==null||size==value)return;size=value;var random=new System.Random(seed);var vertices=new List<Vector3>();var normals=new List<Vector3>();var colors=new List<Color>();var triangles=new List<int>();var palette=new[]{new Color(.1f,.42f,.86f),new Color(.53f,.85f,.65f),new Color(.96f,.75f,.38f)};
            for(int stroke=0;stroke<5;stroke++){int start=vertices.Count;float y=(stroke-2)*size.y*.13f;float x=((float)random.NextDouble()-.5f)*size.x*.12f;float tilt=((float)random.NextDouble()-.5f)*.15f;float depth=14+stroke*9;float width=size.x*(.7f+(float)random.NextDouble()*.25f),height=size.y*(.3f+(float)random.NextDouble()*.18f);
                for(int ring=0;ring<=8;ring++)for(int segment=0;segment<=16;segment++){float lat=ring/8f*Mathf.PI,lon=segment/16f*Mathf.PI*2;var n=new Vector3(Mathf.Cos(lon)*Mathf.Sin(lat),Mathf.Cos(lat),Mathf.Sin(lon)*Mathf.Sin(lat));float px=n.x*width*.5f;vertices.Add(new Vector3(x+px,y+n.y*height*.5f+Mathf.Sin(px/width*5+stroke)*height*.12f+px*tilt,depth+n.z*9));normals.Add(n);colors.Add(palette[stroke%3]);if(ring<8&&segment<16){int i=start+ring*17+segment;triangles.AddRange(new[]{i,i+17,i+1,i+1,i+17,i+18});}}
            }mesh.Clear();mesh.SetVertices(vertices);mesh.SetNormals(normals);mesh.SetColors(colors);mesh.SetTriangles(triangles,0);mesh.RecalculateBounds();}
        void LateUpdate(){material.SetFloat("_Opacity",opacity!=null?opacity.alpha:1);}
        void OnDestroy(){if(mesh!=null)Destroy(mesh);if(material!=null)Destroy(material);}
    }
}
