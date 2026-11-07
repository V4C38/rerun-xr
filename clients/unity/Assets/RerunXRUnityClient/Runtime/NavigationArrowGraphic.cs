using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    public sealed class NavigationArrowGraphic:MaskableGraphic
    {
        public Vector2 Direction=Vector2.right;
        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();var center=rectTransform.rect.center;var d=Direction.normalized;var side=new Vector2(-d.y,d.x);float size=Mathf.Min(rectTransform.rect.width,rectTransform.rect.height)*.45f;
            void Vertex(Vector2 p)=>vh.AddVert(center+p*size,color,Vector2.zero);
            Vertex(d);Vertex(-d*.05f+side*.75f);Vertex(-d*.05f-side*.75f);vh.AddTriangle(0,1,2);
            Vertex(-d);Vertex(side*.18f-d);Vertex(side*.18f+d*.15f);Vertex(d*.15f);vh.AddTriangle(3,4,5);vh.AddTriangle(3,5,6);
        }
    }
    public sealed class RaisedButtonFeedback:MonoBehaviour
    {
        public RerunTheme Theme;UnityEngine.UI.Graphic graphic;Vector3 start;
        void Start(){graphic=GetComponent<UnityEngine.UI.Graphic>();start=transform.localPosition;}
        void LateUpdate(){if(graphic==null||Theme==null)return;float depth=graphic.color==Theme.selection?1:graphic.color==Theme.hover?4:2;var p=transform.localPosition;p.z=start.z-depth;transform.localPosition=Vector3.Lerp(transform.localPosition,p,1-Mathf.Exp(-PresentationTime.DeltaTime*25));}
    }
}
