using System;
using System.Collections.Generic;
using RerunXR.Client;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// <summary>Bounded shared chrome and pointer surface for categorical/scalar panels.</summary>
    public abstract class CategoricalPanelRenderer:MonoBehaviour
    {
        public static readonly Vector2 PanelSize=RerunPanelChrome.SizeForContent(new Vector2(720,540),234);
        public static readonly Rect PanelRect=RerunPanelChrome.Bounds(PanelSize);
        public static Rect ToolbarRect(int index)=>new Rect(-338+index*96,174,88,60);
        public RerunPanelChrome Chrome{get;private set;}
        public bool Captured{get;private set;}
        public bool Interactive=>isActiveAndEnabled&&GetComponent<Canvas>().enabled&&GetComponent<CanvasGroup>().alpha>.8f&&Ready;
        public int TraceVertexCount{get{int n=0;foreach(var g in graphics)n+=g.VertexCount;return n;}}
        public int LabelPoolCount=>labels.Count;
        public int VisibleLabelCount{get{int count=0;foreach(var label in labels)if(label.enabled)count++;return count;}}
        public event Action<PresentationKey> SelectionRequested;
        public uint[] NonInteractiveSources=Array.Empty<uint>();
        public abstract uint ViewId{get;}
        protected abstract bool Ready{get;}
        protected RerunTheme theme;protected readonly Rect Well=new Rect(-338,-190,676,340);
        readonly List<TMP_Text> labels=new List<TMP_Text>();readonly List<CategoryGraphic> graphics=new List<CategoryGraphic>();Text details;
        ComponentMappingDiagnostic[] mappingDiagnostics=Array.Empty<ComponentMappingDiagnostic>();int issueIndex=-1;
        public int MappingDiagnosticCount=>mappingDiagnostics.Length;
        protected void SetMappingDiagnostics(ComponentMappingDiagnostic[] issues){bool changed=issues.Length!=mappingDiagnostics.Length;for(int i=0;!changed&&i<issues.Length;i++){var a=issues[i];var b=mappingDiagnostics[i];changed=a.EntityIndex!=b.EntityIndex||a.InstructionId!=b.InstructionId||a.EntityPath!=b.EntityPath||a.Message!=b.Message;}mappingDiagnostics=issues;if(!changed)return;issueIndex=-1;if(issues.Length>0)ShowMappingIssue();}
        void ShowMappingIssue(){if(mappingDiagnostics.Length==0){Detail(UiLocalization.Text("No component mapping errors"));return;}issueIndex=(issueIndex+1)%mappingDiagnostics.Length;var issue=mappingDiagnostics[issueIndex];Detail((issueIndex+1)+"/"+mappingDiagnostics.Length+" · "+issue.EntityPath+" · "+issue.InstructionId+" · "+issue.Message);}
        protected static string InstructionLabel(string id,string selector,ComponentMappingSource[] sources,string target){if(string.IsNullOrEmpty(id))return "";string tag=selector;if(string.IsNullOrEmpty(tag))foreach(var source in sources)if(source.Target==target&&source.Origin!="recording")tag=source.Origin;return " · "+(string.IsNullOrEmpty(tag)?id.Substring(0,Math.Min(8,id.Length)):tag);}
        protected PresentationKey? selected;Vector2 dragStart,previous;bool moved;int labelsUsed;
        public void Initialize(RerunTheme colors,TMP_FontAsset font,string title)
        {
            theme=colors;GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;
            Chrome=gameObject.AddComponent<RerunPanelChrome>();Chrome.Initialize(theme,PanelIcon.Plot,title,PanelSize);
            var well=new GameObject("Clipped categorical data",typeof(RectTransform),typeof(RectMask2D));well.transform.SetParent(transform,false);var wr=well.GetComponent<RectTransform>();wr.anchoredPosition=Well.center;wr.sizeDelta=Well.size;
            RerunPanelChrome.Surface(well.transform,"Data well",new Rect(-Well.width/2,-Well.height/2,Well.width,Well.height),theme.dataWell);
            for(int part=0;part<8;part++){var go=new GameObject("Bounded category geometry "+part,typeof(RectTransform),typeof(CanvasRenderer),typeof(CategoryGraphic));go.transform.SetParent(well.transform,false);var graphic=go.GetComponent<CategoryGraphic>();graphic.rectTransform.sizeDelta=Well.size;graphic.Owner=this;graphic.Part=part;graphic.raycastTarget=false;graphics.Add(graphic);}
            for(int i=0;i<48;i++){var item=new GameObject("Recycled category label",typeof(RectTransform),typeof(CanvasRenderer),typeof(TextMeshProUGUI));item.transform.SetParent(well.transform,false);var text=item.GetComponent<TextMeshProUGUI>();text.font=font;text.fontSize=theme.Size(11);text.color=theme.text;text.raycastTarget=false;text.richText=false;text.textWrappingMode=TextWrappingModes.NoWrap;text.overflowMode=TextOverflowModes.Ellipsis;text.alignment=TextAlignmentOptions.MidlineLeft;text.enabled=false;labels.Add(text);}
            details=RerunPanelChrome.Label(transform,UiLocalization.Text("Hover an interval or bar for original source details"),new Rect(-338,-216,676,20),theme,theme.smallSize);details.supportRichText=false;
            var buttons=new[]{UiLocalization.Text("Fit"),"−","+","‹","›",this is StateTimelinePanelRenderer?UiLocalization.Text("Labels"):UiLocalization.Text("Legend"),UiLocalization.Text("Mappings")};for(int i=0;i<buttons.Length;i++){var surface=UiButton.Create(transform,"Control "+buttons[i],ToolbarRect(i),buttons[i],theme,out _,false,RerunTheme.DefaultBodyTextSize);ControlHover.Bind(surface,theme);}
        }
        protected void Detail(string text){details.text=text;}
        protected void Invalidate(){foreach(var graphic in graphics)graphic.SetVerticesDirty();labelsUsed=0;PlaceLabels();for(int i=labelsUsed;i<labels.Count;i++)labels[i].enabled=false;}
        protected virtual void PlaceLabels(){}
        protected void Label(string value,Rect rect,Color? color=null){if(labelsUsed>=labels.Count)return;var text=labels[labelsUsed++];text.text=value;text.enabled=true;text.color=color??theme.text;text.rectTransform.anchoredPosition=rect.center;text.rectTransform.sizeDelta=rect.size;}
        public void SetSelected(PresentationKey? key){selected=key;Chrome?.SetState(false,key.HasValue&&Contains(key.Value.EntityIndex));if(Ready)Invalidate();}
        protected abstract bool Contains(uint source);
        protected void Select(uint source){if(Array.IndexOf(NonInteractiveSources,source)<0)SelectionRequested?.Invoke(new PresentationKey(ViewId,source));}
        public bool RaycastDistance(Ray ray,out float distance){distance=0;return Interactive&&new Plane(transform.forward,transform.position).Raycast(ray,out distance)&&distance>=0&&distance<=5&&PanelRect.Contains((Vector2)transform.InverseTransformPoint(ray.GetPoint(distance)));}
        public bool TryNearSurface(Vector3 tip,out Ray ray,out float distance){distance=Mathf.Abs(Vector3.Dot(tip-transform.position,transform.forward));ray=new Ray(tip-transform.forward*.1f,transform.forward);return Interactive&&distance<=.012f&&PanelRect.Contains((Vector2)transform.InverseTransformPoint(tip));}
        public void Pointer(Ray ray,bool pressed,bool held){bool hit=RaycastDistance(ray,out float distance);Chrome?.SetState(hit,selected.HasValue&&Contains(selected.Value.EntityIndex));
            if(!hit&&!Captured)return;if(!new Plane(transform.forward,transform.position).Raycast(ray,out distance))return;var point=(Vector2)transform.InverseTransformPoint(ray.GetPoint(distance));
            if(!held){if(Captured&&!moved&&Well.Contains(point))Click(point-Well.center);Release();if(hit&&Well.Contains(point))Hover(point-Well.center);return;}
            if(pressed&&hit){Captured=true;moved=false;dragStart=previous=point;if(point.y>=174&&point.y<234){int control=Mathf.FloorToInt((point.x+338)/96);if(control>=0&&control<7&&ToolbarRect(control).Contains(point)){if(control==6)ShowMappingIssue();else Control(control);}return;}}
            if(Captured&&Well.Contains(dragStart)){if((point-dragStart).sqrMagnitude>16)moved=true;if(moved)Drag(point-previous);previous=point;}
        }
        public void Release(){Captured=false;}
        void OnDisable(){Release();}
        protected abstract void Control(int index);protected abstract void Click(Vector2 local);protected abstract void Hover(Vector2 local);protected abstract void Drag(Vector2 delta);
        protected abstract void Build(VertexHelper helper,int part);
        // uGUI converts vertex colors for the active color space. Supplying
        // already-linear values here would apply that conversion twice.
        protected static UnityEngine.Color Color(byte[] rgba)=>new Color32(rgba[0],rgba[1],rgba[2],rgba[3]);
        protected static void Quad(VertexHelper h,Rect rect,Color color){if(rect.width<=0||rect.height<=0)return;int start=h.currentVertCount;var vertex=UIVertex.simpleVert;vertex.color=color;vertex.position=new Vector3(rect.xMin,rect.yMin);h.AddVert(vertex);vertex.position=new Vector3(rect.xMax,rect.yMin);h.AddVert(vertex);vertex.position=new Vector3(rect.xMax,rect.yMax);h.AddVert(vertex);vertex.position=new Vector3(rect.xMin,rect.yMax);h.AddVert(vertex);h.AddTriangle(start,start+1,start+2);h.AddTriangle(start,start+2,start+3);}
        public sealed class CategoryGraphic:MaskableGraphic{internal CategoricalPanelRenderer Owner;internal int Part;public int VertexCount{get;private set;}protected override void OnPopulateMesh(VertexHelper helper){helper.Clear();if(Owner!=null&&Owner.Ready)Owner.Build(helper,Part);VertexCount=helper.currentVertCount;}}
    }
}
