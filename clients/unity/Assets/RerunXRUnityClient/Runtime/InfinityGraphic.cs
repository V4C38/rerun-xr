using UnityEngine;using UnityEngine.UI;
namespace RerunXR.Presentation {
 public sealed class InfinityGraphic:MaskableGraphic {
  protected override void OnPopulateMesh(VertexHelper mesh){mesh.Clear();var rect=rectTransform.rect;float thickness=Mathf.Min(rect.width,rect.height)*.085f;
   Vector2 Point(float t)=>rect.center+new Vector2(Mathf.Cos(t)/(1+Mathf.Sin(t)*Mathf.Sin(t))*rect.width*.43f,Mathf.Sin(t)*Mathf.Cos(t)/(1+Mathf.Sin(t)*Mathf.Sin(t))*rect.height*.58f);
   for(int i=0;i<96;i++){Vector2 a=Point(i*Mathf.PI/48),b=Point((i+1)*Mathf.PI/48);var normal=new Vector2(-(b-a).y,(b-a).x).normalized*thickness*.5f;int at=mesh.currentVertCount;foreach(var p in new[]{a-normal,a+normal,b+normal,b-normal})mesh.AddVert(p,color,Vector2.zero);mesh.AddTriangle(at,at+1,at+2);mesh.AddTriangle(at,at+2,at+3);}
  }
  public static void Add(Transform parent,Rect area,Color color){var node=new GameObject("Loop infinity icon",typeof(RectTransform),typeof(CanvasRenderer),typeof(InfinityGraphic));node.transform.SetParent(parent,false);var graphic=node.GetComponent<InfinityGraphic>();graphic.rectTransform.anchoredPosition=area.center;graphic.rectTransform.sizeDelta=area.size;graphic.color=color;graphic.raycastTarget=false;}
 }
}
