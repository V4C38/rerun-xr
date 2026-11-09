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
            Color[] palette={new Color(.12f,.55f,1),new Color(.24f,.91f,.74f),new Color(1,.75f,.30f),new Color(.15f,.65f,1),new Color(.46f,.94f,.73f),new Color(1,.82f,.46f)};
            for(int ribbon=0;ribbon<count;ribbon++)
            {
                var tilt=Quaternion.Euler(23+ribbon*31,17+ribbon*47,ribbon%2==0?48:-42);int start=vertices.Count;
                Vector3 Center(float t)
                {
                    // Short, asymmetrical strokes, with changing depth/radius instead of closed orbital rings.
                    float angle=t*Mathf.PI*(.85f+ribbon*.05f)+ribbon*1.45f+.5f;
                    float radius=(ribbon<3?.20f:.34f)+(ribbon<3?.13f:.16f)*Mathf.Sin(Mathf.PI*t)+
                        (ribbon<3?.025f:.018f)*Mathf.Sin(t*Mathf.PI*2+ribbon*.7f);
                    float depth=(ribbon<3?.13f:.105f)*Mathf.Sin(angle*.95f+ribbon)+(ribbon<3?.04f:.025f)*Mathf.Sin(t*Mathf.PI*2);
                    return tilt*new Vector3(Mathf.Cos(angle)*radius,depth,Mathf.Sin(angle)*radius);
                }
                for(int j=0;j<=segments;j++)
                {
                    float t=(float)j/segments;var center=Center(t);var normal=center.normalized;var tangent=(Center(Mathf.Min(1,t+.001f))-Center(Mathf.Max(0,t-.001f))).normalized;
                    float halfWidth=ribbon<3?.11f+ribbon*.02f:.05f+(ribbon-3)*.01f;
                    var side=Vector3.Cross(tangent,normal).normalized*(halfWidth*Mathf.Pow(Mathf.Max(0,Mathf.Sin(Mathf.PI*t)),.65f));
                    for(int edge=0;edge<=widthSegments;edge++)
                    {
                        float v=(float)edge/widthSegments,signed=v*2-1;
                        float fold=.025f*(1-signed*signed)*Mathf.Sin(t*Mathf.PI*1.6f+ribbon);
                        vertices.Add(center+side*signed+normal*fold);normals.Add(normal);uv.Add(new Vector2(t,v));colors.Add(palette[ribbon]);
                        if(j<segments&&edge<widthSegments){int a=start+j*(widthSegments+1)+edge,b=a+widthSegments+1;indices.Add(a);indices.Add(b);indices.Add(a+1);indices.Add(a+1);indices.Add(b);indices.Add(b+1);}
                    }
                }
            }
            var mesh=new Mesh{name="Assistant six curved wisps"};mesh.SetVertices(vertices);mesh.SetNormals(normals);mesh.SetUVs(0,uv);mesh.SetColors(colors);mesh.SetTriangles(indices,0);mesh.bounds=new Bounds(Vector3.zero,Vector3.one*1.206f);return mesh;
        }
    }
}
