using System;
using System.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    public sealed class StateTimelinePanelRenderer:CategoricalPanelRenderer
    {
        public StateTimelinePanel Data{get;private set;}public override uint ViewId=>Data?.ViewId??0;protected override bool Ready=>Data!=null;
        public event Action<long,long,uint> WindowRequested;
        public long Cursor{get;set;}bool legend=true;long requestedLo,requestedHi;uint requestedOffset;
        const float LabelWidth=144;float Left=>-Well.width/2+LabelWidth;float Width=>Well.width-LabelWidth-8;
        float RowHeight=>Mathf.Min(40,Well.height/Mathf.Max(1,Data?.Lanes.Length??1));
        public void Apply(StateTimelinePanel data,string title,long cursor){Data=data;NonInteractiveSources=data.NonInteractiveSources;Cursor=cursor;if(!Captured){requestedLo=data.WindowStart;requestedHi=data.WindowEnd;requestedOffset=data.LaneOffset;}else if(requestedOffset>data.TotalLanes)requestedOffset=data.LaneOffset;Chrome.Title.text=title;Chrome.Metadata.text=data.Lanes.Length+" / "+data.TotalLanes+UiLocalization.Text(" lanes · original state boundaries")+(data.MappingDiagnostics.Length>0?" · "+data.MappingDiagnostics.Length+" mapping errors":"");SetMappingDiagnostics(data.MappingDiagnostics);Invalidate();}
        protected override bool Contains(uint source)=>Data!=null&&Data.Lanes.Any(l=>l.EntityIndex==source);
        float X(long time)=>Left+(float)Data.Fraction(time)*Width;
        protected override void Build(VertexHelper h,int part){if(Data==null)return;int count=0;for(int i=0;i<Data.Lanes.Length;i++){float top=Well.height/2-i*RowHeight;if(part==0)Quad(h,new Rect(Left,top-RowHeight,Width,1),theme.stroke);foreach(var phase in Data.Lanes[i].Phases){if(phase.Content==null)continue;if(count++/4096!=part)continue;float x0=X(phase.Start),x1=X(phase.End);var rect=new Rect(x0,top-RowHeight+3,Mathf.Max(.5f,x1-x0),RowHeight-6);Quad(h,rect,Color(phase.Content.Color));if(selected.HasValue&&selected.Value.EntityIndex==Data.Lanes[i].EntityIndex){Quad(h,new Rect(rect.x,rect.y,rect.width,1),theme.selection);Quad(h,new Rect(rect.x,rect.yMax-1,rect.width,1),theme.selection);}}}float cursor=X(Cursor);if(part==0&&cursor>=Left&&cursor<=Left+Width)Quad(h,new Rect(cursor-.5f,-Well.height/2,1,Well.height),UnityEngine.Color.white);}
        protected override void PlaceLabels(){if(Data==null)return;for(int i=0;i<Data.Lanes.Length;i++){var lane=Data.Lanes[i];float top=Well.height/2-i*RowHeight;Label(lane.EntityPath+" ["+lane.SourceInstance+"]"+InstructionLabel(lane.InstructionId,lane.Selector,lane.ComponentSources,"StateChange:state"),new Rect(-Well.width/2+4,top-RowHeight,LabelWidth-10,RowHeight));if(!legend)continue;foreach(var phase in lane.Phases){if(phase.Content==null)continue;float lo=X(phase.Start),hi=X(phase.End);if(hi-lo>=42)Label(phase.Content.Label,new Rect(lo+4,top-RowHeight+3,hi-lo-8,RowHeight-6),UnityEngine.Color.white);}}}
        void Request(long lo,long hi,uint offset){if(lo>=hi)return;requestedLo=lo;requestedHi=hi;requestedOffset=offset;WindowRequested?.Invoke(lo,hi,offset);}
        static long Clamp(decimal n)=>n<long.MinValue?long.MinValue:n>long.MaxValue?long.MaxValue:(long)n;
        protected override void Control(int index){if(Data==null)return;decimal lo=requestedLo,hi=requestedHi,span=hi-lo,center=lo+span/2;if(index==0){var extent=Data.SourceExtent??new[]{Data.WindowStart,Data.WindowEnd};if(extent[0]==extent[1]){long a=extent[0]==long.MaxValue?long.MaxValue-1:extent[0];Request(a,a+1,0);}else Request(extent[0],extent[1],0);return;}if(index==1||index==2){decimal next=span*(index==1?1.5m:1m/1.5m);next=Math.Max(1,next);Request(Clamp(center-next/2),Clamp(center+next/2),requestedOffset);}else if(index==3)Request(requestedLo,requestedHi,requestedOffset>=8?requestedOffset-8:0);else if(index==4)Request(requestedLo,requestedHi,Math.Min(Data.TotalLanes>0?Data.TotalLanes-1:0,requestedOffset+8));else{legend=!legend;Invalidate();}}
        protected override void Drag(Vector2 delta){if(Data==null||Width<=0)return;decimal shift=-(decimal)delta.x/((decimal)Width)*((decimal)requestedHi-requestedLo);Request(Clamp(requestedLo+shift),Clamp(requestedHi+shift),requestedOffset);}
        bool Hit(Vector2 point,out StateTimelinePanel.Lane lane,out StateTimelinePanel.Phase phase){lane=null;phase=null;if(Data==null||point.x<Left)return false;int i=Mathf.FloorToInt((Well.height/2-point.y)/RowHeight);if(i<0||i>=Data.Lanes.Length)return false;lane=Data.Lanes[i];foreach(var item in lane.Phases){if(item.Content!=null&&point.x>=X(item.Start)&&point.x<=X(item.End)){phase=item;return true;}}return false;}
        protected override void Hover(Vector2 local){if(Hit(local,out var lane,out var phase))Detail(lane.EntityPath+" · lane "+lane.SourceInstance+" · "+phase.Content.Value+InstructionLabel(lane.InstructionId,lane.Selector,lane.ComponentSources,"StateChange:state")+" · "+(phase.SourceRowId??"")+" · "+(lane.Static||phase.SourceStatic?"static":phase.SourceStart.ToString())+" → "+(phase.SourceEnd?.ToString()??"ongoing"));}
        protected override void Click(Vector2 local){if(Hit(local,out var lane,out _))Select(lane.EntityIndex);}
    }
}
