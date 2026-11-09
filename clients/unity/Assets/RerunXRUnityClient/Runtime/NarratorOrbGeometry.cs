using System.Collections.Generic;
using UnityEngine;

namespace RerunXR.Presentation
{
    /// <summary>Bounded, generated-once geometry. Animation deforms these meshes on the GPU without rebuilding them.</summary>
    public static class NarratorOrbGeometry
    {
        public static Mesh Sphere(string name,int latitude,int longitude,float radius)
        {
            var vertices=new Vector3[(latitude+1)*(longitude+1)];var normals=new Vector3[vertices.Length];var uv=new Vector2[vertices.Length];var indices=new int[latitude*longitude*6];int at=0;
            for(int y=0;y<=latitude;y++)for(int x=0;x<=longitude;x++)
            {
                float polar=Mathf.PI*y/latitude,azimuth=2*Mathf.PI*x/longitude;int i=y*(longitude+1)+x;
                normals[i]=new Vector3(Mathf.Sin(polar)*Mathf.Cos(azimuth),Mathf.Cos(polar),Mathf.Sin(polar)*Mathf.Sin(azimuth));vertices[i]=normals[i]*radius;uv[i]=new Vector2((float)x/longitude,(float)y/latitude);
                if(y<latitude&&x<longitude){int below=i+longitude+1;indices[at++]=i;indices[at++]=i+1;indices[at++]=below;indices[at++]=i+1;indices[at++]=below+1;indices[at++]=below;}
            }
            var mesh=new Mesh{name=name};mesh.vertices=vertices;mesh.normals=normals;mesh.uv=uv;mesh.triangles=indices;mesh.bounds=new Bounds(Vector3.zero,Vector3.one*(radius*2+.10f));return mesh;
        }
        public static Mesh Wisps()
        {
            const int count=6,segments=30,widthSegments=4;var vertices=new List<Vector3>(count*(segments+1)*(widthSegments+1));var normals=new List<Vector3>(vertices.Capacity);var uv=new List<Vector2>(vertices.Capacity);var colors=new List<Color>(vertices.Capacity);var indices=new List<int>(count*segments*widthSegments*6);
            Color[] palette={new Color(.15f,.55f,.95f),new Color(.25f,.83f,.70f),new Color(.94f,.76f,.40f),new Color(.19f,.67f,.91f),new Color(.39f,.88f,.73f),new Color(.95f,.83f,.52f)};
            for(int ribbon=0;ribbon<count;ribbon++)
            {
                var tilt=Quaternion.Euler(ribbon%2==0?16:-22,15+ribbon*53,-24+ribbon*9);int start=vertices.Count;
                Vector3 Center(float t)
                {
                    // Open, folded curtains cross the luminous interior; no strand orbits outside the globe.
                    float s=t*2-1,bell=Mathf.Sin(Mathf.PI*t),bias=ribbon*.47f;
                    return tilt*new Vector3(.085f*Mathf.Sin(s*Mathf.PI*1.2f+bias)*bell,s*.36f,.10f*Mathf.Sin(s*Mathf.PI*.9f+bias)*bell);
                }
                for(int j=0;j<=segments;j++)
                {
                    float t=(float)j/segments,s=t*2-1;var center=Center(t);var normal=center.sqrMagnitude>.000001f?center.normalized:tilt*Vector3.forward;
                    var tangent=(Center(Mathf.Min(1,t+.001f))-Center(Mathf.Max(0,t-.001f))).normalized;
                    float halfWidth=(.04f+.17f*Mathf.Pow(Mathf.Abs(s),.6f))*Mathf.Sqrt(Mathf.Max(0,Mathf.Sin(Mathf.PI*t)));
                    var side=Vector3.Cross(tangent,tilt*Vector3.forward).normalized*halfWidth;
                    for(int edge=0;edge<=widthSegments;edge++)
                    {
                        float v=(float)edge/widthSegments,signed=v*2-1;
                        float fold=.045f*(1-signed*signed)*Mathf.Sin(s*Mathf.PI*1.4f+ribbon*.9f);
                        vertices.Add(Vector3.ClampMagnitude(center+side*signed+(tilt*Vector3.forward)*fold,.445f));normals.Add(normal);uv.Add(new Vector2(t,v));colors.Add(palette[ribbon]);
                        if(j<segments&&edge<widthSegments){int a=start+j*(widthSegments+1)+edge,b=a+widthSegments+1;indices.Add(a);indices.Add(b);indices.Add(a+1);indices.Add(a+1);indices.Add(b);indices.Add(b+1);}
                    }
                }
            }
            var mesh=new Mesh{name="Assistant six interior flowing curtains"};mesh.SetVertices(vertices);mesh.SetNormals(normals);mesh.SetUVs(0,uv);mesh.SetColors(colors);mesh.SetTriangles(indices,0);mesh.bounds=new Bounds(Vector3.zero,Vector3.one*.98f);return mesh;
        }
        public static Mesh GlowLayers()
        {
            var outer=Sphere("Diffuse interior light",12,24,.35f);var inner=Sphere("Soft luminous crossing",12,24,.125f);
            var outside=new Color[outer.vertexCount];var inside=new Color[inner.vertexCount];
            for(int i=0;i<outside.Length;i++)outside[i]=new Color(1,1,1,0);for(int i=0;i<inside.Length;i++)inside[i]=Color.white;
            outer.colors=outside;inner.colors=inside;
            var mesh=new Mesh{name="Assistant layered interior glow"};mesh.CombineMeshes(new[]{new CombineInstance{mesh=outer,transform=Matrix4x4.identity},new CombineInstance{mesh=inner,transform=Matrix4x4.identity}},true,false);mesh.bounds=new Bounds(Vector3.zero,Vector3.one*.80f);
            if(Application.isPlaying){Object.Destroy(outer);Object.Destroy(inner);}else{Object.DestroyImmediate(outer);Object.DestroyImmediate(inner);}return mesh;
        }
    }
}
