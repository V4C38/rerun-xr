using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// <summary>Bounded selection inspector and actual per-source rate controls.</summary>
    public sealed class SelectionPanelRenderer:MonoBehaviour
    {
        const int PageSize=7;static readonly Rect Area=new Rect(-320,-220,640,440);
        public static readonly Rect MinusRect=new Rect(108,102,38,26),PlusRect=new Rect(152,102,38,26),InheritRect=new Rect(198,102,104,26),CloseRect=new Rect(278,182,28,26),PreviousRect=new Rect(-302,-204,72,26),NextRect=new Rect(230,-204,72,26);
        Canvas canvas;CanvasGroup group;RerunPanelChrome chrome;RerunTheme theme;MotionSystem workspace;Text summary,rate,delivery,pageLabel;
        readonly List<Text> rows=new List<Text>();readonly Dictionary<Rect,RoundedPanelGraphic> controls=new Dictionary<Rect,RoundedPanelGraphic>();JArray components=new JArray();SourceSelection selected;EntityRate currentRate;bool shown,pending,hovered;int page;
        public event Action<string> ClassRequested;public EntityRate CurrentRate=>currentRate;
        public static readonly Rect ClassRect=new Rect(-302,100,92,28);
        public event Action<int> RateStepRequested;public event Action InheritRequested,Closed;
        public SourceSelection Selection=>selected;public int RowPoolCount=>rows.Count;public int Page=>page;public bool Captured{get;private set;}public bool Visible=>canvas!=null&&canvas.enabled&&group.alpha>.8f;
        public void Initialize(MotionSystem motion,RerunTheme value){workspace=motion;theme=value;canvas=gameObject.AddComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;gameObject.AddComponent<GraphicRaycaster>();group=gameObject.AddComponent<CanvasGroup>();group.blocksRaycasts=false;var rect=GetComponent<RectTransform>();rect.sizeDelta=Area.size;chrome=gameObject.AddComponent<RerunPanelChrome>();chrome.Initialize(theme,PanelIcon.Entities,"Selection",Area.size);summary=RerunPanelChrome.Label(transform,"",new Rect(-302,136,570,44),theme,theme.smallSize,true);rate=RerunPanelChrome.Label(transform,"",new Rect(-200,98,296,34),theme,theme.smallSize,true);
            Add(ClassRect,"Rate class");Add(MinusRect,"−");Add(PlusRect,"+");Add(InheritRect,"Inherit");Add(CloseRect,"×");Add(PreviousRect,"Previous");Add(NextRect,"Next");pageLabel=RerunPanelChrome.Label(transform,"",new Rect(-220,-204,440,26),theme,theme.smallSize,true);pageLabel.alignment=TextAnchor.MiddleCenter;
            delivery=RerunPanelChrome.Label(transform,"",new Rect(-302,70,604,24),theme,theme.smallSize,true);
            for(int i=0;i<PageSize;i++)rows.Add(RerunPanelChrome.Label(transform,"",new Rect(-302,34-i*31,604,30),theme,theme.smallSize,true));
        }
        void Add(Rect rect,string title){controls.Add(rect,RerunPanelChrome.Surface(transform,"Selection "+title,rect,theme.title,theme.radiusChip));var label=RerunPanelChrome.Label(transform,title,rect,theme,theme.smallSize,true);label.alignment=TextAnchor.MiddleCenter;}
        public void Present(SourceSelection value){selected=value;currentRate=value.Rate;components=value.Components;shown=true;pending=false;page=0;Refresh();}
        public void SetRate(EntityRate value){currentRate=value;pending=false;Refresh();}
        public void SetPending(bool value){pending=value;Refresh();}
        public void Close(){shown=false;Release();Closed?.Invoke();}
        public void ResetScene(){selected=null;currentRate=null;components.Clear();shown=false;pending=false;page=0;Release();Refresh();}
        void Refresh(){if(summary==null)return;if(selected==null){summary.text="";rate.text="";foreach(var row in rows)row.text="";return;}delivery.text=$"DELIVERY: {selected.DeliveredHz:0.###} Hz · SOURCE: {selected.SourceHz:0.###} Hz"+(selected.SourceDensity.HasValue?$" · {selected.DeliveredDensity}/{selected.SourceDensity} {selected.DensityUnit}":"");var hit=selected.Hit;summary.text=$"{selected.Path}\n{selected.SpaceOrigin} · {hit?["pos"]?.ToString(Formatting.None)??"source inspection"} · {selected.Time}";rate.text=currentRate==null?"No streamed geometry rate on this source":$"{(currentRate.Class=="transforms"?"Instance poses":currentRate.Class)} · class {currentRate.ClassCap} Hz\nENTITY cap: {(currentRate.Desired.HasValue?currentRate.Desired+" Hz":"inherit")} → {currentRate.Effective} Hz"+(pending?" · waiting":"");page=Mathf.Clamp(page,0,Math.Max(0,(components.Count-1)/PageSize));for(int i=0;i<rows.Count;i++){int at=page*PageSize+i;rows[i].text=at>=components.Count?"":Compact((JObject)components[at]);rows[i].color=at<components.Count&&components[at]["reason"]!=null?theme.warning:theme.text;}pageLabel.text=$"{page+1}/{Math.Max(1,(components.Count+PageSize-1)/PageSize)}"+(selected.Truncated?" · bounded preview":"");chrome.Metadata.text=pending?"waiting":hit==null?"source component previews":hit["source_pixel"]!=null?"source pixel "+hit["source_pixel"].ToString(Formatting.None):"delivered primitive "+hit["primitive_index"]+" · source preview";}
        static string Compact(JObject row){var name=(string)row["component"]??"";var value=row["reason"]??row["value"];var text=$"{name}{((bool?)row["preview"]==true?" [preview]":"")}: {value?.ToString(Formatting.None)}";return text.Length<=220?text:text.Substring(0,219)+"…";}
        void LateUpdate(){if(canvas==null)return;PanelMotion.ResolveSlot(workspace,new Vector3(.82f,.18f,.04f),out var position,out var rotation);PanelMotion.SetPersistenceKey(transform,"selection-inspector");var motion=PanelMotion.Apply(transform,workspace,position,rotation,.0008f,shown&&selected!=null&&workspace.requested,20);canvas.enabled=motion.Visibility!=WorkspaceVisibility.Hidden;group.alpha=motion.Opacity;chrome.SetState(hovered,selected!=null);}
        public bool RaycastDistance(Ray ray,out float distance){distance=0;return Visible&&new Plane(transform.forward,transform.position).Raycast(ray,out distance)&&distance>=0&&distance<=5&&Area.Contains((Vector2)transform.InverseTransformPoint(ray.GetPoint(distance)));}
        public bool TryNearSurface(Vector3 tip,out Ray ray,out float distance){distance=Mathf.Abs(Vector3.Dot(tip-transform.position,transform.forward));ray=new Ray(tip-transform.forward*.1f,transform.forward);return Visible&&distance<=.012f&&Area.Contains((Vector2)transform.InverseTransformPoint(tip));}
        public void Pointer(Ray ray,bool pressed,bool held){bool hit=RaycastDistance(ray,out var distance);hovered=hit;var point=hit?(Vector2)transform.InverseTransformPoint(ray.GetPoint(distance)):Vector2.one*float.MaxValue;foreach(var control in controls)control.Value.color=control.Key.Contains(point)?theme.hover:theme.title;if(!held){Captured=false;return;}if(!hit||!pressed)return;Captured=true;if(CloseRect.Contains(point)){Close();return;}if(PreviousRect.Contains(point)){page--;Refresh();return;}if(NextRect.Contains(point)){page++;Refresh();return;}if(pending||currentRate==null)return;if(ClassRect.Contains(point)){var classes=selected.RateClasses;if(classes.Length>1)ClassRequested?.Invoke(classes[(Array.IndexOf(classes,currentRate.Class)+1)%classes.Length]);return;}if(MinusRect.Contains(point))RateStepRequested?.Invoke(-1);else if(PlusRect.Contains(point))RateStepRequested?.Invoke(1);else if(InheritRect.Contains(point))InheritRequested?.Invoke();}
        public void Release(){Captured=false;hovered=false;}
    }
}
