using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// <summary>One bounded, recycled uGUI mesh per source layer. A parent
    /// RectMask2D clips image-space geometry; decoded textures stay borrowed
    /// independently. Geometry changes only on layer/viewport changes.</summary>
    public sealed class ImageOverlayGraphic:MaskableGraphic
    {
        public const int MaximumVertices=60000;
        public sealed class Primitive
        {
            public string Kind="path";
            public Vector2[] Positions=Array.Empty<Vector2>();
            public Color32 Color;
            /// <summary>Positive source image units; negative canvas UI points.</summary>
            public float Radius=-1.5f;
            public bool Closed;
        }
        readonly List<UIVertex> vertices=new List<UIVertex>(4096);
        readonly List<int> indices=new List<int>(6144);
        IReadOnlyList<Primitive> primitives=Array.Empty<Primitive>();
        readonly double[] pixelFromSource=new double[6];
        Vector2 sourceResolution;bool canvasCoordinates;
        public void SetCanvasPrimitives(IReadOnlyList<Primitive> values){primitives=values;canvasCoordinates=true;sourceResolution=Vector2.one;Rebuild();}
        public int GeometryVertices=>vertices.Count;
        public int GeometryTriangles=>indices.Count/3;
        public int SourcePrimitives=>primitives.Count;
        public int ReducedPrimitives{get;private set;}
        public void SetLayer(IReadOnlyList<Primitive> values,double[] imageFromPixel,double[] overlayFromPixel,Vector2 resolution)
        {
            if(values==null||imageFromPixel?.Length!=6||overlayFromPixel?.Length!=6||resolution.x<=0||resolution.y<=0)throw new ArgumentException("Invalid image overlay layer");
            var a=imageFromPixel;var b=overlayFromPixel;var d=a[0]*a[3]-a[1]*a[2];if(d==0||double.IsNaN(d)||double.IsInfinity(d))throw new ArgumentException("Singular image affine");
            pixelFromSource[0]=(a[3]*b[0]-a[2]*b[1])/d;pixelFromSource[1]=(-a[1]*b[0]+a[0]*b[1])/d;
            pixelFromSource[2]=(a[3]*b[2]-a[2]*b[3])/d;pixelFromSource[3]=(-a[1]*b[2]+a[0]*b[3])/d;
            pixelFromSource[4]=(a[3]*(b[4]-a[4])-a[2]*(b[5]-a[5]))/d;pixelFromSource[5]=(-a[1]*(b[4]-a[4])+a[0]*(b[5]-a[5]))/d;
            foreach(var value in pixelFromSource)if(double.IsNaN(value)||double.IsInfinity(value)||Math.Abs(value)>float.MaxValue)throw new ArgumentException("Overlay affine exceeds display precision");
            primitives=values;sourceResolution=resolution;canvasCoordinates=false;Rebuild();
        }
        Vector2 Map(Vector2 p){if(canvasCoordinates)return p;var a=pixelFromSource;var x=(float)(a[0]*p.x+a[2]*p.y+a[4]);var y=(float)(a[1]*p.x+a[3]*p.y+a[5]);var r=rectTransform.rect;return new Vector2(r.xMin+x*r.width/sourceResolution.x,r.yMax-y*r.height/sourceResolution.y);}
        protected override void OnRectTransformDimensionsChange(){base.OnRectTransformDimensionsChange();if(sourceResolution.x>0)Rebuild();}
        void Rebuild()
        {
            vertices.Clear();indices.Clear();ReducedPrimitives=0;
            var estimate=0;foreach(var p in primitives)estimate=checked(estimate+Cost(p));
            // Whole source primitives retained on a stable deterministic grid;
            // never truncate a line halfway through or overflow Unity's u16 mesh.
            var stride=Math.Max(1,(estimate+MaximumVertices-1)/MaximumVertices);
            for(var i=0;i<primitives.Count;i++)
            {
                var p=primitives[i];if(i%stride!=0||vertices.Count+Cost(p)>MaximumVertices){ReducedPrimitives++;continue;}
                var color=(Color)p.Color;color=color.linear;
                float Radius(Vector2 at){if(canvasCoordinates)return Mathf.Abs(p.Radius);if(p.Radius<0)return -p.Radius;var r=rectTransform.rect;var a=pixelFromSource;var determinant=Math.Abs(a[0]*a[3]-a[1]*a[2]);return p.Radius*Mathf.Sqrt((float)determinant*r.width*r.height/(sourceResolution.x*sourceResolution.y));}
                if(p.Kind=="point"){if(p.Positions.Length==1)Disc(Map(p.Positions[0]),Radius(p.Positions[0]),color);continue;}
                if(p.Kind=="ellipse")
                {
                    if(p.Positions.Length!=2)continue;const int n=48;var center=p.Positions[0];var half=p.Positions[1];var previous=Map(center+new Vector2(half.x,0));
                    for(var j=1;j<=n;j++){var angle=j*Mathf.PI*2/n;var next=Map(center+new Vector2(Mathf.Cos(angle)*half.x,Mathf.Sin(angle)*half.y));Segment(previous,next,Radius(center),color);previous=next;}continue;
                }
                for(var j=1;j<p.Positions.Length;j++)Segment(Map(p.Positions[j-1]),Map(p.Positions[j]),Radius(p.Positions[j]),color);
                if(p.Closed&&p.Positions.Length>2)Segment(Map(p.Positions[p.Positions.Length-1]),Map(p.Positions[0]),Radius(p.Positions[0]),color);
                if(p.Kind=="arrow"&&p.Positions.Length==2){var end=Map(p.Positions[1]);var start=Map(p.Positions[0]);var vector=end-start;var radius=Radius(p.Positions[1]);var length=Mathf.Min(vector.magnitude*.5f,radius*4);if(vector.sqrMagnitude>0){var direction=vector.normalized;var normal=new Vector2(-direction.y,direction.x);Triangle(end,end-direction*length+normal*length*.5f,end-direction*length-normal*length*.5f,color);}}
            }
            SetVerticesDirty();
        }
        static int Cost(Primitive p){if(p.Kind=="point")return 48;if(p.Kind=="ellipse")return 192;return Math.Max(0,p.Positions.Length-1+(p.Closed?1:0))*4+(p.Kind=="arrow"?3:0);}
        int Vertex(Vector2 p,Color color){var v=UIVertex.simpleVert;v.position=p;v.color=color;vertices.Add(v);return vertices.Count-1;}
        void Triangle(Vector2 a,Vector2 b,Vector2 c,Color color){var i=Vertex(a,color);Vertex(b,color);Vertex(c,color);indices.Add(i);indices.Add(i+1);indices.Add(i+2);}
        void Disc(Vector2 center,float radius,Color color){for(var i=0;i<16;i++){var a=i*Mathf.PI/8;var b=(i+1)*Mathf.PI/8;Triangle(center,center+new Vector2(Mathf.Cos(a),Mathf.Sin(a))*radius,center+new Vector2(Mathf.Cos(b),Mathf.Sin(b))*radius,color);}}
        void Segment(Vector2 a,Vector2 b,float radius,Color color){var direction=b-a;if(direction.sqrMagnitude==0)return;var normal=new Vector2(-direction.y,direction.x).normalized*radius;var i=Vertex(a-normal,color);Vertex(a+normal,color);Vertex(b+normal,color);Vertex(b-normal,color);indices.Add(i);indices.Add(i+1);indices.Add(i+2);indices.Add(i);indices.Add(i+2);indices.Add(i+3);}
        protected override void OnPopulateMesh(VertexHelper helper){helper.Clear();helper.AddUIVertexStream(vertices,indices);}
    }
}
