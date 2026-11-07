using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// <summary>Rounded clockwise perimeter, starting on the upper-left corner.</summary>
    public sealed class TutorialOutlineGraphic : MaskableGraphic
    {
        public float Progress=1,Thickness=4.5f,Radius=10;
        public void Refresh(){SetVerticesDirty();}
        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();Rect r=rectTransform.rect;float radius=Mathf.Min(Radius,Mathf.Min(r.width,r.height)*.5f);
            var points=new System.Collections.Generic.List<Vector2>(40);
            // Start at the upper-left top tangent, then top, right, bottom, left.
            for(int corner=0;corner<4;corner++){
                Vector2 center=new Vector2(corner<2?r.xMax-radius:r.xMin+radius,corner==0||corner==3?r.yMax-radius:r.yMin+radius);
                for(int i=0;i<=8;i++){float angle=(90-corner*90-i*90f/8)*Mathf.Deg2Rad;points.Add(center+new Vector2(Mathf.Cos(angle),Mathf.Sin(angle))*radius);}
            }
            points.Insert(0,new Vector2(r.xMin+radius,r.yMax));points.Add(points[0]);
            float perimeter=0;for(int i=1;i<points.Count;i++)perimeter+=Vector2.Distance(points[i-1],points[i]);float remaining=perimeter*Mathf.Clamp01(Progress);
            for(int i=1;i<points.Count&&remaining>0;i++){
                Vector2 a=points[i-1],b=points[i];float length=Vector2.Distance(a,b);if(length<.001f)continue;b=Vector2.Lerp(a,b,Mathf.Min(1,remaining/length));remaining-=length;Vector2 side=new Vector2(-(b-a).y,(b-a).x).normalized*(Thickness*.5f);int n=mesh.currentVertCount;
                mesh.AddVert(a-side,color,Vector2.zero);mesh.AddVert(a+side,color,Vector2.zero);mesh.AddVert(b+side,color,Vector2.zero);mesh.AddVert(b-side,color,Vector2.zero);mesh.AddTriangle(n,n+1,n+2);mesh.AddTriangle(n,n+2,n+3);
            }
        }
    }
}
