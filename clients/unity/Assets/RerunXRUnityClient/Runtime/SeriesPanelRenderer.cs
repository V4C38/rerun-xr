using System;
using System.Collections.Generic;
using System.Globalization;
using RerunXR.Client;
using TMPro;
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
        public bool DeferredWindowCommit {get;set;}
        PlotWindow requestedWindow;
        public void ResetRequestedWindow()=>requestedWindow=null;
        public void ClampRequestedWindow(long start,long end){requestedWindow?.Set(start,end);}
        public void RejectWindow(long start,long end){if(requestedWindow!=null&&requestedWindow.Start==start&&requestedWindow.End==end)requestedWindow=null;}
        public uint ViewId { get; private set; }
        public int SampleCount { get { int count=0; if(tile!=null) foreach(var s in tile.Series)count+=s.Times.Length;return count; } }
        public bool AllTracesPopulated { get { bool any=false;foreach(var trace in traces)if(trace.gameObject.activeInHierarchy){any=true;if(trace.SourceSampleCount>0&&trace.RenderedVertexCount==0)return false;}return any;} }
        public string TraceDiagnostics { get { var text=new System.Text.StringBuilder();foreach(var trace in traces)text.Append(trace.Diagnostics).Append("; ");return text.ToString(); } }
        public int TraceVertexCount { get { int count=0;foreach(var trace in traces)if(trace.gameObject.activeInHierarchy)count+=trace.RenderedVertexCount;return count; } }
        readonly Dictionary<uint, PlotChannelStyle> channelStyles=new Dictionary<uint, PlotChannelStyle>();
        Func<uint,bool> sourceVisible;
        HashSet<uint> hiddenSources=new HashSet<uint>();
        readonly Dictionary<PlotGraphic,uint> traceSources=new Dictionary<PlotGraphic,uint>();
        public void RefreshSourceVisibility(Func<uint,bool> visible)
        {
            sourceVisible=visible;var hidden=new HashSet<uint>();
            foreach(var style in channelStyles.Values)if(visible?.Invoke(style.EntityIndex)==false)hidden.Add(style.EntityIndex);
            if(tile!=null)foreach(var source in tile.Series)if(!channelStyles.ContainsKey(source.SeriesIndex)&&visible?.Invoke(source.SeriesIndex)==false)hidden.Add(source.SeriesIndex);
            if(hiddenSources.SetEquals(hidden))return;hiddenSources=hidden;Redraw();
        }
        bool ChannelVisible(SeriesData source,PlotChannelStyle style)=>(style==null||style.Visible)&&(sourceVisible?.Invoke(style?.EntityIndex??source.SeriesIndex)??true);
        public bool SourceHasPresentedTrace(uint entity)
        {
            var canvas=GetComponent<Canvas>();var group=GetComponent<CanvasGroup>();
            if(canvas==null||!canvas.isActiveAndEnabled||group==null||group.alpha<.99f)return false;
            foreach(var trace in traces)if(trace.gameObject.activeInHierarchy&&trace.RenderedVertexCount>0&&traceSources.TryGetValue(trace,out var source)&&source==entity)return true;
            return false;
        }

        readonly List<TMP_Text> unitAxes=new List<TMP_Text>();
        public void SetChannels(PlotChannelStyle[] channels){bool same=channelStyles.Count==channels.Length;foreach(var channel in channels)if(!channelStyles.TryGetValue(channel.SeriesIndex,out var old)||!old.SameAs(channel)){same=false;break;}if(same)return;channelStyles.Clear();foreach(var channel in channels){channelStyles.Add(channel.SeriesIndex,channel);names[channel.SeriesIndex]=channel.EntityPath;}Redraw();}
        readonly Dictionary<uint, string> names = new Dictionary<uint, string>();
        readonly List<PlotGraphic> traces = new List<PlotGraphic>();
        SeriesTile tile;
        RerunPanelChrome chrome;
        bool hovered;
        readonly List<RoundedPanelGraphic> controls=new List<RoundedPanelGraphic>();
        PresentationKey? selected;
        public event Action<PresentationKey> SelectionRequested;public event Action ShowAllRequested;
        public void SetSelected(PresentationKey? key){selected=key;RefreshChrome();}
        void RefreshChrome(){chrome?.SetState(hovered,selected.HasValue&&(selected.Value.ViewId==ViewId||names.ContainsKey(selected.Value.EntityIndex)));}
        public RerunPanelChrome Chrome=>chrome;
        RerunTheme theme;
        TMP_Text titleLabel, boundsLabel, lowerBoundsLabel, timeLabel;
        TMP_FontAsset textFont,monoFont;
        RectTransform cursor;
        Action<long,long> requestWindow;
        long currentTime;int legendOffset;
        readonly List<string> legendItems=new List<string>();
        bool temporal = true;string viewUnits;
        public bool FollowCursor{get;private set;}=true;public bool PlaybackEnabled{get;set;}
        public event Action<bool> FollowChanged;
        public void SetFollow(bool follow){if(FollowCursor!=follow)requestedWindow=null;FollowCursor=follow;FollowChanged?.Invoke(follow);}
        public static readonly Rect FollowButtonRect=new Rect(-300,-260,288,60),AllButtonRect=new Rect(12,-260,288,60);
        RoundedPanelGraphic followButton;
        public void SetTemporal(bool value) { if(temporal==value)return;temporal = value; if(Window != null) Redraw(); }
        const float Left=-235, Right=300, Bottom=-160, Top=150;
        public static readonly Vector2 PanelSize=new Vector2(640,560);
        public static readonly Rect PanelRect=new Rect(-320,-280,640,560);
        public static System.Collections.Generic.IEnumerable<Rect> ControlBounds=>new[]{FollowButtonRect,AllButtonRect};
        public void Initialize(uint viewId, string title, string units, RerunTheme colors, long start, long end, Action<long,long> onWindow)
        {
            ViewId=viewId; viewUnits=units;theme=colors; Window=new PlotWindow(start,end); requestWindow=onWindow;
            textFont=Resources.Load<TMP_FontAsset>("RerunXR/Fonts/Inter-Medium-SDF");monoFont=Resources.Load<TMP_FontAsset>("RerunXR/Fonts/JetBrainsMono-SDF")??textFont;if(textFont==null)throw new InvalidOperationException("Packaged plot font is missing");
            GetComponent<RectTransform>().sizeDelta=PanelSize;
            chrome=gameObject.AddComponent<RerunPanelChrome>();chrome.Initialize(theme,PanelIcon.Plot,title,PanelSize);chrome.Metadata.text=units;
            titleLabel=Label("",new Rect(-304,156,608,60),18);titleLabel.textWrappingMode=TextWrappingModes.Normal;
            boundsLabel=Label("",new Rect(-310,-90,70,175),theme.Size(theme.smallSize));
            boundsLabel.font=monoFont;
            lowerBoundsLabel=Label("",new Rect(-310,-90,70,77),theme.Size(theme.smallSize));lowerBoundsLabel.gameObject.SetActive(false);
            lowerBoundsLabel.font=monoFont;
            timeLabel=Label("",new Rect(-235,-192,535,24),theme.Size(theme.smallSize));
            timeLabel.font=monoFont;timeLabel.color=theme.textSubdued;
            Surface("X axis",new Rect(Left,Bottom,Right-Left,1),theme.stroke);
            Surface("Y axis",new Rect(Left,Bottom,1,Top-Bottom),theme.stroke);
            followButton=ActionButton(UiLocalization.Text("Track replay time"),FollowButtonRect,UiLocalization.Text("Track time"),ActionIconGraphic.Glyph.TrackTime);ControlHover.Bind(followButton,theme);
            ControlHover.Bind(ActionButton(UiLocalization.Text("Show all recorded time"),AllButtonRect,UiLocalization.Text("All"),ActionIconGraphic.Glyph.FitAll),theme);
            cursor=Surface("Replay cursor",new Rect(Left,Bottom,1,Top-Bottom),theme.text).rectTransform;
        }
        public void SetSeriesName(uint id, string value) { names[id]=value; }
        string UnitFor(SeriesData source,PlotChannelStyle style){if(!string.IsNullOrEmpty(style?.Unit))return style.Unit;if(viewUnits=="m")return "m";if(viewUnits=="m/s; rad/s"){var path=style?.EntityPath??(names.TryGetValue(source.SeriesIndex,out var name)?name:"");if(path.EndsWith("/angular_z",StringComparison.Ordinal))return "rad/s";if(path.EndsWith("/linear_x",StringComparison.Ordinal))return "m/s";}return "";}
        static string ShortName(string path) { var slash=path.LastIndexOf('/');return slash<0?path:path.Substring(slash+1); }
        public void SetWindow(long start,long end) { if(Window.Start==start&&Window.End==end)return;bool follow=requestedWindow!=null&&requestedWindow.Start==Window.Start&&requestedWindow.End==Window.End;Window.Set(start,end);if(follow)requestedWindow.Set(start,end);Redraw(); }
        public void Apply(SeriesTile value) { if(value.ViewId!=ViewId || tile?.Header.BlobId==value.Header.BlobId) return; tile=value; Redraw(); }
        public void SetCursor(long time) { currentTime=time; UpdateCursor();if(followButton!=null)followButton.color=FollowCursor?theme.selection:theme.title; }
        void UpdateCursor() {
            if(cursor==null || Window==null)return;
            var fraction=Window.Fraction(currentTime); cursor.gameObject.SetActive(fraction>=0 && fraction<=1);
            cursor.anchoredPosition=new Vector2(Left+(float)fraction*(Right-Left),(Top+Bottom)/2);
        }
        void Redraw()
        {
            if(tile==null || Window==null)return;
            var groups=new List<string>();var ranges=new Dictionary<string,Vector2>();
            foreach(var source in tile.Series) {
                channelStyles.TryGetValue(source.SeriesIndex,out var style);if(!ChannelVisible(source,style))continue;
                var unit=UnitFor(source,style);
                if(!ranges.TryGetValue(unit,out var range)){groups.Add(unit);range=new Vector2(float.PositiveInfinity,float.NegativeInfinity);}
                for(int i=0;i<source.Min.Length;i++){range.x=Math.Min(range.x,source.Min[i]);range.y=Math.Max(range.y,source.Max[i]);if(source.BandLow!=null){range.x=Math.Min(range.x,source.BandLow[i]);range.y=Math.Max(range.y,source.BandHigh[i]);}}
                ranges[unit]=range;
            }
            boundsLabel.gameObject.SetActive(false);lowerBoundsLabel.gameObject.SetActive(false);
            timeLabel.text=temporal ? "0 s  →  "+(((decimal)Window.End-Window.Start)/1_000_000_000m).ToString("0.###",CultureInfo.InvariantCulture)+UiLocalization.Text(" s  (visible window)")
                : Window.Start.ToString(CultureInfo.InvariantCulture)+" → "+Window.End.ToString(CultureInfo.InvariantCulture)+" ticks";
            // Unlike units use independent axes; no ratio between metres, radians,
            // pressure, temperatures or other recorded quantities is implied.
            for(int group=0;group<groups.Count;group++) {
                var key=groups[group];var range=ranges[key];
                if(float.IsInfinity(range.x)){range=new Vector2(0,1);}if(range.x==range.y){double padding=Math.Max(.5,Math.Abs((double)range.x)*.05);range.x=(float)Math.Max(-float.MaxValue,(double)range.x-padding);range.y=(float)Math.Min(float.MaxValue,(double)range.y+padding);}
                double pad=((double)range.y-range.x)*.05;range.x=(float)Math.Max(-float.MaxValue,(double)range.x-pad);range.y=(float)Math.Min(float.MaxValue,(double)range.y+pad);ranges[key]=range;
                while(unitAxes.Count<=group){var label=Label("",new Rect(-310,0,72,40),theme.Size(theme.smallSize));label.font=monoFont;unitAxes.Add(label);}
                var axis=unitAxes[group];axis.gameObject.SetActive(true);var h=(Top-Bottom)/Math.Max(1,groups.Count);
                axis.rectTransform.anchoredPosition=new Vector2(-275,Bottom+(group+.5f)*h);axis.rectTransform.sizeDelta=new Vector2(72,h);
                axis.text=key+"\n"+range.y.ToString("G3",CultureInfo.InvariantCulture)+"\n"+range.x.ToString("G3",CultureInfo.InvariantCulture);
            }
            for(int i=groups.Count;i<unitAxes.Count;i++)unitAxes[i].gameObject.SetActive(false);
            var legend=new System.Text.StringBuilder();int drawn=0;legendItems.Clear();var legendKeys=new HashSet<string>();
            foreach(var source in tile.Series) {
                channelStyles.TryGetValue(source.SeriesIndex,out var style);
                var caption=style?.Name??(names.TryGetValue(source.SeriesIndex,out var sourceName)?ShortName(sourceName):source.SeriesIndex.ToString());var sourceUnit=UnitFor(source,style);var path=style?.EntityPath??(names.TryGetValue(source.SeriesIndex,out var recordedPath)?recordedPath:"");caption=path=="/plots/cmd_vel/linear_x"?UiLocalization.Text("Forward command"):path=="/plots/cmd_vel/angular_z"?UiLocalization.Text("Yaw command"):path=="/plots/odom/x"?"X":path=="/plots/odom/y"?"Y":caption;
                var legendKey=style==null?source.SeriesIndex.ToString():style.EntityIndex+":"+style.Column+":"+style.Points+":"+sourceUnit+":"+caption;
                if(legendKeys.Add(legendKey))legendItems.Add(caption+(sourceUnit.Length==0?"":" ["+sourceUnit+"]")+(!ChannelVisible(source,style)?" (hidden)":""));
                if(!ChannelVisible(source,style))continue;
                var unit=UnitFor(source,style);
                int group=groups.IndexOf(unit);var range=ranges[unit];float h=(Top-Bottom)/Math.Max(1,groups.Count);
                // Each Graphic stays below uGUI's 65k vertex bound. Overlap one
                // source sample at each chunk edge to preserve the trace/band.
                for(int first=0;first<source.Times.Length;first+=1023) {
                    while(traces.Count<=drawn) {
                        var go=new GameObject("Recorded plot trace",typeof(RectTransform),typeof(CanvasRenderer),typeof(PlotGraphic));go.transform.SetParent(transform,false);
                        var rect=go.GetComponent<RectTransform>();rect.anchorMin=Vector2.zero;rect.anchorMax=Vector2.one;rect.offsetMin=Vector2.zero;rect.offsetMax=Vector2.zero;traces.Add(go.GetComponent<PlotGraphic>());
                    }
                    var graphic=traces[drawn++];traceSources[graphic]=style?.EntityIndex??source.SeriesIndex;graphic.gameObject.SetActive(true);
                    graphic.color=style==null?Color.HSVToRGB((source.SeriesIndex*.23f+.12f)%1,.65f,1):new Color32(style.Rgba[0],style.Rgba[1],style.Rgba[2],style.Rgba[3]);
                    graphic.Configure(source,Window,range.x,range.y,new Rect(Left,Bottom+group*h,Right-Left,h-4),style,first,Math.Min(1024,source.Times.Length-first));
                }
            }
            for(int i=drawn;i<traces.Count;i++)traces[i].gameObject.SetActive(false);
            legendOffset=Math.Min(legendOffset,Math.Max(0,legendItems.Count-4));for(int i=legendOffset;i<Math.Min(legendItems.Count,legendOffset+4);i++){if(i>legendOffset)legend.Append((i-legendOffset)%2==0?"\n":"   ");var value=legendItems[i];legend.Append(value.Length>28?value.Substring(0,27)+"…":value);}titleLabel.text=legend.ToString();
            UpdateCursor();
        }
        public bool RaycastDistance(Ray ray,out float distance)
        {
            distance=0;return Interactive&&new Plane(transform.forward,transform.position).Raycast(ray,out distance)&&distance>=0&&distance<=5&&PanelRect.Contains((Vector2)transform.InverseTransformPoint(ray.GetPoint(distance)));
        }
        public bool TryNearSurface(Vector3 tip,out Ray ray,out float distance)
        {
            distance=Mathf.Abs(Vector3.Dot(tip-transform.position,transform.forward));ray=new Ray(tip-transform.forward*.1f,transform.forward);
            return Interactive&&distance<=.012f&&PanelRect.Contains((Vector2)transform.InverseTransformPoint(tip));
        }
        public bool NearSurface(Vector3 worldPoint) => Interactive&&Mathf.Abs(Vector3.Dot(worldPoint-transform.position,transform.forward))<=.012f&&PanelRect.Contains((Vector2)transform.InverseTransformPoint(worldPoint));
        public void Pointer(Ray ray,bool pressed,bool held)
        {
            var hit=RaycastDistance(ray,out var distance);hovered=hit;RefreshChrome();
            var local=hit?(Vector2)transform.InverseTransformPoint(ray.GetPoint(distance)):new Vector2(float.MaxValue,float.MaxValue);
            foreach(var control in controls)control.color=new Rect(control.rectTransform.anchoredPosition-control.rectTransform.sizeDelta/2,control.rectTransform.sizeDelta).Contains(local)?theme.hover:theme.title;
            if(!held){Captured=false;return;}if(!pressed||!hit)return;
            var p=(Vector2)transform.InverseTransformPoint(ray.GetPoint(distance));Captured=true;
            if(FollowButtonRect.Contains(p)){SetFollow(true);return;}if(AllButtonRect.Contains(p)){ResetRequestedWindow();SetFollow(false);FollowChanged?.Invoke(false);ShowAllRequested?.Invoke();return;}
            if(tile!=null&&tile.Series.Length>0)SelectionRequested?.Invoke(new PresentationKey(ViewId,channelStyles.TryGetValue(tile.Series[0].SeriesIndex,out var selectedStyle)?selectedStyle.EntityIndex:tile.Series[0].SeriesIndex));
        }
        RoundedPanelGraphic ActionButton(string name,Rect rect,string label,ActionIconGraphic.Glyph glyph){var button=UiButton.Create(transform,name,rect,label,theme,out _,true);var go=new GameObject(name+" icon",typeof(RectTransform),typeof(CanvasRenderer),typeof(ActionIconGraphic));go.transform.SetParent(transform,false);var icon=go.GetComponent<ActionIconGraphic>();icon.Shape=glyph;icon.color=theme.text;icon.raycastTarget=false;icon.rectTransform.sizeDelta=Vector2.one*24;icon.rectTransform.anchoredPosition=new Vector2(rect.x+24,rect.center.y);return button;}
        public void Release(){Captured=false;hovered=false;foreach(var control in controls)control.color=theme.title;RefreshChrome();}
        Image Surface(string name,Rect rect,Color color) {var go=new GameObject(name,typeof(RectTransform),typeof(Image));go.transform.SetParent(transform,false);var im=go.GetComponent<Image>();im.color=color;im.raycastTarget=false;im.rectTransform.anchoredPosition=rect.center;im.rectTransform.sizeDelta=rect.size;return im;}
        TMP_Text Label(string text,Rect rect,int size){var go=new GameObject("Plot label",typeof(RectTransform),typeof(CanvasRenderer),typeof(TextMeshProUGUI));go.transform.SetParent(transform,false);var t=go.GetComponent<TextMeshProUGUI>();t.font=textFont;t.fontSize=size;t.color=theme.text;t.text=text;t.raycastTarget=false;t.richText=false;t.textWrappingMode=TextWrappingModes.NoWrap;t.overflowMode=TextOverflowModes.Ellipsis;t.rectTransform.anchoredPosition=rect.center;t.rectTransform.sizeDelta=rect.size;return t;}
        void OnDisable(){Release();}
    }
    public sealed class PlotGraphic : MaskableGraphic
    {
        public int RenderedVertexCount {get;private set;}
        public int SourceSampleCount=>count;
        public string Diagnostics=>"series="+(series?.SeriesIndex.ToString()??"none")+" samples="+count+" vertices="+RenderedVertexCount;
        SeriesData series;PlotWindow window;float min,max;Rect plot;PlotChannelStyle style;int first,count;
        public void Configure(SeriesData data,PlotWindow time,float low,float high,Rect rect,PlotChannelStyle channel=null,int start=0,int length=-1){series=data;window=time;min=low;max=high;plot=rect;style=channel;first=start;count=length<0?data.Times.Length:length;raycastTarget=false;SetVerticesDirty();}
        Vector2 Position(int i,float value)=>new Vector2(plot.x+(float)window.Fraction(series.Times[i])*plot.width,Mathf.Clamp(plot.y+(float)(((double)value-min)/((double)max-min))*plot.height,plot.yMin,plot.yMax));
        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();RenderedVertexCount=0;if(series==null)return;Vector2 previous=default,previousLo=default,previousHi=default;bool connected=false;
            for(int i=first;i<first+count;i++) {
                var mid=Position(i,series.Values==null?(float)(((double)series.Min[i]+series.Max[i])*.5):series.Values[i]);
                if(mid.x<plot.xMin||mid.x>plot.xMax){connected=false;continue;}
                bool join=connected&&!(series.Breaks!=null&&series.Breaks[i]);
                var bandLo=series.BandLow==null?mid:Position(i,series.BandLow[i]);var bandHi=series.BandHigh==null?mid:Position(i,series.BandHigh[i]);
                if(series.BandLow!=null&&join&&!(style?.Points??false)) {
                    var tint=color;tint.a*=.18f;
                    switch(style?.Interpolation??1) {
                        case 2:Quad(vh,previousLo,previousHi,new Vector2(bandHi.x,previousHi.y),new Vector2(bandLo.x,previousLo.y),tint);break;
                        case 3:Quad(vh,new Vector2(previousLo.x,bandLo.y),new Vector2(previousHi.x,bandHi.y),bandHi,bandLo,tint);break;
                        case 4:var center=(previousLo.x+bandLo.x)*.5f;Quad(vh,previousLo,previousHi,new Vector2(center,previousHi.y),new Vector2(center,previousLo.y),tint);Quad(vh,new Vector2(center,bandLo.y),new Vector2(center,bandHi.y),bandHi,bandLo,tint);break;
                        default:Quad(vh,previousLo,previousHi,bandHi,bandLo,tint);break;
                    }
                }
                if(style==null||!style.Points) {
                    var lo=Position(i,series.Min[i]);var hi=Position(i,series.Max[i]);if(hi.y-lo.y<1)hi.y=lo.y+1;if((style?.Width??3)>0)Line(vh,lo,hi,1,color*.6f);
                    if(join) {
                        var width=style?.Width??3;switch(style?.Interpolation??1) {
                            case 2:var after=new Vector2(mid.x,previous.y);Line(vh,previous,after,width,color);Line(vh,after,mid,width,color);break;
                            case 3:var before=new Vector2(previous.x,mid.y);Line(vh,previous,before,width,color);Line(vh,before,mid,width,color);break;
                            case 4:var x=(previous.x+mid.x)*.5f;var a=new Vector2(x,previous.y);var b=new Vector2(x,mid.y);Line(vh,previous,a,width,color);Line(vh,a,b,width,color);Line(vh,b,mid,width,color);break;
                            default:Line(vh,previous,mid,width,color);break;
                        }
                    } else Line(vh,mid,mid,style?.Width??3,color);
                } else Marker(vh,mid,style.MarkerSize,style.Marker);
                previous=mid;previousLo=bandLo;previousHi=bandHi;connected=true;
            }
            RenderedVertexCount=vh.currentVertCount;
        }
        void Marker(VertexHelper vh,Vector2 p,float size,int kind) {
            float r=size*.5f;var tint=color;
            switch(kind) {
                case 4:Line(vh,p+new Vector2(-r,-r),p+new Vector2(r,r),1,tint);Line(vh,p+new Vector2(-r,r),p+new Vector2(r,-r),1,tint);return;
                case 5:Line(vh,p+Vector2.left*r,p+Vector2.right*r,1,tint);Line(vh,p+Vector2.down*r,p+Vector2.up*r,1,tint);return;
                case 10:for(int n=0;n<3;n++){float a=n*Mathf.PI/3;var d=new Vector2(Mathf.Cos(a),Mathf.Sin(a))*r;Line(vh,p-d,p+d,1,tint);}return;
                case 2:Quad(vh,p+Vector2.left*r,p+Vector2.up*r,p+Vector2.right*r,p+Vector2.down*r,tint);return;
                case 3:Quad(vh,p+new Vector2(-r,-r),p+new Vector2(-r,r),p+new Vector2(r,r),p+new Vector2(r,-r),tint);return;
                case 6:case 7:case 8:case 9:
                    var direction=kind==6?Vector2.up:kind==7?Vector2.down:kind==8?Vector2.left:Vector2.right;var side=new Vector2(-direction.y,direction.x);Triangle(vh,p+direction*r,p-direction*r+side*r,p-direction*r-side*r,tint);return;
                default:for(int n=0;n<12;n++){float a=n*Mathf.PI/6,b=(n+1)*Mathf.PI/6;Triangle(vh,p,p+new Vector2(Mathf.Cos(a),Mathf.Sin(a))*r,p+new Vector2(Mathf.Cos(b),Mathf.Sin(b))*r,tint);}return;
            }
        }
        static void Triangle(VertexHelper vh,Vector2 a,Vector2 b,Vector2 c,Color tint){int at=vh.currentVertCount;vh.AddVert(a,tint,Vector2.zero);vh.AddVert(b,tint,Vector2.zero);vh.AddVert(c,tint,Vector2.zero);vh.AddTriangle(at,at+1,at+2);}
        static void Quad(VertexHelper vh,Vector2 a,Vector2 b,Vector2 c,Vector2 d,Color tint){int at=vh.currentVertCount;vh.AddVert(a,tint,Vector2.zero);vh.AddVert(b,tint,Vector2.zero);vh.AddVert(c,tint,Vector2.zero);vh.AddVert(d,tint,Vector2.zero);vh.AddTriangle(at,at+1,at+2);vh.AddTriangle(at,at+2,at+3);}
        static void Line(VertexHelper vh,Vector2 a,Vector2 b,float width,Color tint){if(width<=0)return;var d=b-a;if(d.sqrMagnitude<.0001f){var half=Vector2.one*(width*.5f);Quad(vh,a-half,a+new Vector2(-half.x,half.y),a+half,a+new Vector2(half.x,-half.y),tint);return;}var n=new Vector2(-d.y,d.x).normalized*(width*.5f);Quad(vh,a-n,a+n,b+n,b-n,tint);}
    }
}
