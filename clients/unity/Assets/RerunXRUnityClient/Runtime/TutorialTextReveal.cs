using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation {
 public sealed class TutorialTextReveal:BaseMeshEffect {
  public float Progress;
  public void SetProgress(float value){Progress=value;graphic.SetVerticesDirty();}
  public override void ModifyMesh(VertexHelper mesh){if(!IsActive())return;var rect=((RectTransform)transform).rect;var v=new UIVertex();for(int i=0;i<mesh.currentVertCount;i++){mesh.PopulateUIVertex(ref v,i);float x=Mathf.InverseLerp(rect.xMin,rect.xMax,v.position.x);float a=Mathf.SmoothStep(0,1,(Progress*1.2f-x)/.2f);v.color.a=(byte)(v.color.a*a);mesh.SetUIVertex(v,i);}}
 }
}