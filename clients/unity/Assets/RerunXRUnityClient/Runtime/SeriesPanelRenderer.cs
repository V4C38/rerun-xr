using System;
using System.Collections.Generic;
using System.Globalization;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.UI;

namespace RerunXR.Presentation
{
    /// <summary>Bounded uGUI min/max plot with exact-time navigation and a shared replay cursor.</summary>
    public sealed class SeriesPanelRenderer : MonoBehaviour
    {
        public bool Captured { get; private set; }
        public bool Interactive => isActiveAndEnabled&&gameObject.activeInHierarchy&&GetComponent<Canvas>().enabled&&GetComponent<CanvasGroup>().alpha>.8f;
        public PlotWindow Window { get; private set; }
        public uint ViewId { get; private set; }
        public int SampleCount { get { int count=0; if(tile!=null) foreach(var s in tile.Series)count+=s.Times.Length;return count; } }
        public bool AllTracesPopulated { get { foreach(var trace in traces) if(trace.SourceSampleCount>0 && trace.RenderedVertexCount==0)return false;return traces.Count>0; } }
        public string TraceDiagnostics { get { var text=new System.Text.StringBuilder();foreach(var trace in traces)text.Append(trace.Diagnostics).Append("; ");return text.ToString(); } }
        public int TraceVertexCount { get { int count=0;foreach(var trace in traces)count+=trace.RenderedVertexCount;return count; } }
        readonly Dictionary<uint, string> names = new Dictionary<uint, string>();
        readonly List<PlotGraphic> traces = new List<PlotGraphic>();
        SeriesTile tile;
        RerunPanelChrome chrome;
        bool hovered;
        readonly List<RoundedPanelGraphic> controls=new List<RoundedPanelGraphic>();
        PresentationKey? selected;
        public event Action<PresentationKey> SelectionRequested;
        public void SetSelected(PresentationKey? key){selected=key;RefreshChrome();}
        void RefreshChrome(){chrome?.SetState(hovered,selected.HasValue&&(selected.Value.ViewId==ViewId||names.ContainsKey(selected.Value.EntityIndex)));}
        public RerunPanelChrome Chrome=>chrome;
        RerunTheme theme;
        Font font;
        Text titleLabel, boundsLabel, lowerBoundsLabel, timeLabel;
        RectTransform cursor;
        Action<long,long> requestWindow;
        long currentTime;
        bool temporal = true;
        public void SetTemporal(bool value) { temporal = value; if(Window != null) Redraw(); }
        const float Left=-235, Right=300, Bottom=-90, Top=78;
        public void Initialize(uint viewId, string title, string units, RerunTheme colors, long start, long end, Action<long,long> onWindow)
        {
            ViewId=viewId; theme=colors; Window=new PlotWindow(start,end); requestWindow=onWindow;
            font=theme.BodyFont;
            GetComponent<RectTransform>().sizeDelta=new Vector2(640,280);
            chrome=gameObject.AddComponent<RerunPanelChrome>();chrome.Initialize(theme,PanelIcon.Plot,title,new Vector2(640,280));chrome.Metadata.text=units;
            titleLabel=Label("",new Rect(-306,84,610,28),theme.Size(theme.smallSize));
            boundsLabel=Label("",new Rect(-310,-90,70,175),theme.Size(theme.smallSize));
            boundsLabel.font=theme.MonoFont;
            lowerBoundsLabel=Label("",new Rect(-310,-90,70,77),theme.Size(theme.smallSize));lowerBoundsLabel.gameObject.SetActive(false);
            lowerBoundsLabel.font=theme.MonoFont;
            timeLabel=Label("",new Rect(-235,-116,535,24),theme.Size(theme.smallSize));
            timeLabel.font=theme.MonoFont;timeLabel.color=theme.textSubdued;
            Surface("X axis",new Rect(Left,Bottom,Right-Left,1),theme.stroke);
            Surface("Y axis",new Rect(Left,Bottom,1,Top-Bottom),theme.stroke);
            foreach(var x in new[]{-240f,-110f,0f,130f})controls.Add(RerunPanelChrome.Surface(transform,"Plot navigation control",new Rect(x,-140,(x==-240f||x==0f)?126:106,24),theme.title,theme.radiusChip));
            RerunPanelChrome.Icon(transform,PanelIcon.Chevron,new Rect(-210,-136,14,14),theme.text);
            RerunPanelChrome.Icon(transform,PanelIcon.Chevron,new Rect(-100,-136,14,14),theme.text).rectTransform.localRotation=Quaternion.Euler(0,0,180);
            RerunPanelChrome.Icon(transform,PanelIcon.ZoomIn,new Rect(24,-136,14,14),theme.text);
            RerunPanelChrome.Icon(transform,PanelIcon.ZoomOut,new Rect(156,-136,14,14),theme.text);
            cursor=Surface("Replay cursor",new Rect(Left,Bottom,1,Top-Bottom),theme.text).rectTransform;
        }
        public void SetSeriesName(uint id, string value) { names[id]=value; }
        static string ShortName(string path) { var slash=path.LastIndexOf('/');return slash<0?path:path.Substring(slash+1); }
        public void SetWindow(long start,long end) { Window.Set(start,end); Redraw(); }
        public void Apply(SeriesTile value) { if(value.ViewId!=ViewId) return; tile=value; Redraw(); }
        public void SetCursor(long time) { currentTime=time; UpdateCursor(); }
        void UpdateCursor() {
            if(cursor==null || Window==null)return;
            var fraction=Window.Fraction(currentTime); cursor.gameObject.SetActive(fraction>=0 && fraction<=1);
            cursor.anchoredPosition=new Vector2(Left+(float)fraction*(Right-Left),(Top+Bottom)/2);
        }
        void Redraw()
        {
            if(tile==null || Window==null)return;
            float min=float.PositiveInfinity,max=float.NegativeInfinity;
            foreach(var s in tile.Series) for(int i=0;i<s.Min.Length;i++) { min=Math.Min(min,s.Min[i]); max=Math.Max(max,s.Max[i]); }
            if(float.IsInfinity(min)){ min=0;max=1; }
            if(min==max){ min-=.5f;max+=.5f; }
            var pad=(max-min)*.05f;min-=pad;max+=pad;
            boundsLabel.text=max.ToString("G4",CultureInfo.InvariantCulture)+"\n\n\n\n"+min.ToString("G4",CultureInfo.InvariantCulture);
            timeLabel.text=temporal ? "0 s  →  "+(((decimal)Window.End-Window.Start)/1_000_000_000m).ToString("0.###",CultureInfo.InvariantCulture)+" s  (visible window)"
                : Window.Start.ToString(CultureInfo.InvariantCulture)+" → "+Window.End.ToString(CultureInfo.InvariantCulture)+" ticks";
            var mixedCommandUnits=false;
            foreach(var s in tile.Series) if(names.TryGetValue(s.SeriesIndex,out var sourceName) && sourceName.EndsWith("/angular_z",StringComparison.Ordinal)) mixedCommandUnits=true;
            lowerBoundsLabel.gameObject.SetActive(mixedCommandUnits);
            boundsLabel.rectTransform.anchoredPosition=mixedCommandUnits?new Vector2(-275,39.5f):new Vector2(-275,-2.5f);
            boundsLabel.rectTransform.sizeDelta=mixedCommandUnits?new Vector2(70,77):new Vector2(70,175);
            if(mixedCommandUnits) {boundsLabel.text="";lowerBoundsLabel.text="";}
            var legend=new System.Text.StringBuilder();
            for(int i=0;i<tile.Series.Length;i++) {
                while(traces.Count<=i) {
                    var go=new GameObject("Scalar trace",typeof(RectTransform),typeof(CanvasRenderer),typeof(PlotGraphic));
                    go.transform.SetParent(transform,false);
                    var rect=go.GetComponent<RectTransform>();
                    rect.anchorMin=Vector2.zero;rect.anchorMax=Vector2.one;rect.offsetMin=Vector2.zero;rect.offsetMax=Vector2.zero;
                    traces.Add(go.GetComponent<PlotGraphic>());
                }
                var s=tile.Series[i]; var graphic=traces[i];graphic.gameObject.SetActive(true);
                graphic.color=Color.HSVToRGB((s.SeriesIndex*.23f+.12f)%1,.65f,1);
                var traceRect=new Rect(Left,Bottom,Right-Left,Top-Bottom);
                var traceMin=min;var traceMax=max;
                if(mixedCommandUnits) {
                    traceMin=float.PositiveInfinity;traceMax=float.NegativeInfinity;
                    for(int j=0;j<s.Min.Length;j++){traceMin=Math.Min(traceMin,s.Min[j]);traceMax=Math.Max(traceMax,s.Max[j]);}
                    if(float.IsInfinity(traceMin)){traceMin=0;traceMax=1;}
                    if(traceMin==traceMax){traceMin-=.5f;traceMax+=.5f;}
                    bool angular=names.TryGetValue(s.SeriesIndex,out var path)&&path.EndsWith("/angular_z",StringComparison.Ordinal);
                    traceRect=new Rect(Left,angular?Bottom:1,Right-Left,77);
                    (angular?lowerBoundsLabel:boundsLabel).text=(angular?"rad/s ":"m/s ")+traceMax.ToString("G3",CultureInfo.InvariantCulture)+"\n\n\n"+traceMin.ToString("G3",CultureInfo.InvariantCulture);
                }
                graphic.Configure(s,Window,traceMin,traceMax,traceRect);
                if(legend.Length>0)legend.Append("   ");legend.Append(names.TryGetValue(s.SeriesIndex,out var name)?ShortName(name):s.SeriesIndex.ToString());legend.Append(" (").Append(s.Times.Length).Append(" buckets)");
            }
            for(int i=tile.Series.Length;i<traces.Count;i++)traces[i].gameObject.SetActive(false);
            titleLabel.text=legend.ToString();
            UpdateCursor();
        }
        public bool RaycastDistance(Ray ray,out float distance)
        {
            distance=0;return Interactive&&new Plane(transform.forward,transform.position).Raycast(ray,out distance)&&distance>=0&&distance<=5&&new Rect(-320,-140,640,280).Contains((Vector2)transform.InverseTransformPoint(ray.GetPoint(distance)));
        }
        public bool TryNearSurface(Vector3 tip,out Ray ray,out float distance)
        {
            distance=Mathf.Abs(Vector3.Dot(tip-transform.position,transform.forward));ray=new Ray(tip-transform.forward*.1f,transform.forward);
            return Interactive&&distance<=.012f&&new Rect(-320,-140,640,280).Contains((Vector2)transform.InverseTransformPoint(tip));
        }
        public bool NearSurface(Vector3 worldPoint) => Interactive&&Mathf.Abs(Vector3.Dot(worldPoint-transform.position,transform.forward))<=.012f&&new Rect(-320,-140,640,280).Contains((Vector2)transform.InverseTransformPoint(worldPoint));
        public void Pointer(Ray ray,bool pressed,bool held)
        {
            var hit=RaycastDistance(ray,out var distance);hovered=hit;RefreshChrome();
            var local=hit?(Vector2)transform.InverseTransformPoint(ray.GetPoint(distance)):new Vector2(float.MaxValue,float.MaxValue);
            foreach(var control in controls)control.color=new Rect(control.rectTransform.anchoredPosition-control.rectTransform.sizeDelta/2,control.rectTransform.sizeDelta).Contains(local)?theme.hover:theme.title;
            if(!held){Captured=false;return;}if(!pressed||!hit)return;
            var p=(Vector2)transform.InverseTransformPoint(ray.GetPoint(distance));Captured=true;
            if(p.y < -116){if(!controls.Exists(control=>new Rect(control.rectTransform.anchoredPosition-control.rectTransform.sizeDelta/2,control.rectTransform.sizeDelta).Contains(p)))return;if(p.x < -110)Window.Pan(-.5);else if(p.x<0)Window.Pan(.5);else if(p.x<130)Window.Zoom(.5);else Window.Zoom(2);requestWindow?.Invoke(Window.Start,Window.End);Redraw();}
            else if(tile!=null&&tile.Series.Length>0)SelectionRequested?.Invoke(new PresentationKey(ViewId,tile.Series[0].SeriesIndex));
        }
        public void Release(){Captured=false;hovered=false;foreach(var control in controls)control.color=theme.title;RefreshChrome();}
        Image Surface(string name,Rect rect,Color color) {var go=new GameObject(name,typeof(RectTransform),typeof(Image));go.transform.SetParent(transform,false);var im=go.GetComponent<Image>();im.color=color;im.raycastTarget=false;im.rectTransform.anchoredPosition=rect.center;im.rectTransform.sizeDelta=rect.size;return im;}
        Text Label(string text,Rect rect,int size){var go=new GameObject("Plot label",typeof(RectTransform),typeof(Text));go.transform.SetParent(transform,false);var t=go.GetComponent<Text>();t.font=font;t.fontSize=size;t.color=theme.text;t.text=text;t.raycastTarget=false;t.supportRichText=false;t.rectTransform.anchoredPosition=rect.center;t.rectTransform.sizeDelta=rect.size;return t;}
        void OnDisable(){Release();}
    }
    public sealed class PlotGraphic : MaskableGraphic
    {
        public int RenderedVertexCount { get; private set; }
        public int SourceSampleCount => series?.Times.Length ?? 0;
        public string Diagnostics => "series="+(series?.SeriesIndex.ToString()??"none")+" samples="+SourceSampleCount+" vertices="+RenderedVertexCount+" culled="+canvasRenderer.cull+" rect="+rectTransform.rect+" range="+min+","+max+" plot="+plot;
        SeriesData series;PlotWindow window;float min,max;Rect plot;
        public void Configure(SeriesData data,PlotWindow time,float low,float high,Rect rect){series=data;window=time;min=low;max=high;plot=rect;raycastTarget=false;SetVerticesDirty();}
        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();RenderedVertexCount=0;if(series==null)return;Vector2 previous=default;bool connected=false;
            for(int i=0;i<series.Times.Length;i++){
                var x=plot.x+(float)window.Fraction(series.Times[i])*plot.width;
                var lo=new Vector2(x,plot.y+(series.Min[i]-min)/(max-min)*plot.height);
                var hi=new Vector2(x,plot.y+(series.Max[i]-min)/(max-min)*plot.height);
                var mid=(lo+hi)*.5f;
                if(x<plot.xMin||x>plot.xMax){connected=false;continue;}
                if(hi.y-lo.y<3)hi.y=lo.y+3;Line(vh,lo,hi,3f);
                if(connected && !(series.Breaks!=null && series.Breaks[i]))Line(vh,previous,mid,3f);
                previous=mid;connected=true;RenderedVertexCount=vh.currentVertCount;
            }
        }
        void Line(VertexHelper vh,Vector2 a,Vector2 b,float width){var d=b-a;if(d.sqrMagnitude<.0001f)d=Vector2.right;var n=new Vector2(-d.y,d.x).normalized*(width*.5f);int at=vh.currentVertCount;vh.AddVert(a-n,color,Vector2.zero);vh.AddVert(a+n,color,Vector2.zero);vh.AddVert(b+n,color,Vector2.zero);vh.AddVert(b-n,color,Vector2.zero);vh.AddTriangle(at,at+1,at+2);vh.AddTriangle(at,at+2,at+3);}
    }
}
