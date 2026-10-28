using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    public sealed class WristGearGraphic : MaskableGraphic
    {
        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();const int count=64;float radius=Mathf.Min(rectTransform.rect.width,rectTransform.rect.height)*.5f;
            for(int i=0;i<count;i++)
            {
                float a=i*Mathf.PI*2/count,b=(i+1)*Mathf.PI*2/count;
                float outer=(i%8<4?1f:.78f)*radius,next=((i+1)%8<4?1f:.78f)*radius;
                int start=vh.currentVertCount;var center=rectTransform.rect.center;
                vh.AddVert(center+new Vector2(Mathf.Cos(a),Mathf.Sin(a))*outer,color,Vector2.zero);
                vh.AddVert(center+new Vector2(Mathf.Cos(b),Mathf.Sin(b))*next,color,Vector2.zero);
                vh.AddVert(center+new Vector2(Mathf.Cos(b),Mathf.Sin(b))*radius*.43f,color,Vector2.zero);
                vh.AddVert(center+new Vector2(Mathf.Cos(a),Mathf.Sin(a))*radius*.43f,color,Vector2.zero);
                vh.AddTriangle(start,start+1,start+2);vh.AddTriangle(start,start+2,start+3);
            }
        }
    }
}
