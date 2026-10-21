using UnityEngine;using UnityEngine.UI;
namespace RerunXR.Presentation {
 public sealed class AffineVideoGraphic:RawImage {
  readonly Vector2[] corners=new Vector2[4];bool custom;
  public void ResetQuad(){if(!custom)return;custom=false;SetVerticesDirty();}
  public void SetQuad(Vector2[] value){var changed=!custom;for(var i=0;i<4;i++){changed|=corners[i]!=value[i];corners[i]=value[i];}custom=true;if(changed)SetVerticesDirty();}
  protected override void OnPopulateMesh(VertexHelper helper){base.OnPopulateMesh(helper);if(!custom)return;var vertex=UIVertex.simpleVert;for(var i=0;i<helper.currentVertCount;i++){helper.PopulateUIVertex(ref vertex,i);vertex.position=corners[i==0?3:i==1?0:i==2?1:2];helper.SetUIVertex(vertex,i);}}
 }
}
