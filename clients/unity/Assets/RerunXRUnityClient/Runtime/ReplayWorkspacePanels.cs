using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.UI;

namespace RerunXR.Presentation
{
    /// <summary>Functional blueprint layout and a bounded, recycled recorded-entity browser.</summary>
    public sealed class ReplayWorkspacePanels : MonoBehaviour
    {
        const int RowCount=18;
        const float Width=700, Height=520, RowHeight=22;
        sealed class Row { public string Path;public uint Id;public string Source;public string Reason; public bool Unsupported; public PresentationKey Key; }
        readonly List<Row> source=new List<Row>(), filtered=new List<Row>();
        readonly Dictionary<uint,Rect> rectangles=new Dictionary<uint,Rect>();
        readonly HashSet<uint> hiddenViews=new HashSet<uint>(),hiddenSources=new HashSet<uint>();
        readonly List<uint> knownViews=new List<uint>();
        readonly List<Text> labels=new List<Text>();
        readonly List<Text> focusLabels=new List<Text>();
        readonly string[] filterOptions={"","/world","/plots","/tf","unsupported"};
        RectTransform tree;
        Transform sceneAnchor;
        uint treeView;
        public void SetAnchor(Transform anchor) { sceneAnchor=anchor; }
        Text header,viewControls;
        RerunTheme theme;
        Font font;
        string filter="",recordingId="";
        int offset;
        public int RecycledRowCount=>labels.Count;
        public int VisibleRowCount=>labels.Count(label=>label.gameObject.activeSelf);
        public bool BrowserVisible=>tree!=null&&tree.GetComponent<Canvas>().enabled&&tree.gameObject.activeInHierarchy;
        public Vector3[] BrowserWorldCorners { get { if(tree==null)return Array.Empty<Vector3>();var corners=new Vector3[4];tree.GetWorldCorners(corners);return corners; } }
        public bool Captured {get;private set;}
        public uint[] VisibleViews=>knownViews.Where(v=>!hiddenViews.Contains(v) && (!rectangles.TryGetValue(v,out var rect) || (rect.width>0 && rect.height>0))).ToArray();
        public bool SourceVisible(uint entityIndex)=>!hiddenSources.Contains(entityIndex);
        public event Action VisibilityChanged;
        public event Action<PresentationKey> FocusRequested;
        public void Initialize(RerunTheme colors)
        {
            theme=colors; font=Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            var root=new GameObject("Recorded entity browser",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));
            root.transform.SetParent(transform,false); tree=root.GetComponent<RectTransform>();
            tree.sizeDelta=new Vector2(Width,Height);tree.localScale=Vector3.one*.000625f*theme.xrScale;
            tree.localPosition=new Vector3(.75f,-.5f,0);
            root.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;
            Surface(tree,"Entity browser",new Rect(-Width/2,-Height/2,Width,Height),theme.panel);
            header=Label(tree,"",new Rect(-340,220,680,32),16);
            viewControls=Label(tree,"",new Rect(-340,194,680,26),12);
            for(var i=0;i<RowCount;i++) {
                labels.Add(Label(tree,"",new Rect(-340,166-i*RowHeight,590,RowHeight),12));
                focusLabels.Add(Label(tree,"Focus >",new Rect(260,166-i*RowHeight,80,RowHeight),12));
            }
            Label(tree,"< previous                         next >",new Rect(-340,-250,680,30),14);
        }
        public void Apply(JObject blueprint,JObject recording,IEnumerable<SceneEntity> representations)
        {
            if(tree==null)return;
            var incoming=(string)recording?["store_id"]??"";
            if(incoming!=recordingId){recordingId=incoming;hiddenSources.Clear();hiddenViews.Clear();offset=0;}
            var previous=new HashSet<uint>(knownViews);knownViews.Clear();rectangles.Clear();
            var views=blueprint?["views"] as JArray;
            if(views!=null)foreach(var view in views.OfType<JObject>()) if(view["view_id"]!=null){knownViews.Add((uint)view["view_id"]);if((string)view["class"]=="EntityTree")treeView=(uint)view["view_id"];}
            var containers=(blueprint?["containers"] as JArray)?.OfType<JObject>().ToDictionary(c=>(uint)c["container_id"],c=>c) ?? new Dictionary<uint,JObject>();
            var rootId=(uint?)(blueprint?["root_container"])??0;
            if(containers.ContainsKey(rootId))LayoutContainer(rootId,new Rect(0,0,1,1),containers,new HashSet<uint>());
            else foreach(var id in knownViews)rectangles[id]=new Rect(0,0,1,1);
            var reps=representations.ToList();
            var active=reps.GroupBy(e=>e.entity_idx).ToDictionary(g=>g.Key,g=>g.ToList());
            source.Clear();
            var catalog=recording?["entities"] as JArray;
            if(catalog!=null)foreach(var e in catalog.OfType<JObject>()) {
                var id=(uint?)e["entity_idx"]??0;active.TryGetValue(id,out var matches);
                var rep=matches?.FirstOrDefault();
                source.Add(new Row {Id=id,Path=(string)e["path"]??"/",Source=(string)e["source"]??"recording",
                    Unsupported=matches!=null&&matches.Any(value=>value.kind=="unsupported"),Reason=matches==null?"":string.Join("; ",matches.Select(v=>(string)v.Parameters["reason"]).Where(v=>!string.IsNullOrEmpty(v)).Distinct()),Key=rep?.Key??new PresentationKey(0,id)});
            }
            else foreach(var e in reps.GroupBy(e=>e.entity_idx).Select(g=>g.First()))source.Add(new Row {Id=e.entity_idx,Path=(string)e.Parameters["entity_path"]??e.entity_idx.ToString(),Source="recording",Unsupported=e.kind=="unsupported",Reason=(string)e.Parameters["reason"]??"",Key=e.Key});
            source.Sort((a,b)=>StringComparer.Ordinal.Compare(a.Path,b.Path));
            Refilter();
            if(!previous.SetEquals(knownViews))VisibilityChanged?.Invoke();
        }
        void LayoutContainer(uint id,Rect area,Dictionary<uint,JObject> containers,HashSet<uint> ancestors)
        {
            if(!ancestors.Add(id)||!containers.TryGetValue(id,out var container))return;
            var children=(container["children"] as JArray)?.OfType<JObject>().ToList()??new List<JObject>();
            var kind=(string)container["kind"]??"Horizontal";
            var shares=children.Select(c=>Math.Max(.001f,(float?)c["share"]??1)).ToArray();var total=shares.Sum();float at=0;
            var active=(int?)container["active_tab"]??0;
            var columns=Mathf.Max(1,Mathf.CeilToInt(Mathf.Sqrt(children.Count)));
            for(var i=0;i<children.Count;i++){
                var child=children[i];var fraction=shares[i]/total;Rect rect;
                if(kind=="Tabs")rect=i==active?area:new Rect(0,0,0,0);
                else if(kind=="Grid"){var rows=Mathf.CeilToInt(children.Count/(float)columns);rect=new Rect(area.x+(i%columns)*area.width/columns,area.y+(i/columns)*area.height/rows,area.width/columns,area.height/rows);}
                else if(kind=="Vertical")rect=new Rect(area.x,area.y+at*area.height,area.width,fraction*area.height);
                else rect=new Rect(area.x+at*area.width,area.y,fraction*area.width,area.height);
                at+=fraction;
                if(child["view_id"]!=null)rectangles[(uint)child["view_id"]]=rect;
                else if(child["container_id"]!=null)LayoutContainer((uint)child["container_id"],rect,containers,new HashSet<uint>(ancestors));
            }
        }
        void LateUpdate()
        {
            if(tree==null||sceneAnchor==null||!TryGetViewRect(treeView,out var rectangle))return;
            tree.GetComponent<Canvas>().enabled=!hiddenViews.Contains(treeView)&&rectangle.width>0&&rectangle.height>0;
            tree.position=sceneAnchor.position+sceneAnchor.rotation*new Vector3((rectangle.center.x-.5f)*1.6f,.35f+(.5f-rectangle.center.y)*.9f,0);
            tree.rotation=sceneAnchor.rotation;
            tree.localScale=Vector3.one*Mathf.Max(0,Mathf.Min(rectangle.width*1.6f/Width,rectangle.height*.9f/Height)*.94f);
        }
        public bool TryGetViewRect(uint id,out Rect rect)=>rectangles.TryGetValue(id,out rect);
        public void SetViewVisible(uint id,bool visible){if(visible?hiddenViews.Remove(id):hiddenViews.Add(id))VisibilityChanged?.Invoke();}
        public void SetSourceVisible(uint id,bool visible){if(visible?hiddenSources.Remove(id):hiddenSources.Add(id)){Refresh();VisibilityChanged?.Invoke();}}
        public void SetFilter(string text){filter=text??"";offset=0;Refilter();}
        void Refilter(){filtered.Clear();filtered.AddRange(source.Where(r=>filter.Length==0||(filter=="unsupported"?r.Unsupported||!string.IsNullOrEmpty(r.Reason):r.Path.IndexOf(filter,StringComparison.OrdinalIgnoreCase)>=0||r.Reason.IndexOf(filter,StringComparison.OrdinalIgnoreCase)>=0)));offset=Math.Min(offset,Math.Max(0,filtered.Count-RowCount));Refresh();}
        void Refresh(){if(header==null)return;viewControls.text="Views: "+string.Join("  ",knownViews.Select(v=>(hiddenViews.Contains(v)?"[ ]":"[x]")+v));header.text=$"Recorded entities {filtered.Count}/{source.Count}"+"  Filter: "+(filter.Length==0?"All":filter)+"  [click to cycle]";for(var i=0;i<labels.Count;i++){var at=offset+i;var label=labels[i];label.gameObject.SetActive(at<filtered.Count);focusLabels[i].gameObject.SetActive(at<filtered.Count);if(at>=filtered.Count)continue;var r=filtered[at];label.text=(SourceVisible(r.Id)?"[x] ":"[ ] ")+r.Path+"  · "+r.Source+(string.IsNullOrEmpty(r.Reason)?"":"  ⚠ "+r.Reason);label.color=string.IsNullOrEmpty(r.Reason)?theme.text:theme.warning;}}
        public bool NearSurface(Vector3 worldPoint)=>tree!=null&&gameObject.activeInHierarchy&&Mathf.Abs(Vector3.Dot(worldPoint-tree.position,tree.forward))<.012f&&new Rect(-Width/2,-Height/2,Width,Height).Contains((Vector2)tree.InverseTransformPoint(worldPoint));
        public void Pointer(Ray ray,bool pressed,bool held){if(!held){Release();return;}if(!pressed||tree==null||!gameObject.activeInHierarchy)return;var plane=new Plane(tree.forward,tree.position);if(!plane.Raycast(ray,out var distance)||distance<0||distance>5)return;var p=(Vector2)tree.InverseTransformPoint(ray.GetPoint(distance));if(!new Rect(-Width/2,-Height/2,Width,Height).Contains(p))return;Captured=true;if(p.y>220){var next=(Array.IndexOf(filterOptions,filter)+1)%filterOptions.Length;SetFilter(filterOptions[next]);return;}if(p.y>194){var index=Mathf.FloorToInt((p.x+Width/2)/Width*knownViews.Count);if(index>=0&&index<knownViews.Count){var id=knownViews[index];SetViewVisible(id,hiddenViews.Contains(id));Refresh();}return;}if(p.y< -220){offset=Mathf.Clamp(offset+(p.x<0?-RowCount:RowCount),0,Math.Max(0,filtered.Count-RowCount));Refresh();return;}var row=Mathf.FloorToInt((188-p.y)/RowHeight);var at=offset+row;if(row<0||row>=RowCount||at>=filtered.Count)return;var entry=filtered[at];if(p.x>260)FocusRequested?.Invoke(entry.Key);else SetSourceVisible(entry.Id,!SourceVisible(entry.Id));}
        public void Release(){Captured=false;}
        void OnDisable(){Release();}
        Image Surface(Transform parent,string name,Rect rect,Color color){var go=new GameObject(name,typeof(RectTransform),typeof(Image));go.transform.SetParent(parent,false);var im=go.GetComponent<Image>();im.color=color;im.raycastTarget=false;im.rectTransform.anchoredPosition=rect.center;im.rectTransform.sizeDelta=rect.size;return im;}
        Text Label(Transform parent,string text,Rect rect,int size){var go=new GameObject("Entity row",typeof(RectTransform),typeof(Text));go.transform.SetParent(parent,false);var label=go.GetComponent<Text>();label.font=font;label.fontSize=size;label.text=text;label.color=theme.text;label.supportRichText=false;label.horizontalOverflow=HorizontalWrapMode.Wrap;label.verticalOverflow=VerticalWrapMode.Truncate;label.raycastTarget=false;label.rectTransform.anchoredPosition=rect.center;label.rectTransform.sizeDelta=rect.size;return label;}
    }
}
