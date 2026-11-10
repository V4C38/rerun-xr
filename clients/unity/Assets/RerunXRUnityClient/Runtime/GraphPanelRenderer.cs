using System;
using System.Collections.Generic;
using System.Linq;
using RerunXR.Client;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// <summary>Bounded, clipped graph panel with recycled labels and captured pan/zoom/fit.</summary>
    public sealed class GraphPanelRenderer:MonoBehaviour
    {
        public static readonly Vector2 PanelSize=RerunPanelChrome.SizeForContent(new Vector2(720,540),238);
        public static readonly Rect PanelRect=RerunPanelChrome.Bounds(PanelSize);
        public static Rect ToolbarRect(int index)=>new Rect(-344+index*70,178,62,60);
        public GraphPanel Data{get;private set;}public uint ViewId=>Data?.ViewId??0;public bool Captured{get;private set;}
        public bool Interactive=>Data!=null&&isActiveAndEnabled&&GetComponent<Canvas>().enabled&&GetComponent<CanvasGroup>().alpha>.8f;
        public RerunPanelChrome Chrome{get;private set;}public int TraceVertexCount=>graphic?.VertexCount??0;public int VisibleLabelCount=>labels.Count(t=>t.enabled);public int LabelPoolCount=>labels.Count;
        public event Action<PresentationKey> SelectionRequested;
        readonly List<TMP_Text> labels=new List<TMP_Text>();GraphGraphic graphic;RoundedPanelGraphic background;TMP_Text details;RerunTheme theme;TMP_FontAsset font;Rect graphRect;Vector2 center,pan,dragStart,initialPan;float fitScale=1,zoom=1;bool fitted;bool autoFit=true;int picked=-1;PresentationKey? selection;
        public void Initialize(RerunTheme colors,TMP_FontAsset textFont,string title)
        {
            theme=colors;font=textFont;GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;
            Chrome=gameObject.AddComponent<RerunPanelChrome>();Chrome.Initialize(theme,PanelIcon.Spatial,title,PanelSize);
            var well=new GameObject("Clipped graph",typeof(RectTransform),typeof(RectMask2D));well.transform.SetParent(transform,false);var rt=well.GetComponent<RectTransform>();graphRect=new Rect(-344,-214,688,380);rt.anchoredPosition=graphRect.center;rt.sizeDelta=graphRect.size;
            background=RerunPanelChrome.Surface(well.transform,"Authored graph background",new Rect(-graphRect.width/2,-graphRect.height/2,graphRect.width,graphRect.height),theme.dataWell);
            var draw=new GameObject("Graph nodes and edges",typeof(RectTransform),typeof(CanvasRenderer),typeof(GraphGraphic));draw.transform.SetParent(well.transform,false);graphic=draw.GetComponent<GraphGraphic>();graphic.rectTransform.sizeDelta=graphRect.size;graphic.Owner=this;graphic.raycastTarget=false;
            for(int i=0;i<64;i++){var go=new GameObject("Recycled graph label",typeof(RectTransform),typeof(CanvasRenderer),typeof(TextMeshProUGUI));go.transform.SetParent(well.transform,false);var text=go.GetComponent<TextMeshProUGUI>();text.font=font;text.fontSize=theme.Size(12);text.color=theme.text;text.raycastTarget=false;text.richText=false;text.textWrappingMode=TextWrappingModes.NoWrap;text.overflowMode=TextOverflowModes.Ellipsis;text.alignment=TextAlignmentOptions.Center;text.enabled=false;labels.Add(text);}
            var info=new GameObject("Graph source instance",typeof(RectTransform),typeof(CanvasRenderer),typeof(TextMeshProUGUI));info.transform.SetParent(transform,false);details=info.GetComponent<TextMeshProUGUI>();details.font=font;details.fontSize=theme.Size(10);details.color=theme.text;details.richText=false;details.raycastTarget=false;details.textWrappingMode=TextWrappingModes.NoWrap;details.overflowMode=TextOverflowModes.Ellipsis;details.rectTransform.anchoredPosition=new Vector2(0,-238);details.rectTransform.sizeDelta=new Vector2(670,28);
            var captions=new[]{UiLocalization.Text("Fit"),"−","+"};for(int i=0;i<captions.Length;i++){var rect=ToolbarRect(i);ControlHover.Bind(UiButton.Create(transform,captions[i],rect,captions[i],theme,out _,false,18),theme);}
        }
        public void Apply(GraphPanel data,string title)
        {
            bool changed=Data==null||Data.ViewId!=data.ViewId||Data.Nodes.Length!=data.Nodes.Length||!Data.Nodes.Select(n=>n.EntityIndex+":"+n.Id).SequenceEqual(data.Nodes.Select(n=>n.EntityIndex+":"+n.Id));
            Data=data;background.color=data.Background==null?theme.dataWell:new Color32(data.Background[0],data.Background[1],data.Background[2],data.Background[3]);Chrome.Title.text=title;Chrome.Metadata.text=data.Nodes.Length+UiLocalization.Text(" nodes · ")+data.Edges.Length+UiLocalization.Text(" edges · ≤64 labels")+(data.Settled?"":UiLocalization.Text(" · layout"));
            if(changed)details.text="";
            if(changed||!fitted||autoFit)Fit();graphic.RebuildEdges();Redraw();
        }
        public void SetSelected(PresentationKey? key){selection=key;Chrome?.SetState(false,key.HasValue&&Data!=null&&Data.Nodes.Any(n=>n.EntityIndex==key.Value.EntityIndex));graphic?.SetVerticesDirty();}
        public void Fit(){autoFit=true;if(Data==null)return;var lo=new Vector2(float.PositiveInfinity,float.PositiveInfinity);var hi=new Vector2(float.NegativeInfinity,float.NegativeInfinity);foreach(var node in Data.Nodes){var p=new Vector2(node.X,-node.Y);lo=Vector2.Min(lo,p);hi=Vector2.Max(hi,p);}if(Data.Nodes.Length==0){lo=Vector2.zero;hi=Vector2.one;}if(Data.Bounds!=null){lo=new Vector2(Data.Bounds[0],-Data.Bounds[3]);hi=new Vector2(Data.Bounds[1],-Data.Bounds[2]);center=(lo+hi)*.5f;fitScale=Mathf.Min(graphRect.width/(hi.x-lo.x),graphRect.height/(hi.y-lo.y));zoom=1;pan=Vector2.zero;fitted=true;Redraw();return;}center=(lo+hi)*.5f;bool loops=Data.Edges.Any(e=>e.Source==e.Target);fitScale=Mathf.Min((graphRect.width-90)/Mathf.Max(80,hi.x-lo.x),(graphRect.height-(loops?170:70))/Mathf.Max(60,hi.y-lo.y));zoom=1;pan=loops?new Vector2(0,-25):Vector2.zero;fitted=true;Redraw();}
        public Vector2 NodePosition(int index){var n=Data.Nodes[index];return (new Vector2(n.X,-n.Y)-center)*(fitScale*zoom)+pan;}
        public Vector2 NodeSize(int index){var n=Data.Nodes[index];return n.Label==null?Vector2.one*(n.Radius*2*zoom):new Vector2(Mathf.Clamp(n.Label.Length*7+12,20,160),20)*Mathf.Clamp(zoom,.5f,2);}
        void Redraw(){graphic?.SetVerticesDirty();if(Data==null)return;int used=0;var bounds=new Rect(-graphRect.width/2,-graphRect.height/2,graphRect.width,graphRect.height);for(int i=0;i<Data.Nodes.Length&&used<labels.Count;i++){var node=Data.Nodes[i];if(node.Label==null)continue;var position=NodePosition(i);var size=NodeSize(i);if(!bounds.Overlaps(new Rect(position-size/2,size)))continue;var text=labels[used++];text.text=node.Label;text.enabled=true;text.rectTransform.anchoredPosition=position;text.rectTransform.sizeDelta=size;text.fontSize=theme.Size(12)*Mathf.Clamp(zoom,.5f,2);}for(int i=used;i<labels.Count;i++)labels[i].enabled=false;}
        public bool RaycastDistance(Ray ray,out float distance){distance=0;return Interactive&&new Plane(transform.forward,transform.position).Raycast(ray,out distance)&&distance>=0&&distance<=5&&PanelRect.Contains((Vector2)transform.InverseTransformPoint(ray.GetPoint(distance)));}
        public bool TryNearSurface(Vector3 tip,out Ray ray,out float distance){distance=Mathf.Abs(Vector3.Dot(tip-transform.position,transform.forward));ray=new Ray(tip-transform.forward*.1f,transform.forward);return Interactive&&distance<=.012f&&PanelRect.Contains((Vector2)transform.InverseTransformPoint(tip));}
        public void Pointer(Ray ray,bool pressed,bool held)
        {
            bool hit=RaycastDistance(ray,out var distance);Chrome.SetState(hit,selection.HasValue);
            if(!held){if(Captured&&picked>=0&&(pan-initialPan).sqrMagnitude<16){var node=Data.Nodes[picked];details.text=node.Id+UiLocalization.Text(" · source ")+node.EntityIndex+UiLocalization.Text(" · instance ")+(node.Implicit?UiLocalization.Text("implicit"):node.Instance.ToString());SelectionRequested?.Invoke(new PresentationKey(ViewId,node.EntityIndex));}Release();return;}
            if(!Captured&&!hit)return;if(!new Plane(transform.forward,transform.position).Raycast(ray,out distance))return;var point=(Vector2)transform.InverseTransformPoint(ray.GetPoint(distance));
            if(pressed&&hit){Captured=true;picked=-1;dragStart=point;initialPan=pan;if(ToolbarRect(0).Contains(point)||ToolbarRect(1).Contains(point)||ToolbarRect(2).Contains(point)){if(ToolbarRect(0).Contains(point))Fit();else if(ToolbarRect(1).Contains(point)){autoFit=false;zoom=Mathf.Max(.1f,zoom/1.25f);Redraw();}else {autoFit=false;zoom=Mathf.Min(16,zoom*1.25f);Redraw();}return;}for(int i=Data.Nodes.Length-1;i>=0;i--){var p=NodePosition(i)+graphRect.center;var size=NodeSize(i);if(Data.Nodes[i].Interactive&&new Rect(p-size/2,size).Contains(point)){picked=i;break;}}}
            if(Captured&&dragStart.y<174){if((point-dragStart).sqrMagnitude>16)autoFit=false;pan=initialPan+point-dragStart;Redraw();}
        }
        public void Release(){Captured=false;picked=-1;Chrome?.SetState(false,selection.HasValue);}
        public bool IsSelected(int index)=>selection.HasValue&&selection.Value.EntityIndex==Data.Nodes[index].EntityIndex;
        void OnDisable()=>Release();
        public sealed class GraphGraphic:MaskableGraphic
        {
            public GraphPanelRenderer Owner;public int VertexCount{get;private set;}float[] slots=Array.Empty<float>();
            public void RebuildEdges(){if(Owner.Data==null)return;slots=new float[Owner.Data.Edges.Length];var groups=new Dictionary<ulong,List<int>>();for(int i=0;i<slots.Length;i++){var e=Owner.Data.Edges[i];ulong key=((ulong)Math.Min(e.Source,e.Target)<<32)|(uint)Math.Max(e.Source,e.Target);if(!groups.TryGetValue(key,out var list))groups.Add(key,list=new List<int>());list.Add(i);}foreach(var list in groups.Values)for(int j=0;j<list.Count;j++)slots[list[j]]=j-(list.Count-1)*.5f;}
            void Quad(VertexHelper mesh,Vector2 a,Vector2 b,Vector2 c,Vector2 d,Color32 color){int n=mesh.currentVertCount;mesh.AddVert(a,color,Vector2.zero);mesh.AddVert(b,color,Vector2.zero);mesh.AddVert(c,color,Vector2.zero);mesh.AddVert(d,color,Vector2.zero);mesh.AddTriangle(n,n+1,n+2);mesh.AddTriangle(n,n+2,n+3);}
            void Line(VertexHelper mesh,Vector2 a,Vector2 b,Color32 color){var delta=b-a;if(delta.sqrMagnitude<.0001f)return;var side=new Vector2(-delta.y,delta.x).normalized*.8f;Quad(mesh,a-side,a+side,b+side,b-side,color);}
            static Vector2 Boundary(Vector2 half,Vector2 direction){if(direction.sqrMagnitude<1e-12f)direction=Vector2.up;float x=Mathf.Abs(direction.x)>1e-6f?half.x/Mathf.Abs(direction.x):float.PositiveInfinity;float y=Mathf.Abs(direction.y)>1e-6f?half.y/Mathf.Abs(direction.y):float.PositiveInfinity;return direction*Mathf.Min(x,y);}
            protected override void OnPopulateMesh(VertexHelper mesh)
            {
                mesh.Clear();if(Owner?.Data==null)return;var data=Owner.Data;var edgeColor=(Color32)Owner.theme.textSubdued;
                for(int i=0;i<data.Edges.Length;i++){
                    var edge=data.Edges[i];var a=Owner.NodePosition(edge.Source);var b=Owner.NodePosition(edge.Target);var halfA=Owner.NodeSize(edge.Source)*.5f;var halfB=Owner.NodeSize(edge.Target)*.5f;Vector2 last=default,previous=default;
                    if(edge.Source==edge.Target){float radius=Mathf.Max(halfA.x,halfA.y)+18+Mathf.Abs(slots[i])*12;var origin=a+Vector2.up*(radius+halfA.y);for(int step=0;step<=8;step++){float angle=(-90+step*360f/8)*Mathf.Deg2Rad;var p=origin+new Vector2(Mathf.Cos(angle),Mathf.Sin(angle))*radius;if(step>0)Line(mesh,previous,p,edgeColor);last=previous;previous=p;}}
                    else{var direction=(b-a).normalized;if(direction.sqrMagnitude<.001f)direction=Vector2.right;var normal=new Vector2(-direction.y,direction.x);var offset=normal*(slots[i]*18*(edge.Source<edge.Target?1:-1));var control=(a+b)*.5f+offset;if((a-b).sqrMagnitude<.0001f)control=a+Vector2.up*(Mathf.Max(halfA.y,halfB.y)+24+Mathf.Abs(slots[i])*12);var start=a+Boundary(halfA,(control-a).normalized);var end=b+Boundary(halfB,(control-b).normalized);previous=start;for(int step=1;step<=8;step++){float t=step/8f;var p=(1-t)*(1-t)*start+2*(1-t)*t*control+t*t*end;Line(mesh,previous,p,edgeColor);last=previous;previous=p;}}
                    if(edge.Directed){var d=(previous-last).normalized;var side=new Vector2(-d.y,d.x);int n=mesh.currentVertCount;mesh.AddVert(previous,edgeColor,Vector2.zero);mesh.AddVert(previous-d*7+side*3.5f,edgeColor,Vector2.zero);mesh.AddVert(previous-d*7-side*3.5f,edgeColor,Vector2.zero);mesh.AddTriangle(n,n+1,n+2);}
                }
                for(int i=0;i<data.Nodes.Length;i++){var node=data.Nodes[i];var p=Owner.NodePosition(i);var half=Owner.NodeSize(i)*.5f;var color=new Color32(node.Color[0],node.Color[1],node.Color[2],node.Color[3]);if(Owner.IsSelected(i))color=Owner.theme.selection;Quad(mesh,p-half,new Vector2(p.x-half.x,p.y+half.y),p+half,new Vector2(p.x+half.x,p.y-half.y),color);}
                VertexCount=mesh.currentVertCount;if(VertexCount>65000)throw new InvalidOperationException("Graph vertex admission invariant violated");
            }
        }
    }
}
