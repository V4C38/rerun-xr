using System;
using System.Collections.Generic;
using System.Linq;
using RerunXR.Client;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// <summary>One atomic image snapshot: immutable raster loans, affine quads,
    /// clipped/recycled source overlays and bounded literal TMP labels.</summary>
    public sealed class ImageLayerPresenter:MonoBehaviour
    {
        readonly List<FilteredImageGraphic> rasters=new List<FilteredImageGraphic>();
        readonly List<ImageOverlayGraphic> overlays=new List<ImageOverlayGraphic>();
        readonly List<TextMeshProUGUI> labels=new List<TextMeshProUGUI>();
        readonly List<(float,string,Transform)> ordered=new List<(float,string,Transform)>();
        ImageComposition shownComposition;
        Rect? sharedViewport;
        readonly List<(MaskableGraphic Graphic,float Order,string Identity)> externalGraphics=new List<(MaskableGraphic,float,string)>();
        public void SetViewport(Rect? value){if(sharedViewport==value)return;sharedViewport=value;shown=null;}
        public void SetExternalGraphics(IEnumerable<(MaskableGraphic Graphic,float Order,string Identity)> values){var incoming=values.ToArray();if(incoming.Length==externalGraphics.Count&&incoming.Zip(externalGraphics,(a,b)=>ReferenceEquals(a.Graphic,b.Graphic)&&a.Order==b.Order&&a.Identity==b.Identity).All(equal=>equal))return;externalGraphics.Clear();externalGraphics.AddRange(incoming);foreach(var value in externalGraphics)value.Graphic.transform.SetParent(clip,false);shown=null;}
        RectTransform clip;RerunTheme theme;Material shared;ImagePanelRenderer images;SceneEntity shown;Rect rectangle;
        Vector2 center;float scale;TMP_FontAsset font;RawImage external;float externalOrder=-10;
        public int RasterCount{get;private set;}
        public int OverlayCount{get;private set;}
        public int LabelCount{get;private set;}
        public int VertexCount=>overlays.Where(item=>item.gameObject.activeSelf).Sum(item=>item.GeometryVertices);
        public FilteredImageGraphic Primary=>rasters.Count==0?null:rasters[0];
        public bool RasterPresented(ulong blobId,Texture texture)
        {
            if(texture==null||shownComposition==null||!shownComposition.Rasters.Any(layer=>layer.BlobId==blobId))return false;
            foreach(var graphic in rasters){
                if(!graphic.isActiveAndEnabled||graphic.texture!=texture||graphic.canvas==null||!graphic.canvas.isActiveAndEnabled||graphic.canvasRenderer.cull||graphic.canvasRenderer.GetInheritedAlpha()<.99f)continue;
                var mesh=graphic.canvasRenderer.GetMesh();
                if(mesh!=null&&mesh.vertexCount>=4)return true;
            }
            return false;
        }
        static bool HasPresentedMesh(Graphic graphic)
        {
            if(graphic==null||!graphic.isActiveAndEnabled||graphic.color.a<=0||graphic.canvas==null||!graphic.canvas.isActiveAndEnabled||graphic.canvasRenderer.cull||graphic.canvasRenderer.GetInheritedAlpha()<.99f)return false;
            var mesh=graphic.canvasRenderer.GetMesh();return mesh!=null&&mesh.vertexCount>=3&&mesh.colors32.Any(color=>color.a>0);
        }
        public bool SourceHasPresentedContent(uint entity,IEnumerable<ulong> sourceRasterIds)
        {
            if(shownComposition==null)return false;
            var ids=new HashSet<ulong>(sourceRasterIds??Array.Empty<ulong>());
            foreach(var layer in shownComposition.Rasters.Where(layer=>layer.Opacity>0&&ids.Contains(layer.BlobId))){
                var resource=images?.Get(layer.BlobId);
                // Unknown/transparent source pixels cannot prove visible raster content.
                if(resource==null||!resource.IsOpaque||resource.Texture==null)continue;
                if(rasters.Any(graphic=>graphic.texture==resource.Texture&&HasPresentedMesh(graphic)))return true;
            }
            for(int index=0;index<Math.Min(overlays.Count,shownComposition.Overlays.Length);index++){
                var layer=shownComposition.Overlays[index];
                if(layer.EntityIndex==entity&&layer.Primitives.Any(primitive=>primitive.Rgba[3]>0)&&HasPresentedMesh(overlays[index]))return true;
            }
            return false;
        }
        public void Initialize(FilteredImageGraphic primary,RerunTheme theme,Material shared)
        {
            this.theme=theme;this.shared=shared;
            var root=new GameObject("Clipped image data",typeof(RectTransform),typeof(RectMask2D));root.transform.SetParent(transform,false);clip=root.GetComponent<RectTransform>();
            primary.transform.SetParent(clip,false);primary.Initialize(shared);rasters.Add(primary);
            font=Resources.Load<TMP_FontAsset>("RerunXR/Fonts/Inter-Medium-SDF");if(font==null)throw new InvalidOperationException("Packaged Inter overlay font missing");
        }
        public void InitializeExternal(RawImage raster,RerunTheme colors){external=raster;theme=colors;var root=new GameObject("Clipped native raster",typeof(RectTransform),typeof(RectMask2D));root.transform.SetParent(transform,false);clip=root.GetComponent<RectTransform>();raster.transform.SetParent(clip,false);font=Resources.Load<TMP_FontAsset>("RerunXR/Fonts/Inter-Medium-SDF");if(font==null)throw new InvalidOperationException("Packaged Inter overlay font missing");}
        public void SetExternalOrder(float value){externalOrder=value;shown=null;}
        public void HideOverlays(){foreach(var graphic in overlays)graphic.gameObject.SetActive(false);foreach(var label in labels)label.gameObject.SetActive(false);OverlayCount=LabelCount=0;shown=null;}
        Vector2 Map(double[] affine,Vector2 point){var x=affine[0]*point.x+affine[2]*point.y+affine[4];var y=affine[1]*point.x+affine[3]*point.y+affine[5];return new Vector2(((float)x-center.x)*scale,(center.y-(float)y)*scale);}
        static Vector2[] Corners(ImageRasterLayer layer)=>new[]{Vector2.zero,new Vector2(layer.SourceResolution[0],0),new Vector2(layer.SourceResolution[0],layer.SourceResolution[1]),new Vector2(0,layer.SourceResolution[1])};
        public bool Present(SceneEntity entity,ImageComposition composition,ImagePanelRenderer source,Rect content)
        {
            if(composition.Rasters.Any(layer=>(source==null||source.Get(layer.BlobId)==null)))return false;
            if(ReferenceEquals(shown,entity)&&ReferenceEquals(shownComposition,composition)&&rectangle==content)return true;
            if(images!=null)images.ReleaseBorrowed(this);images=source;foreach(var layer in composition.Rasters)source.Borrow(this,layer.BlobId);
            shown=entity;shownComposition=composition;rectangle=content;clip.sizeDelta=content.size;clip.anchoredPosition=content.center;
            var sourceKind=(string)entity.Parameters["source_kind"]??"Image";var primary=composition.Rasters.FirstOrDefault(layer=>entity.blob_ids.Length>0&&layer.BlobId==entity.blob_ids[0]&&layer.SourceKind==sourceKind);
            if(primary==null&&composition.Rasters.Length>0)primary=composition.Rasters[0];
            var size=primary?.SourceResolution??composition.CanvasResolution;var a=primary?.ImageFromPixel??composition.CanvasFromPixel;
            var corners=new[]{Vector2.zero,new Vector2(size[0],0),new Vector2(size[0],size[1]),new Vector2(0,size[1])};
            var points=corners.Select(p=>new Vector2((float)(a[0]*p.x+a[2]*p.y+a[4]),(float)(a[1]*p.x+a[3]*p.y+a[5]))).ToArray();var min=points.Aggregate(Vector2.Min);var max=points.Aggregate(Vector2.Max);if(sharedViewport is Rect viewport){min=viewport.min;max=viewport.max;}center=(min+max)*.5f;scale=Mathf.Min(content.width/Mathf.Max(.000001f,max.x-min.x),content.height/Mathf.Max(.000001f,max.y-min.y));
            ordered.Clear();foreach(var item in externalGraphics)ordered.Add((item.Order,item.Identity,item.Graphic.transform));if(external!=null){external.rectTransform.anchoredPosition=Vector2.zero;external.rectTransform.sizeDelta=content.size;var quad=corners.Select(point=>Map(a,point)).ToArray();if(external is AffineVideoGraphic native)native.SetQuad(quad);ordered.Add((externalOrder,"raster:Video",external.transform));}RasterCount=composition.Rasters.Length;OverlayCount=composition.Overlays.Length;LabelCount=0;
            while(rasters.Count<RasterCount){var root=new GameObject("Image source layer",typeof(RectTransform),typeof(CanvasRenderer),typeof(FilteredImageGraphic));root.transform.SetParent(clip,false);var graphic=root.GetComponent<FilteredImageGraphic>();graphic.Initialize(shared);rasters.Add(graphic);}
            // Keep the legacy primary graphic identity while sorting all layers by source draw order.
            foreach(var graphic in rasters)graphic.gameObject.SetActive(false);
            var remaining=new Queue<FilteredImageGraphic>(rasters.Skip(1));
            foreach(var layer in composition.Rasters){var graphic=ReferenceEquals(layer,primary)?rasters[0]:remaining.Dequeue();graphic.gameObject.SetActive(true);graphic.rectTransform.sizeDelta=content.size;graphic.rectTransform.anchoredPosition=Vector2.zero;graphic.texture=source.Get(layer.BlobId).Texture;graphic.color=new Color(1,1,1,layer.Opacity);graphic.SetFilters(layer.Filter,layer.MinFilter);graphic.SetQuad(Corners(layer).Select(point=>Map(layer.ImageFromPixel,point)).ToArray());ordered.Add((layer.DrawOrder,"raster:"+layer.SourceKind,graphic.transform));}
            foreach(var unused in remaining)unused.gameObject.SetActive(false);
            while(overlays.Count<OverlayCount){var root=new GameObject("Image source overlay",typeof(RectTransform),typeof(CanvasRenderer),typeof(ImageOverlayGraphic));root.transform.SetParent(clip,false);var graphic=root.GetComponent<ImageOverlayGraphic>();graphic.raycastTarget=false;overlays.Add(graphic);}
            for(int index=0;index<overlays.Count;index++)
            {
                var graphic=overlays[index];graphic.gameObject.SetActive(index<OverlayCount);if(index>=OverlayCount)continue;var layer=composition.Overlays[index];graphic.rectTransform.sizeDelta=content.size;graphic.rectTransform.anchoredPosition=Vector2.zero;var compiled=new List<ImageOverlayGraphic.Primitive>(layer.Primitives.Length);var affine=layer.ImageFromPixel;var determinant=Math.Abs(affine[0]*affine[3]-affine[1]*affine[2]);
                foreach(var primitive in layer.Primitives)
                {
                    var color=new Color32(primitive.Rgba[0],primitive.Rgba[1],primitive.Rgba[2],primitive.Rgba[3]);var radius=primitive.Radius<0?-primitive.Radius:primitive.Radius*scale*Mathf.Sqrt((float)determinant);Vector2[] xy;var kind=primitive.Kind;var closed=primitive.Closed;
                    if(kind=="ellipse"){var c=primitive.Positions[0];var half=primitive.Positions[1];xy=new Vector2[48];for(int i=0;i<48;i++){var t=i*Mathf.PI/24;xy[i]=Map(affine,new Vector2(c[0]+Mathf.Cos(t)*half[0],c[1]+Mathf.Sin(t)*half[1]));}kind="path";closed=true;}
                    else xy=primitive.Positions.Select(point=>Map(affine,new Vector2(point[0],point[1]))).ToArray();
                    compiled.Add(new ImageOverlayGraphic.Primitive{Kind=kind,Positions=xy,Color=color,Radius=radius,Closed=closed});
                    if(primitive.Label!=null&&LabelCount<ImageComposition.MaximumOverlayLabels)
                    {
                        while(labels.Count<=LabelCount){var root=new GameObject("Image source label",typeof(RectTransform),typeof(CanvasRenderer),typeof(TextMeshProUGUI));root.transform.SetParent(clip,false);var text=root.GetComponent<TextMeshProUGUI>();text.font=font;text.richText=false;text.raycastTarget=false;text.fontSize=theme.bodySize;text.textWrappingMode=TextWrappingModes.NoWrap;text.overflowMode=TextOverflowModes.Ellipsis;text.alignment=TextAlignmentOptions.Center;labels.Add(text);}
                        var label=labels[LabelCount++];label.gameObject.SetActive(true);label.color=color;var literal=primitive.Label;if(literal.Length>256)literal=literal.Substring(0,char.IsHighSurrogate(literal[255])?255:256)+"…";label.text=literal;label.rectTransform.sizeDelta=new Vector2(220,theme.bodySize*2);var at=primitive.LabelPosition!=null?Map(affine,new Vector2(primitive.LabelPosition[0],primitive.LabelPosition[1])):xy.Length==0?Vector2.zero:xy.Aggregate(Vector2.zero,(sum,p)=>sum+p)/xy.Length;label.rectTransform.anchoredPosition=at+new Vector2(0,theme.bodySize);ordered.Add((layer.DrawOrder,"zz-label:"+layer.EntityPath+":"+primitive.SourceInstance,label.transform));
                    }
                }
                graphic.SetCanvasPrimitives(compiled);ordered.Add((layer.DrawOrder,"overlay:"+layer.EntityPath+":"+layer.SourceKind,graphic.transform));
            }
            for(var i=LabelCount;i<labels.Count;i++)labels[i].gameObject.SetActive(false);
            ordered.Sort((left,right)=>{var order=left.Item1.CompareTo(right.Item1);return order!=0?order:StringComparer.Ordinal.Compare(left.Item2,right.Item2);});for(int i=0;i<ordered.Count;i++)ordered[i].Item3.SetSiblingIndex(i);
            return true;
        }
        public void ResetPresentation(){shown=null;shownComposition=null;if(images!=null)images.ReleaseBorrowed(this);images=null;foreach(var graphic in rasters)graphic.gameObject.SetActive(false);foreach(var graphic in overlays)graphic.gameObject.SetActive(false);foreach(var label in labels)label.gameObject.SetActive(false);RasterCount=OverlayCount=LabelCount=0;}
        void OnDestroy(){if(images!=null)images.ReleaseBorrowed(this);}
    }
}
