using System;
using System.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    public sealed class BarChartPanelRenderer:CategoricalPanelRenderer
    {
        public BarChartPanel Data{get;private set;}public override uint ViewId=>Data?.ViewId??0;protected override bool Ready=>Data!=null;
        public event Action<double[],double[],bool,bool> ViewRequested;
        double[] x=new[]{0.0,1.0},y=new[]{0.0,1.0};bool fitted,legend=true,autoFit=true;
        const float MarginX=48,MarginY=22;Rect Plot=>new Rect(-Well.width/2+MarginX,-Well.height/2+MarginY,Well.width-MarginX-12,Well.height-MarginY-24);
        public double[] XRange=>(double[])x.Clone();public double[] YRange=>(double[])y.Clone();public bool LegendVisible=>legend;
        public void Apply(BarChartPanel data,string title){bool changed=Data==null||Data.ViewId!=data.ViewId;Data=data;NonInteractiveSources=data.NonInteractiveSources;Chrome.Title.text=title;Chrome.Metadata.text=data.Charts.Sum(c=>c.SourceValueCount)+" source values · "+data.Charts.Sum(c=>c.Bars.Length)+" visible extrema · "+data.Charts.Sum(c=>c.InvalidCount)+" nonfinite";if(changed||!fitted||autoFit)Fit(false);if(!Captured){legend=data.Legend;if(data.ViewX!=null||data.ViewY!=null)SetView(data.ViewX,data.ViewY,legend);}Invalidate();}
        protected override bool Contains(uint source)=>Data!=null&&Data.Charts.Any(c=>c.EntityIndex==source);
        public void SetView(double[] horizontal,double[] vertical,bool showLegend){if(horizontal!=null)x=(double[])horizontal.Clone();if(vertical!=null)y=(double[])vertical.Clone();legend=showLegend;fitted=true;autoFit=false;if(Ready)Invalidate();}
        void Fit(bool notify){if(Data==null)return;autoFit=true;double lo=double.PositiveInfinity,hi=double.NegativeInfinity,bot=0,top=0;foreach(var c in Data.Charts){lo=Math.Min(lo,c.XRange[0]);hi=Math.Max(hi,c.XRange[1]);bot=Math.Min(bot,c.YRange[0]);top=Math.Max(top,c.YRange[1]);}if(double.IsInfinity(lo)){lo=0;hi=1;}if(bot==top){bot-=1;top+=1;}x=new[]{lo,hi};y=new[]{bot,top};fitted=true;if(notify)ViewRequested?.Invoke(null,null,true,legend);}
        float X(double v)=>(float)((v-x[0])/(x[1]-x[0]))*Plot.width+Plot.xMin;float Y(double v)=>(float)((v-y[0])/(y[1]-y[0]))*Plot.height+Plot.yMin;
        Rect Bounds(BarChartPanel.Bar b){float left=Mathf.Clamp(X(Math.Min(b.Left,b.End)),Plot.xMin,Plot.xMax),right=Mathf.Clamp(X(Math.Max(b.Left,b.End)),Plot.xMin,Plot.xMax),bottom=Mathf.Clamp(Y(Math.Min(0,b.Value)),Plot.yMin,Plot.yMax),top=Mathf.Clamp(Y(Math.Max(0,b.Value)),Plot.yMin,Plot.yMax);return new Rect(left,bottom,right-left,top-bottom);}
        protected override void Build(VertexHelper h,int part){if(Data==null)return;if(part==0){for(int i=0;i<=4;i++){float tx=Plot.xMin+Plot.width*i/4,ty=Plot.yMin+Plot.height*i/4;Quad(h,new Rect(tx,Plot.yMin,1,Plot.height),theme.stroke);Quad(h,new Rect(Plot.xMin,ty,Plot.width,1),theme.stroke);}float zero=Mathf.Clamp(Y(0),Plot.yMin,Plot.yMax);Quad(h,new Rect(Plot.xMin,zero,Plot.width,1),theme.textSubdued);}int count=0;foreach(var chart in Data.Charts)foreach(var bar in chart.Bars){if(count++/4096!=part)continue;Rect rect=Bounds(bar);Quad(h,rect,Color(chart.Color));if(selected.HasValue&&selected.Value.EntityIndex==chart.EntityIndex){Quad(h,new Rect(rect.x,rect.y,rect.width,1),theme.selection);Quad(h,new Rect(rect.x,rect.yMax-1,rect.width,1),theme.selection);}}}
        protected override void PlaceLabels(){if(Data==null)return;for(int i=0;i<=4;i++){double v=x[0]+(x[1]-x[0])*i/4;Label(v.ToString("G5"),new Rect(Plot.xMin+Plot.width*i/4-34,Plot.yMin-20,68,18));double w=y[0]+(y[1]-y[0])*i/4;Label(w.ToString("G5"),new Rect(-Well.width/2+2,Plot.yMin+Plot.height*i/4-9,MarginX-6,18));}if(legend){int i=0;foreach(var chart in Data.Charts){bool left=Data.LegendCorner==1||Data.LegendCorner==3,top=Data.LegendCorner==1||Data.LegendCorner==2;Label(chart.EntityPath,new Rect(left?Plot.xMin+4:Plot.xMax-180,top?Plot.yMax-20-i*18:Plot.yMin+4+(Data.Charts.Length-1-i)*18,176,18),Color(chart.Color));i++;}}}
        void Request(){if(x.Any(v=>double.IsNaN(v)||double.IsInfinity(v))||y.Any(v=>double.IsNaN(v)||double.IsInfinity(v))||x[0]>=x[1]||y[0]>=y[1]||double.IsInfinity(x[1]-x[0])||double.IsInfinity(y[1]-y[0]))return;autoFit=false;Invalidate();ViewRequested?.Invoke((double[])x.Clone(),(double[])y.Clone(),false,legend);}
        protected override void Control(int index){if(Data==null)return;if(index==0){Fit(true);Invalidate();return;}if(index==5){legend=!legend;Request();return;}if(index==1||index==2){double factor=index==1?1.5:1/1.5,half=(x[1]-x[0])*.5,center=x[0]+half;x=new[]{center-half*factor,center+half*factor};}else{double shift=(x[1]-x[0])*(index==3?-.25:.25);x=new[]{x[0]+shift,x[1]+shift};}Request();}
        protected override void Drag(Vector2 delta){if(!Ready)return;double dx=-delta.x/Plot.width*(x[1]-x[0]),dy=-delta.y/Plot.height*(y[1]-y[0]);x=new[]{x[0]+dx,x[1]+dx};y=new[]{y[0]+dy,y[1]+dy};Request();}
        bool Hit(Vector2 local,out BarChartPanel.Chart chart,out BarChartPanel.Bar bar){chart=null;bar=null;if(Data==null||!Plot.Contains(local))return false;for(int c=Data.Charts.Length-1;c>=0;c--)for(int b=Data.Charts[c].Bars.Length-1;b>=0;b--)if(Bounds(Data.Charts[c].Bars[b]).Contains(local)){chart=Data.Charts[c];bar=chart.Bars[b];return true;}return false;}
        protected override void Click(Vector2 local){if(Hit(local,out var chart,out _))Select(chart.EntityIndex);}
        protected override void Hover(Vector2 local){if(Hit(local,out var chart,out var bar)){var bucket=chart.Buckets.FirstOrDefault(b=>b.Minimum==bar.SourceIndex||b.Maximum==bar.SourceIndex);Detail(chart.EntityPath+" · source index "+bar.SourceIndex+" · left "+bar.Left.ToString("G6")+" · width "+bar.Width.ToString("G6")+" · value "+bar.Value.ToString("G8")+(bucket==null?"":" · visible extrema of "+bucket.SourceBars+" bars")+" · "+chart.SourceDtype+"→f64 display");}}
    }
}
