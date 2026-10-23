using RerunXR.Client;
using UnityEngine;
using UnityEngine.UI;

namespace RerunXR.Presentation
{
    /// <summary>One recycled mesh, bounded by the 2048-bin wire limit. Zero-count bins remain gaps.</summary>
    public sealed class TimelineDensityGraphic : MaskableGraphic
    {
        TimelineDensity source;
        TimelineRange highlight,displayBounds;
        Rect area;
        Color inside,outside;
        public int NonemptyBins {get;private set;}
        public int GeneratedVertices {get;private set;}
        public ulong TotalRows => source?.TotalCount ?? 0;
        public void Configure(TimelineDensity data,TimelineRange selected,Rect rect,RerunTheme theme,TimelineRange? display=null)
        {
            var bounds=display??data.Bounds;
            if(displayBounds.Start==bounds.Start&&displayBounds.End==bounds.End&&ReferenceEquals(source,data)&&highlight.Start==selected.Start&&highlight.End==selected.End&&area==rect)return;
            source=data;displayBounds=bounds;highlight=selected;area=rect;inside=theme.graphRange;outside=theme.graphOutside;raycastTarget=false;SetVerticesDirty();
        }
        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();NonemptyBins=GeneratedVertices=0;if(source==null)return;
            ulong maximum=0;foreach(var bin in source.Bins)if(bin.Count>maximum)maximum=bin.Count;
            if(maximum==0)return;
            foreach(var bin in source.Bins)
            {
                if(bin.Count==0)continue;NonemptyBins++;
                var height=Mathf.Max(1,(float)((double)bin.Count/maximum)*area.height);
                var selectedStart=System.Math.Max(bin.Start,highlight.Start);var selectedEnd=System.Math.Min(bin.End,highlight.End);
                if(selectedStart>selectedEnd)Bar(mesh,bin.Start,(decimal)bin.End+1,height,outside);
                else {
                    if(bin.Start<selectedStart)Bar(mesh,bin.Start,selectedStart,height,outside);
                    Bar(mesh,selectedStart,(decimal)selectedEnd+1,height,inside);
                    if(selectedEnd<bin.End)Bar(mesh,(decimal)selectedEnd+1,(decimal)bin.End+1,height,outside);
                }
            }
            GeneratedVertices=mesh.currentVertCount;
        }
        void Bar(VertexHelper mesh,decimal start,decimal end,float height,Color tint)
        {
            start=System.Math.Max(start,displayBounds.Start);end=System.Math.Min(end,(decimal)displayBounds.End+1);
            if(end<=start)return;
            var span=(decimal)displayBounds.End-displayBounds.Start+1;
            var left=area.x+(float)((start-displayBounds.Start)/span)*area.width;
            var right=area.x+(float)((end-displayBounds.Start)/span)*area.width;
            right=Mathf.Max(left+1,right);right=Mathf.Min(area.xMax,right);
            var i=mesh.currentVertCount;mesh.AddVert(new Vector2(left,area.y),tint,Vector2.zero);mesh.AddVert(new Vector2(left,area.y+height),tint,Vector2.zero);
            mesh.AddVert(new Vector2(right,area.y+height),tint,Vector2.zero);mesh.AddVert(new Vector2(right,area.y),tint,Vector2.zero);
            mesh.AddTriangle(i,i+1,i+2);mesh.AddTriangle(i,i+2,i+3);
        }
    }
}
