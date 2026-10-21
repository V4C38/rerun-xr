using System;
using System.Collections.Generic;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// <summary>A recycled 8192-vertex batch. All geographic and clipping arithmetic precedes float upload.</summary>
    public sealed class GeoFeatureGraphic:MaskableGraphic
    {
        public const int MaximumVertices=8192;
        public struct Quad{public double X0,Y0,X1,Y1;public double[] Circle;public Color32 Color;public double[][] Polygon;}
        public IReadOnlyList<Quad> Data=Array.Empty<Quad>();public int Offset,Count;public int VertexCount{get;private set;}
        public void Set(IReadOnlyList<Quad> quads,int offset,int count){Data=quads;Offset=offset;Count=count;if(count==0)VertexCount=0;SetVerticesDirty();}
        protected override void OnPopulateMesh(VertexHelper mesh){mesh.Clear();for(int i=Offset;i<Offset+Count;i++){var q=Data[i];var polygon=q.Polygon??new[]{new[]{q.X0,q.Y0},new[]{q.X0,q.Y1},new[]{q.X1,q.Y1},new[]{q.X1,q.Y0}};var coefficient=q.Circle??new[]{0.0,0.0,0.0,-1.0};int first=mesh.currentVertCount;foreach(var p in polygon){var v=UIVertex.simpleVert;v.position=new Vector3((float)p[0],(float)p[1],0);v.color=Color.white;v.uv3=new Vector4(q.Color.r/255f,q.Color.g/255f,q.Color.b/255f,q.Color.a/255f);v.uv0=new Vector2((float)p[0],(float)p[1]);v.uv1=new Vector2((float)coefficient[0],(float)coefficient[1]);v.uv2=new Vector2((float)coefficient[2],(float)coefficient[3]);mesh.AddVert(v);}for(int t=1;t+1<polygon.Length;t++)mesh.AddTriangle(first,first+t,first+t+1);}VertexCount=mesh.currentVertCount;if(VertexCount>MaximumVertices)throw new InvalidOperationException("Geo graphic vertex admission violated");}
        public static void Circle(List<Quad> target,double x,double y,double r,Color32 color){if(!(r>0)||x+r<-320||x-r>320||y+r<-160||y-r>160)return;target.Add(new Quad{X0=Math.Max(-320,x-r),X1=Math.Min(320,x+r),Y0=Math.Max(-160,y-r),Y1=Math.Min(160,y+r),Circle=GeoGeometry.Circle(x,y,r,320,160),Color=color});}
        public static void Segment(List<Quad> target,double ax,double ay,double bx,double by,double r,Color32 color){if(!(r>0)||!GeoGeometry.ClipLine(ref ax,ref ay,ref bx,ref by,320,160,Math.Min(r,1e12)))return;double dx=bx-ax,dy=by-ay,len=Math.Sqrt(dx*dx+dy*dy);if(len==0)return;var sx=-dy/len*r;var sy=dx/len*r;var polygon=new List<double[]>{new[]{ax-sx,ay-sy},new[]{ax+sx,ay+sy},new[]{bx+sx,by+sy},new[]{bx-sx,by-sy}};polygon=Clip(polygon,0,-320,true);polygon=Clip(polygon,0,320,false);polygon=Clip(polygon,1,-160,true);polygon=Clip(polygon,1,160,false);if(polygon.Count>=3)target.Add(new Quad{Polygon=polygon.ToArray(),Color=color});}
        static List<double[]> Clip(List<double[]> input,int axis,double boundary,bool lower){var output=new List<double[]>(8);if(input.Count==0)return output;var previous=input[input.Count-1];bool prior=lower?previous[axis]>=boundary:previous[axis]<=boundary;foreach(var current in input){bool inside=lower?current[axis]>=boundary:current[axis]<=boundary;if(inside!=prior){var t=(boundary-previous[axis])/(current[axis]-previous[axis]);var intersection=new[]{previous[0]+t*(current[0]-previous[0]),previous[1]+t*(current[1]-previous[1])};intersection[axis]=boundary;output.Add(intersection);}if(inside)output.Add(current);previous=current;prior=inside;}return output;}
    }
}
