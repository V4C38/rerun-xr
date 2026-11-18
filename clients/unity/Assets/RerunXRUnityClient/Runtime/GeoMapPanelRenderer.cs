using System;
using System.Collections.Generic;
using System.Linq;
using RerunXR.Client;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// <summary>Host-tiled EPSG:3857 map. Geographic source coordinates remain double until clipping.</summary>
    public sealed class GeoMapPanelRenderer:MonoBehaviour
    {
        public static readonly Vector2 PanelSize=RerunPanelChrome.SizeForContent(new Vector2(720,560),244);
        public static readonly Rect PanelRect=RerunPanelChrome.Bounds(PanelSize);
        public static Rect ToolbarRect(int index)=>new Rect(-320+index*70,184,62,60);
        public GeoPanel Data{get;private set;}public uint ViewId=>Data?.ViewId??0;public bool Captured{get;private set;}public bool GestureCaptured{get;private set;}
        public bool Interactive=>Data!=null&&isActiveAndEnabled&&GetComponent<Canvas>().enabled&&GetComponent<CanvasGroup>().alpha>.8f;
        public RerunPanelChrome Chrome{get;private set;}public int GeometryVertices=>batches.Sum(b=>b.VertexCount);public int VisibleTiles=>tiles.Count(t=>t.enabled);public int GraphicPoolCount=>batches.Count;
        public ulong PendingControl{get;private set;}public double[] Center=>new[]{center[0],center[1]};public double Zoom=>zoom;
        public Func<uint,double[],double,bool,ulong> ViewRequested;
        readonly List<RawImage> tiles=new List<RawImage>(16);readonly List<GeoFeatureGraphic> batches=new List<GeoFeatureGraphic>(64);readonly List<GeoFeatureGraphic.Quad> quads=new List<GeoFeatureGraphic.Quad>();
        RerunTheme theme;TMP_Text attribution,status;GeoFeatureBatchPool pool;bool ownsPool;Transform well;double[] center=new double[2],startCenter;double zoom,startZoom;Vector2 dragStart,gestureMid;double gestureSpan;Func<ulong,Texture> texture;bool dragging;
        static readonly Rect Well=new Rect(-320,-170,640,320);
        public void Initialize(RerunTheme colors,TMP_FontAsset font,Shader featureShader,Func<ulong,Texture> getTexture,string title,GeoFeatureBatchPool sharedPool=null)
        {
            if(featureShader==null)throw new ArgumentNullException(nameof(featureShader));theme=colors;texture=getTexture;pool=sharedPool??new GeoFeatureBatchPool(transform,featureShader);ownsPool=sharedPool==null;var canvas=GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;canvas.additionalShaderChannels|=AdditionalCanvasShaderChannels.TexCoord1|AdditionalCanvasShaderChannels.TexCoord2|AdditionalCanvasShaderChannels.TexCoord3;
            Chrome=gameObject.AddComponent<RerunPanelChrome>();Chrome.Initialize(theme,PanelIcon.Spatial,title,PanelSize);
            var clip=new GameObject("Map data well",typeof(RectTransform),typeof(RectMask2D));clip.transform.SetParent(transform,false);well=clip.transform;var rect=clip.GetComponent<RectTransform>();rect.anchoredPosition=Well.center;rect.sizeDelta=Well.size;
            RerunPanelChrome.Surface(well,"Unavailable map background",new Rect(-320,-160,640,320),theme.dataWell);

            for(int i=0;i<16;i++){var go=new GameObject("Recycled XYZ tile",typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));go.transform.SetParent(well,false);var image=go.GetComponent<RawImage>();image.enabled=false;image.raycastTarget=false;image.material=pool.Tiles;tiles.Add(image);}

            attribution=Label(UiLocalization.Text("Map attribution"),new Rect(-320,-200,640,24),font,10);status=Label(UiLocalization.Text("Map provider and source status"),new Rect(-320,151,640,24),font,10);
            for(int i=0;i<3;i++){var label=new[]{UiLocalization.Text("Reset"),"−","+"}[i];ControlHover.Bind(UiButton.Create(transform,"Map "+label,ToolbarRect(i),label,theme,out _,false,18),theme);}
        }
        TMP_Text Label(string name,Rect rect,TMP_FontAsset font,float size){var go=new GameObject(name,typeof(RectTransform),typeof(CanvasRenderer),typeof(TextMeshProUGUI));go.transform.SetParent(transform,false);var text=go.GetComponent<TextMeshProUGUI>();text.font=font;text.fontSize=theme.Size(size);text.color=theme.textSubdued;text.richText=false;text.raycastTarget=false;text.textWrappingMode=TextWrappingModes.NoWrap;text.overflowMode=TextOverflowModes.Ellipsis;text.rectTransform.anchoredPosition=rect.center;text.rectTransform.sizeDelta=rect.size;return text;}
        public void Apply(GeoPanel data,string title){var previous=Data;var previousCenter=Center;var previousZoom=zoom;Data=data;Chrome.Title.text=title;if(data.ControlId>=PendingControl){center=(double[])data.Center.Clone();zoom=data.Zoom;PendingControl=data.ControlId;}attribution.text=data.Attribution;status.text=data.SourceReason??data.ProviderReason??(data.Provider+(data.Provider!=data.RequestedProvider?UiLocalization.Text(" · requested ")+data.RequestedProvider:""));Chrome.Metadata.text=data.Features.Length+UiLocalization.Text(" recorded features")+(data.MercatorClamped>0?UiLocalization.Text(" · Mercator pole clamp"):"")+(data.LongitudeWrapped>0?UiLocalization.Text(" · wrapped longitude"):"");if(previous==null||previous.FeatureRevision!=data.FeatureRevision||!previous.Features.SequenceEqual(data.Features)||previousCenter[0]!=center[0]||previousCenter[1]!=center[1]||previousZoom!=zoom)Rebuild();RefreshTiles();}
        public void ReleaseGeometry(){foreach(var batch in batches)pool.Return(batch);batches.Clear();quads.Clear();}
        public void Clear(){Data=null;ReleaseGeometry();foreach(var tile in tiles){tile.enabled=false;tile.texture=null;}Release();}
        public void RefreshTiles(){if(Data==null)return;var world=GeoProjection.World(center[0],center[1]);var pixels=GeoProjection.WorldPixels(zoom);for(int i=0;i<tiles.Count;i++){var image=tiles[i];if(i>=Data.Tiles.Length){image.enabled=false;image.texture=null;continue;}var tile=Data.Tiles[i];var tex=texture(tile.BlobId);if(tex==null){image.enabled=false;image.texture=null;continue;}double n=1L<<tile.Z,x=((double)tile.X/n+tile.Wrap-world[0])*pixels,y=(world[1]-(double)tile.Y/n)*pixels,size=pixels/n;double x0=Math.Max(-320,x),x1=Math.Min(320,x+size),y0=Math.Max(-160,y-size),y1=Math.Min(160,y);if(x1<=x0||y1<=y0){image.enabled=false;continue;}image.texture=tex;image.enabled=true;image.rectTransform.anchoredPosition=new Vector2((float)((x0+x1)*.5),(float)((y0+y1)*.5));image.rectTransform.sizeDelta=new Vector2((float)(x1-x0),(float)(y1-y0));// Shared IMG textures store source top rows at v=0; XYZ map tiles must use that same image origin.
image.uvRect=new Rect((float)((x0-x)/size),(float)((y-y0)/size),(float)((x1-x0)/size),(float)(-(y1-y0)/size));}}
        void Rebuild(){ReleaseGeometry();if(Data==null)return;var viewport=new GeoPanel{Center=center,Zoom=zoom};foreach(var feature in Data.Features){var color=new Color32(feature.Color[0],feature.Color[1],feature.Color[2],feature.Color[3]);var radius=GeoProjection.RadiusPixels(feature.Radius,feature.LatLon[0][0],zoom);if(!(radius>0))continue;for(int i=0;i<feature.LatLon.Length;i++){var p=GeoProjection.Project(center,zoom,feature.LatLon[i]);GeoFeatureGraphic.Circle(quads,p[0],-p[1],radius,color);if(feature.Kind=="line"&&i>0){var line=GeoGeometry.Segment(viewport,feature.LatLon[i-1],feature.LatLon[i]);GeoFeatureGraphic.Segment(quads,line[0][0],-line[0][1],line[1][0],-line[1][1],Math.Min(radius,1e12),color);}}}
            int offset=0,used=0;while(offset<quads.Count){int count=0,vertices=0;while(offset+count<quads.Count){var q=quads[offset+count];int amount=q.Polygon?.Length??4;if(vertices+amount>GeoFeatureGraphic.MaximumVertices)break;vertices+=amount;count++;}batches.Add(pool.Rent(well));batches[used++].Set(quads,offset,count);offset+=count;}for(int i=used;i<batches.Count;i++)batches[i].Set(quads,0,0);
        }
        void Request(bool reset=false){if(Data==null||ViewRequested==null)return;PendingControl=ViewRequested(ViewId,Center,zoom,reset);Rebuild();RefreshTiles();}
        public void SetViewport(double[] value,double level){if(value==null||value.Length!=2||double.IsNaN(value[0])||double.IsInfinity(value[0])||double.IsNaN(value[1])||double.IsInfinity(value[1])||double.IsNaN(level)||double.IsInfinity(level)||value[0]<-90||value[0]>90||level<0||level>19)throw new ArgumentOutOfRangeException(nameof(value));center=new[]{value[0],GeoProjection.WrapLongitude(value[1])};zoom=level;Request();}
        public void ResetView(){if(Data==null)return;center=(double[])Data.DefaultCenter.Clone();zoom=Data.DefaultZoom;Request(true);}
        public void ZoomBy(double delta){zoom=Math.Max(0,Math.Min(19,zoom+delta));Request();}
        public bool RaycastDistance(Ray ray,out float distance){distance=0;return Interactive&&new Plane(transform.forward,transform.position).Raycast(ray,out distance)&&distance>=0&&distance<=5&&PanelRect.Contains((Vector2)transform.InverseTransformPoint(ray.GetPoint(distance)));}
        public bool TryNearSurface(Vector3 tip,out Ray ray,out float distance){distance=Mathf.Abs(Vector3.Dot(tip-transform.position,transform.forward));ray=new Ray(tip-transform.forward*.1f,transform.forward);return Interactive&&distance<=.012f&&PanelRect.Contains((Vector2)transform.InverseTransformPoint(tip));}
        bool Point(Ray ray,out Vector2 p){p=default;if(!new Plane(transform.forward,transform.position).Raycast(ray,out var d)||d<0||d>5)return false;p=transform.InverseTransformPoint(ray.GetPoint(d));return true;}
        internal bool WellHit(Ray ray)=>Interactive&&Point(ray,out var point)&&Well.Contains(point);
        public void Pointer(Ray ray,bool pressed,bool held){bool hit=RaycastDistance(ray,out _);Chrome.SetState(hit,false);if(!held){Release();return;}if(GestureCaptured)return;if(!Captured&&!hit)return;if(!Point(ray,out var p))return;if(pressed&&hit){Captured=true;dragging=Well.Contains(p);dragStart=p;startCenter=Center;if(ToolbarRect(0).Contains(p)||ToolbarRect(1).Contains(p)||ToolbarRect(2).Contains(p)){if(ToolbarRect(0).Contains(p))ResetView();else if(ToolbarRect(1).Contains(p))ZoomBy(-.5);else ZoomBy(.5);return;}}if(Captured&&dragging){center=GeoProjection.Pan(startCenter,zoom,p.x-dragStart.x,-(p.y-dragStart.y));Request();}}
        /// <summary>Actual two-controller/hand rays; a second capture cannot start outside the data well.</summary>
        public bool Gesture(Ray left,Ray right,bool held){if(!held){if(GestureCaptured)Release();return false;}if(!Interactive||!Point(left,out var a)||!Point(right,out var b)||!Well.Contains(a)||!Well.Contains(b))return GestureCaptured;var span=(a-b).magnitude;if(span<8)return GestureCaptured;var mid=(a+b)*.5f;if(!GestureCaptured){GestureCaptured=Captured=true;gestureSpan=span;gestureMid=mid;startZoom=zoom;startCenter=Center;}zoom=Math.Max(0,Math.Min(19,startZoom+Math.Log(span/gestureSpan,2)));center=GeoProjection.Pan(startCenter,zoom,mid.x-gestureMid.x,-(mid.y-gestureMid.y));Request();return true;}
        public void Release(){Captured=GestureCaptured=dragging=false;Chrome?.SetState(false,false);}
        void OnDisable()=>Release();void OnDestroy(){ReleaseGeometry();if(ownsPool)pool?.Dispose();}
    }
}
