using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// <summary>Immutable texture, per-presentation filtering in vertex metadata.
    /// Shared/stencil materials never carry mutable layer-specific uniforms.</summary>
    public sealed class FilteredImageGraphic:RawImage
    {
        int magnification=1,minification=2;
        readonly Vector2[] corners=new Vector2[4];bool customGeometry;
        public void SetQuad(Vector2[] value){bool changed=!customGeometry;for(int i=0;i<4;i++){changed|=corners[i]!=value[i];corners[i]=value[i];}customGeometry=true;if(changed)SetVerticesDirty();}
        public void SetFilters(int mag,int min){if(mag==magnification&&min==minification)return;magnification=mag;minification=min;SetVerticesDirty();}
        public void Initialize(Material shared)
        {
            material=shared;raycastTarget=false;uvRect=new Rect(0,1,1,-1);
            var canvas=GetComponentInParent<Canvas>();if(canvas!=null)canvas.additionalShaderChannels|=AdditionalCanvasShaderChannels.TexCoord1;
        }
        protected override void OnPopulateMesh(VertexHelper helper)
        {
            base.OnPopulateMesh(helper);var vertex=UIVertex.simpleVert;
            for(var i=0;i<helper.currentVertCount;i++){helper.PopulateUIVertex(ref vertex,i);vertex.uv1=new Vector4(magnification,minification,0,0);if(customGeometry){var corner=i==0?3:i==1?0:i==2?1:2;vertex.position=corners[corner];}helper.SetUIVertex(vertex,i);}
        }
    }
}
