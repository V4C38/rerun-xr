using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.UI;

namespace RerunXR.Presentation
{
    /// <summary>Source-derived layout, interactive tab containers and eighteen recycled source rows.</summary>
    public sealed partial class ReplayWorkspacePanels : MonoBehaviour
    {
        const int RowCount=18,PageRows=12;
        const float Width=700,Height=600,RowTop=196;
        sealed class Row {public string Path,Source,Reason;public uint Id;public bool Unsupported;public PresentationKey Key;}
        sealed class Button {public RoundedPanelGraphic Fill;public Image Icon;public Text Label;public uint Id;public Rect Rect;}
        sealed class Tabs {public uint Id;public Rect Area;public GameObject Root;public Canvas Canvas;public CanvasGroup Group;public readonly List<Button> Buttons=new List<Button>();public string[] Names;}
        readonly List<Row> source=new List<Row>(),filtered=new List<Row>();
        readonly Dictionary<uint,Rect> rectangles=new Dictionary<uint,Rect>();
        readonly HashSet<uint> hiddenViews=new HashSet<uint>(),hiddenSources=new HashSet<uint>();
        readonly List<uint> knownViews=new List<uint>();
        readonly Dictionary<uint,string> viewNames=new Dictionary<uint,string>();
        readonly Dictionary<uint,int> activeTabs=new Dictionary<uint,int>();
        readonly Dictionary<uint,bool> visibilityOverrides=new Dictionary<uint,bool>();
        BlueprintLayout parsedLayout;
        public IReadOnlyDictionary<uint,int> ActiveTabOverrides=>activeTabs;
        public IReadOnlyDictionary<uint,bool> VisibilityOverrides=>visibilityOverrides;
        readonly Dictionary<uint,Tabs> tabs=new Dictionary<uint,Tabs>();
        readonly List<Text> labels=new List<Text>();
        readonly List<Image> visibilityIcons=new List<Image>(),focusIcons=new List<Image>();
        readonly List<Text> focusLabels=new List<Text>();
        readonly List<RoundedPanelGraphic> rowFills=new List<RoundedPanelGraphic>();
        readonly List<Button> viewButtons=new List<Button>();
        readonly string[] filters={"","/world","/plots","/tf","unsupported"};
        RectTransform tree;
        Transform sceneAnchor;
        uint treeView;bool hasTreeView;int viewOffset;string budgetNotice="";
        const int ViewPageSize=8;Text previousViews,nextViews;
        public int ViewControlPoolCount=>viewButtons.Count;public int ViewPageOffset=>viewOffset;
        RerunPanelChrome chrome;
        Text filterText,detail,selectionDetails,capLabel;
        RoundedPanelGraphic capMinus,capPlus;
        bool rateEnabled,splatControls;
        Text splatDensityLabel,splatDegreeLabel;readonly List<GameObject> splatControlNodes=new List<GameObject>();
        RoundedPanelGraphic splatDensityMinus,splatDensityPlus,splatDegreeMinus,splatDegreePlus;
        public event Action<int> SplatDensityStepRequested,SplatDegreeStepRequested;
        public static readonly Rect SplatDensityMinusRect=new Rect(-70,-212,34,24),SplatDensityPlusRect=new Rect(-30,-212,34,24),SplatDegreeMinusRect=new Rect(242,-212,42,24),SplatDegreePlusRect=new Rect(292,-212,42,24);
        public bool SplatControlsVisible=>splatControls;
        public void SetSplatControls(int count,int degree,bool visible){if(selectionDetails==null)return;splatControls=visible;foreach(var node in splatControlNodes)node.SetActive(visible);splatDensityLabel.text=$"CLASS density: {count/1000f:0.#}k";splatDegreeLabel.text=$"CLASS SH: {degree}";var rect=visible?new Rect(-326,-182,652,68):new Rect(-326,-212,652,100);selectionDetails.rectTransform.anchoredPosition=rect.center;selectionDetails.rectTransform.sizeDelta=rect.size;}

        public event Action<int> RateStepRequested;
        public string SelectionDetailsText=>selectionDetails==null?"":selectionDetails.text;
        public void SetSelectionDetails(string text,int cap,bool enabled,bool fixedQuality=false){if(selectionDetails==null)return;selectionDetails.text=text??"Select a source";capLabel.text=fixedQuality?"Fixed prepared quality":$"CLASS cap: {cap} Hz";rateEnabled=enabled;capLabel.color=enabled?theme.text:theme.textSubdued;capMinus.color=capPlus.color=enabled?theme.panel:theme.title;}
        RerunTheme theme;
        string filter="",recordingId="";
        int offset,hoverRow=-1,hoverView=-1;
        bool treeHovered;
        PresentationKey? selected;
        JObject blueprint,recording;
        SceneEntity[] representations=Array.Empty<SceneEntity>();
        public int RecycledRowCount=>labels.Count;
        public int VisibleRowCount=>labels.Count(label=>label.gameObject.activeSelf);
        public int TabContainerCount=>tabs.Count;
        public RerunPanelChrome Chrome=>chrome;
        public PresentationKey? SelectedEntity=>selected;
        public bool IsSelected(uint entityIndex)=>selected.HasValue&&selected.Value.EntityIndex==entityIndex;
        public bool BrowserVisible=>tree!=null&&tree.GetComponent<Canvas>().enabled&&tree.gameObject.activeInHierarchy;
        public Vector3[] BrowserWorldCorners {get {if(tree==null)return Array.Empty<Vector3>();var corners=new Vector3[4];tree.GetWorldCorners(corners);return corners;}}
        public bool Captured {get;private set;}
        public uint[] VisibleViews=>knownViews.Where(v=>!hiddenViews.Contains(v)&&(rectangles.TryGetValue(v,out var rect)&&rect.width>0&&rect.height>0)).ToArray();
        public bool SourceVisible(uint id)=>!hiddenSources.Contains(id);
        public event Action VisibilityChanged;
        public event Action<PresentationKey> FocusRequested,SelectionRequested,CameraRequested;
        public Func<PresentationKey,bool> CameraAvailable;
        public event Action<PresentationKey?> HoverChanged;
        public void SetAnchor(Transform anchor){sceneAnchor=anchor;}
        public void SetSelected(PresentationKey? key){selected=key;Refresh();}
        public static Rect FilterRect=>new Rect(-340,236,680,24);
        public static Rect ViewsRect=>new Rect(-340,208,680,24);
        public Rect SourceRowRect(int row)=>new Rect(-340,RowTop-(row+1)*theme.listItemHeight,680,theme.listItemHeight);
        public void Initialize(RerunTheme colors)
        {
            theme=colors;
            var root=new GameObject("Recorded entity browser",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));root.transform.SetParent(transform,false);
            tree=root.GetComponent<RectTransform>();tree.sizeDelta=new Vector2(Width,Height);root.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;
            chrome=root.AddComponent<RerunPanelChrome>();chrome.Initialize(theme,PanelIcon.Entities,"Recorded entities",new Vector2(Width,Height));
            RerunPanelChrome.Icon(tree,PanelIcon.Filter,new Rect(-332,241,14,14),theme.text);
            filterText=RerunPanelChrome.Label(tree,"",new Rect(-308,236,640,24),theme,theme.bodySize);
            previousViews=RerunPanelChrome.Label(tree,"‹",new Rect(ViewsRect.x,ViewsRect.y,28,24),theme,theme.bodySize);
            nextViews=RerunPanelChrome.Label(tree,"›",new Rect(ViewsRect.xMax-28,ViewsRect.y,28,24),theme,theme.bodySize);
            for(int i=0;i<RowCount;i++){
                var rect=SourceRowRect(i);rowFills.Add(RerunPanelChrome.Surface(tree,"Entity interaction row",rect,Color.clear,theme.radiusChip));
                visibilityIcons.Add(RerunPanelChrome.Icon(tree,PanelIcon.Visible,new Rect(-332,rect.y+5,14,14),theme.text));
                labels.Add(RerunPanelChrome.Label(tree,"",new Rect(-306,rect.y,548,rect.height),theme,theme.bodySize));
                focusLabels.Add(RerunPanelChrome.Label(tree,"Focus",new Rect(252,rect.y,50,rect.height),theme,theme.smallSize));
                focusIcons.Add(RerunPanelChrome.Icon(tree,PanelIcon.Reset,new Rect(306,rect.y+5,14,14),theme.textSubdued));
            }
            RerunPanelChrome.Surface(tree,"Selection details card",new Rect(-340,-244,680,140),theme.title,theme.radiusWell);
            selectionDetails=RerunPanelChrome.Label(tree,"Select a source for delivered / source values",new Rect(-326,-212,652,100),theme,theme.bodySize);
            capLabel=RerunPanelChrome.Label(tree,"CLASS cap",new Rect(-326,-240,500,24),theme,theme.smallSize,true);
            capMinus=RerunPanelChrome.Surface(tree,"Decrease class cap",new Rect(242,-240,42,24),theme.panel,theme.radiusChip);
            capPlus=RerunPanelChrome.Surface(tree,"Increase class cap",new Rect(292,-240,42,24),theme.panel,theme.radiusChip);
            RerunPanelChrome.Icon(tree,PanelIcon.ZoomOut,new Rect(256,-235,14,14),theme.text);
            RerunPanelChrome.Icon(tree,PanelIcon.ZoomIn,new Rect(306,-235,14,14),theme.text);
            splatDensityLabel=RerunPanelChrome.Label(tree,"CLASS density",new Rect(-326,-212,240,24),theme,theme.smallSize);splatDegreeLabel=RerunPanelChrome.Label(tree,"CLASS SH",new Rect(40,-212,170,24),theme,theme.smallSize);
            splatControlNodes.Add(splatDensityLabel.gameObject);splatControlNodes.Add(splatDegreeLabel.gameObject);
            RoundedPanelGraphic SplatControl(string name,Rect rect,string text){var fill=RerunPanelChrome.Surface(tree,name,rect,theme.panel,theme.radiusChip);splatControlNodes.Add(fill.gameObject);var label=RerunPanelChrome.Label(tree,text,rect,theme,theme.smallSize);label.alignment=TextAnchor.MiddleCenter;splatControlNodes.Add(label.gameObject);return fill;}
            splatDensityMinus=SplatControl("Decrease splat density",SplatDensityMinusRect,"−");splatDensityPlus=SplatControl("Increase splat density",SplatDensityPlusRect,"+");splatDegreeMinus=SplatControl("Decrease SH degree",SplatDegreeMinusRect,"−");splatDegreePlus=SplatControl("Increase SH degree",SplatDegreePlusRect,"+");SetSplatControls(1000000,0,false);
            detail=RerunPanelChrome.Label(tree,"",new Rect(-332,-260,664,20),theme,theme.smallSize);detail.color=theme.textSubdued;
            RerunPanelChrome.Icon(tree,PanelIcon.Chevron,new Rect(-328,-282,14,14),theme.text);
            RerunPanelChrome.Label(tree,"Previous",new Rect(-304,-288,160,24),theme,theme.smallSize);
            RerunPanelChrome.Icon(tree,PanelIcon.Chevron,new Rect(314,-282,14,14),theme.text).rectTransform.localRotation=Quaternion.Euler(0,0,180);
            RerunPanelChrome.Label(tree,"Next",new Rect(250,-288,60,24),theme,theme.smallSize);
        }
        Button MakeButton(Transform parent,Rect rect,uint id,string name,PanelIcon icon)
        {
            return new Button {Id=id,Rect=rect,Fill=RerunPanelChrome.Surface(parent,"View tab",rect,theme.title,theme.radiusChip),
                Icon=RerunPanelChrome.Icon(parent,icon,new Rect(rect.x+6,rect.center.y-7,14,14),theme.text),
                Label=RerunPanelChrome.Label(parent,name,new Rect(rect.x+25,rect.y,Mathf.Max(0,rect.width-30),rect.height),theme,theme.eyebrowSize)};
        }
        static string ShortName(string name){var end=name.LastIndexOf('/');return end>=0?name.Substring(end+1):name;}
        public void Apply(JObject layout,JObject catalog,IEnumerable<SceneEntity> values)
        {
            if(tree==null)return;var candidate=layout==null?null:BlueprintLayout.Read(layout);blueprint=layout;parsedLayout=candidate;recording=catalog;representations=values.ToArray();
            var incoming=(string)catalog?["store_id"]??"";
            if(incoming!=recordingId){recordingId=incoming;hiddenSources.Clear();hiddenViews.Clear();activeTabs.Clear();visibilityOverrides.Clear();offset=0;}
            var previous=new HashSet<uint>(VisibleViews);hasTreeView=false;budgetNotice=(string)layout?["budget_notice"]??"";knownViews.Clear();viewNames.Clear();rectangles.Clear();
            foreach(var tab in tabs.Values)tab.Area=new Rect();
            if(layout?["views"] is JArray views)foreach(var view in views.OfType<JObject>())if(view["view_id"]!=null){var id=(uint)view["view_id"];knownViews.Add(id);viewNames[id]=(string)view["name"]??(string)view["class"]??id.ToString();if((string)view["class"]=="EntityTree"){treeView=id;hasTreeView=true;}}
            var containers=(layout?["containers"] as JArray)?.OfType<JObject>().ToDictionary(c=>(uint)c["container_id"],c=>c)??new Dictionary<uint,JObject>();
            foreach(var id in activeTabs.Keys.Where(id=>parsedLayout==null||!parsedLayout.Containers.ContainsKey(id)||parsedLayout.Containers[id].Kind!="Tabs"||activeTabs[id]>=parsedLayout.Containers[id].Children.Length).ToArray())activeTabs.Remove(id);
            foreach(var id in visibilityOverrides.Keys.Where(id=>!knownViews.Contains(id)||parsedLayout?.Recorded==false&&parsedLayout.Views.TryGetValue(id,out var definition)&&definition.Visible==visibilityOverrides[id]).ToArray())visibilityOverrides.Remove(id);
            if(parsedLayout!=null)foreach(var pair in parsedLayout.Resolve(activeTabs,visibilityOverrides,(id,area)=>{if(containers.TryGetValue(id,out var container)&&(string)container["kind"]=="Tabs")LayoutContainer(id,new Rect((float)area.X,(float)area.Y,(float)area.Width,(float)area.Height),containers,new HashSet<uint>());}))rectangles[pair.Key]=new Rect((float)pair.Value.X,(float)pair.Value.Y,(float)pair.Value.Width,(float)pair.Value.Height);
            foreach(var id in tabs.Keys.Where(id=>!containers.TryGetValue(id,out var container)||(string)container["kind"]!="Tabs").ToArray()){Destroy(tabs[id].Root);tabs.Remove(id);activeTabs.Remove(id);}
            var groups=representations.GroupBy(e=>e.entity_idx).ToDictionary(g=>g.Key,g=>g.ToArray());source.Clear();
            if(catalog?["entities"] is JArray entities)foreach(var entity in entities.OfType<JObject>()){
                var id=(uint?)entity["entity_idx"]??0;groups.TryGetValue(id,out var matches);var rep=matches?.FirstOrDefault()??representations.FirstOrDefault(e=>e.kind=="geo"&&(e.Parameters["member_ids"]as JArray)?.Any(member=>StrictJson.Unsigned64(member)==id)==true);
                source.Add(new Row {Id=id,Path=(string)entity["path"]??"/",Source=(string)entity["source"]??"recording",Unsupported=matches!=null&&matches.Any(v=>v.kind=="unsupported"),Reason=matches==null?"":string.Join("; ",matches.Select(v=>(string)v.Parameters["reason"]).Where(v=>!string.IsNullOrEmpty(v)).Distinct()),Key=new PresentationKey(rep?.view_id??0,id)});
            } else foreach(var entity in groups.Values.Select(group=>group.First()))source.Add(new Row {Id=entity.entity_idx,Path=(string)entity.Parameters["entity_path"]??entity.entity_idx.ToString(),Source="recording",Reason=(string)entity.Parameters["reason"]??"",Unsupported=entity.kind=="unsupported",Key=entity.Key});
            source.Sort((a,b)=>StringComparer.Ordinal.Compare(a.Path,b.Path));RebuildViews();Refilter();
            if(!previous.SetEquals(VisibleViews))VisibilityChanged?.Invoke();
        }
        public void SetViewPage(int offset){viewOffset=Mathf.Clamp(offset,0,Math.Max(0,knownViews.Count-ViewPageSize));RebuildViews();Refresh();}
        void RebuildViews()
        {
            viewOffset=Mathf.Clamp(viewOffset,0,Math.Max(0,knownViews.Count-ViewPageSize));int count=Math.Min(ViewPageSize,knownViews.Count-viewOffset);
            while(viewButtons.Count<ViewPageSize)viewButtons.Add(MakeButton(tree,new Rect(),0,"",PanelIcon.Visible));
            for(int i=0;i<viewButtons.Count;i++){
                var button=viewButtons[i];bool used=i<count;button.Fill.gameObject.SetActive(used);button.Icon.gameObject.SetActive(used);button.Label.gameObject.SetActive(used);if(!used)continue;
                button.Id=knownViews[viewOffset+i];float width=(ViewsRect.width-56)/Math.Max(1,count);button.Rect=new Rect(ViewsRect.x+28+i*width,ViewsRect.y,width-2,ViewsRect.height);
                button.Fill.rectTransform.anchoredPosition=button.Rect.center;button.Fill.rectTransform.sizeDelta=button.Rect.size;
                button.Icon.rectTransform.anchoredPosition=new Vector2(button.Rect.x+13,button.Rect.center.y);
                button.Label.rectTransform.anchoredPosition=new Vector2(button.Rect.x+25+(button.Rect.width-30)/2,button.Rect.center.y);button.Label.rectTransform.sizeDelta=new Vector2(Math.Max(0,button.Rect.width-30),button.Rect.height);button.Label.text=ShortName(viewNames[button.Id]);
            }
            if(previousViews!=null)previousViews.color=viewOffset>0?theme.text:theme.textSubdued;if(nextViews!=null)nextViews.color=viewOffset+count<knownViews.Count?theme.text:theme.textSubdued;
        }
        void LayoutContainer(uint id,Rect area,Dictionary<uint,JObject> containers,HashSet<uint> ancestors)
        {
            if(!ancestors.Add(id)||!containers.TryGetValue(id,out var container))return;
            var children=(container["children"] as JArray)?.OfType<JObject>().ToArray()??Array.Empty<JObject>();
            var kind=(string)container["kind"]??"Horizontal";
            var active=activeTabs.TryGetValue(id,out var stored)?stored:(int?)container["active_tab"]??0;active=Mathf.Clamp(active,0,Math.Max(0,children.Length-1));
            if(kind=="Tabs"){
                if(!tabs.TryGetValue(id,out var strip)){var go=new GameObject("Rerun tab container",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));go.transform.SetParent(transform,false);go.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;strip=new Tabs {Id=id,Root=go,Canvas=go.GetComponent<Canvas>(),Group=go.GetComponent<CanvasGroup>()};go.GetComponent<RectTransform>().sizeDelta=new Vector2(Width,theme.titleBarHeight);tabs.Add(id,strip);}
                strip.Area=area;strip.Names=children.Select(child=>child["view_id"]!=null&&viewNames.TryGetValue((uint)child["view_id"],out var name)?ShortName(name):"Group").ToArray();
                while(strip.Buttons.Count<children.Length)strip.Buttons.Add(MakeButton(strip.Root.transform,new Rect(),0,"",PanelIcon.Tabs));
                for(int i=0;i<strip.Buttons.Count;i++){var button=strip.Buttons[i];var used=i<children.Length;button.Fill.gameObject.SetActive(used);button.Icon.gameObject.SetActive(used);button.Label.gameObject.SetActive(used);if(!used)continue;button.Rect=new Rect(-Width/2+i*Width/children.Length,-theme.titleBarHeight/2,Width/children.Length-2,theme.titleBarHeight);button.Fill.rectTransform.anchoredPosition=button.Rect.center;button.Fill.rectTransform.sizeDelta=button.Rect.size;button.Icon.rectTransform.anchoredPosition=new Vector2(button.Rect.x+13,0);button.Label.rectTransform.anchoredPosition=new Vector2(button.Rect.x+25+(button.Rect.width-30)/2,0);button.Label.rectTransform.sizeDelta=new Vector2(button.Rect.width-30,theme.titleBarHeight);button.Label.text=strip.Names[i];button.Fill.color=i==active?theme.selection:theme.title;}
            }
        }
        public int ActiveTab(uint containerId)=>activeTabs.TryGetValue(containerId,out var value)?value:parsedLayout!=null&&parsedLayout.Containers.TryGetValue(containerId,out var container)?container.ActiveTab:-1;
        public void SetActiveTab(uint containerId,int index)
        {
            if(!tabs.TryGetValue(containerId,out var tab)||index<0||index>=tab.Names.Length)throw new ArgumentOutOfRangeException(nameof(index));
            if(ActiveTab(containerId)==index)return;var candidate=new Dictionary<uint,int>(activeTabs){[containerId]=index};parsedLayout?.Resolve(candidate,visibilityOverrides);activeTabs[containerId]=index;Apply(blueprint,recording,representations);
        }
        void LateUpdate()
        {
            if(tree==null||sceneAnchor==null)return;var workspace=sceneAnchor.GetComponent<MotionSystem>();if(workspace==null)return;
            if(hasTreeView&&TryGetViewRect(treeView,out var rect)){
                PanelMotion.SetPersistenceKey(tree,"entities");
                PanelMotion.ResolveSlot(workspace,new Vector3((rect.center.x-.5f)*1.6f,.35f+(.5f-rect.center.y)*.9f,0),out var position,out var rotation);
                var animated=PanelMotion.Apply(tree,workspace,position,rotation,Mathf.Max(0,Mathf.Min(rect.width*1.6f/Width,rect.height*.9f/Height)*.94f),!hiddenViews.Contains(treeView)&&rect.width>0&&rect.height>0,knownViews.IndexOf(treeView));
                tree.GetComponent<Canvas>().enabled=animated.Visibility!=WorkspaceVisibility.Hidden;tree.GetComponent<CanvasGroup>().alpha=animated.Opacity;
            } else if(parsedLayout?.Recorded==true&&!hasTreeView){
                PanelMotion.SetPersistenceKey(tree,"entities");PanelMotion.ResolveSlot(workspace,new Vector3(-1.05f,.25f,0),out var position,out var rotation);var animated=PanelMotion.Apply(tree,workspace,position,rotation,.00055f*theme.xrScale,workspace.requested,0);tree.GetComponent<Canvas>().enabled=animated.Visibility!=WorkspaceVisibility.Hidden;tree.GetComponent<CanvasGroup>().alpha=animated.Opacity;
            } else {tree.GetComponent<Canvas>().enabled=false;var hidden=tree.GetComponent<MotionSystem>();if(hidden!=null)hidden.requested=false;}
            foreach(var tab in tabs.Values){var area=tab.Area;PanelMotion.ResolveSlot(workspace,new Vector3((area.center.x-.5f)*1.6f,.35f+(.5f-area.y)*.9f-.018f,0),out var position,out var rotation);var animated=PanelMotion.Apply(tab.Root.transform,workspace,position,rotation,Mathf.Max(0,area.width*1.6f/Width*.94f),area.width>0&&area.height>0,0);tab.Canvas.enabled=animated.Visibility!=WorkspaceVisibility.Hidden;tab.Group.alpha=animated.Opacity;}
        }
        public bool TryGetViewRect(uint id,out Rect rect)=>rectangles.TryGetValue(id,out rect);
        public int HiddenViewCount=>hiddenViews.Count;
        public void RestoreViews(){hiddenViews.Clear();visibilityOverrides.Clear();Apply(blueprint,recording,representations);VisibilityChanged?.Invoke();}
        public void SetViewVisible(uint id,bool visible){if(!knownViews.Contains(id))throw new ArgumentOutOfRangeException(nameof(id));if(parsedLayout!=null){var candidate=new Dictionary<uint,bool>(visibilityOverrides){[id]=visible};try{parsedLayout.Resolve(activeTabs,candidate);}catch(System.IO.InvalidDataException error){budgetNotice=error.Message;Refresh();return;}}visibilityOverrides[id]=visible;if(visible)hiddenViews.Remove(id);else hiddenViews.Add(id);Apply(blueprint,recording,representations);VisibilityChanged?.Invoke();}
        public void SetSourceVisible(uint id,bool visible){if(visible?hiddenSources.Remove(id):hiddenSources.Add(id)){Refresh();VisibilityChanged?.Invoke();}}
        public void SetFilter(string value){filter=value??"";offset=0;Refilter();}
        void Refilter(){filtered.Clear();filtered.AddRange(source.Where(row=>filter.Length==0||(filter=="unsupported"?row.Unsupported||!string.IsNullOrEmpty(row.Reason):row.Path.IndexOf(filter,StringComparison.OrdinalIgnoreCase)>=0||row.Reason.IndexOf(filter,StringComparison.OrdinalIgnoreCase)>=0)));offset=Math.Min(offset,Math.Max(0,filtered.Count-PageRows));Refresh();}
        void Refresh()
        {
            if(chrome==null)return;chrome.Metadata.text=$"{filtered.Count}/{source.Count}";filterText.text="Filter: "+(filter.Length==0?"All":filter)+"   · click to change";
            chrome.SetState(treeHovered,selected.HasValue&&source.Any(row=>row.Id==selected.Value.EntityIndex));
            for(int i=0;i<labels.Count;i++){
                var at=offset+i;var used=i<PageRows&&at<filtered.Count;labels[i].gameObject.SetActive(used);focusLabels[i].gameObject.SetActive(used);focusIcons[i].gameObject.SetActive(used);visibilityIcons[i].gameObject.SetActive(used);rowFills[i].gameObject.SetActive(used);if(!used)continue;var row=filtered[at];
                focusLabels[i].text=CameraAvailable?.Invoke(row.Key)==true?"Camera":"Focus";
                labels[i].text=row.Path+"  · "+row.Source;labels[i].color=row.Unsupported||!string.IsNullOrEmpty(row.Reason)?theme.warning:theme.text;
                visibilityIcons[i].sprite=theme.Icon(SourceVisible(row.Id)?PanelIcon.Visible:PanelIcon.Hidden);visibilityIcons[i].color=SourceVisible(row.Id)?theme.text:theme.textSubdued;
                rowFills[i].color=selected.HasValue&&selected.Value.EntityIndex==row.Id?theme.selection:i==hoverRow?theme.hover:Color.clear;
            }
            foreach(var button in viewButtons)if(button.Fill.gameObject.activeSelf){button.Icon.sprite=theme.Icon(rectangles.ContainsKey(button.Id)?PanelIcon.Visible:PanelIcon.Hidden);button.Fill.color=hoverView==knownViews.IndexOf(button.Id)?theme.hover:theme.title;}
            detail.text=hoverRow>=0&&offset+hoverRow<filtered.Count?filtered[offset+hoverRow].Reason:budgetNotice;
        }
        bool Hit(Transform surface,Rect bounds,bool visible,Ray ray,out float distance){distance=0;return visible&&new Plane(surface.forward,surface.position).Raycast(ray,out distance)&&distance>=0&&distance<=5&&bounds.Contains((Vector2)surface.InverseTransformPoint(ray.GetPoint(distance)));}
        bool TreeHit(Ray ray,out float distance)=>Hit(tree,new Rect(-Width/2,-Height/2,Width,Height),BrowserVisible&&tree.GetComponent<CanvasGroup>().alpha>.8f,ray,out distance);
        public bool RaycastDistance(Ray ray,out float distance){distance=float.PositiveInfinity;if(tree!=null&&TreeHit(ray,out var hit))distance=hit;foreach(var tab in tabs.Values)if(Hit(tab.Root.transform,new Rect(-Width/2,-theme.titleBarHeight/2,Width,theme.titleBarHeight),tab.Canvas.enabled&&tab.Group.alpha>.8f,ray,out hit)&&hit<distance)distance=hit;return !float.IsPositiveInfinity(distance);}
        public bool TryNearSurface(Vector3 tip,out Ray ray,out float distance)
        {
            var nearest=float.PositiveInfinity;Ray result=default;
            void Consider(Transform surface,Rect bounds,bool visible){if(!visible)return;var delta=Mathf.Abs(Vector3.Dot(tip-surface.position,surface.forward));if(delta>.012f||delta>=nearest||!bounds.Contains((Vector2)surface.InverseTransformPoint(tip)))return;nearest=delta;result=new Ray(tip-surface.forward*.1f,surface.forward);}
            if(tree!=null)Consider(tree,new Rect(-Width/2,-Height/2,Width,Height),BrowserVisible&&tree.GetComponent<CanvasGroup>().alpha>.8f);
            foreach(var tab in tabs.Values)Consider(tab.Root.transform,new Rect(-Width/2,-theme.titleBarHeight/2,Width,theme.titleBarHeight),tab.Canvas.enabled&&tab.Group.alpha>.8f);
            ray=result;distance=nearest;return !float.IsPositiveInfinity(nearest);
        }
        public bool NearSurface(Vector3 point){if(tree!=null&&Mathf.Abs(Vector3.Dot(point-tree.position,tree.forward))<.012f&&TreeHit(new Ray(point-tree.forward*.02f,tree.forward),out _))return true;return tabs.Values.Any(tab=>Mathf.Abs(Vector3.Dot(point-tab.Root.transform.position,tab.Root.transform.forward))<.012f&&Hit(tab.Root.transform,new Rect(-Width/2,-theme.titleBarHeight/2,Width,theme.titleBarHeight),tab.Canvas.enabled&&tab.Group.alpha>.8f,new Ray(point-tab.Root.transform.forward*.02f,tab.Root.transform.forward),out _));}
        public void Pointer(Ray ray,bool pressed,bool held)
        {
            var prior=hoverRow;hoverRow=hoverView=-1;treeHovered=false;
            if(!RaycastDistance(ray,out var nearest)){if(prior>=0)HoverChanged?.Invoke(null);Refresh();if(!held)Captured=false;return;}
            foreach(var tab in tabs.Values)if(tab.Names.Length>0&&Hit(tab.Root.transform,new Rect(-Width/2,-theme.titleBarHeight/2,Width,theme.titleBarHeight),tab.Canvas.enabled&&tab.Group.alpha>.8f,ray,out var distance)&&Mathf.Abs(distance-nearest)<.0001f){var local=(Vector2)tab.Root.transform.InverseTransformPoint(ray.GetPoint(distance));var index=Mathf.Clamp(Mathf.FloorToInt((local.x+Width/2)/Width*tab.Names.Length),0,tab.Names.Length-1);for(int i=0;i<tab.Buttons.Count;i++)tab.Buttons[i].Fill.color=i==ActiveTab(tab.Id)?theme.selection:i==index?theme.hover:theme.title;if(held&&pressed){Captured=true;SetActiveTab(tab.Id,index);}else if(!held)Captured=false;return;}
            if(!TreeHit(ray,out var treeDistance))return;treeHovered=true;var p=(Vector2)tree.InverseTransformPoint(ray.GetPoint(treeDistance));
            if(ViewsRect.Contains(p)&&p.x>=ViewsRect.x+28&&p.x<ViewsRect.xMax-28){int count=Math.Min(ViewPageSize,knownViews.Count-viewOffset);hoverView=viewOffset+Mathf.FloorToInt((p.x-ViewsRect.x-28)/(ViewsRect.width-56)*count);}
            if(p.y<RowTop&&p.y>=RowTop-PageRows*theme.listItemHeight)hoverRow=Mathf.FloorToInt((RowTop-p.y)/theme.listItemHeight);
            if(rateEnabled){capMinus.color=new Rect(242,-240,42,24).Contains(p)?theme.hover:theme.panel;capPlus.color=new Rect(292,-240,42,24).Contains(p)?theme.hover:theme.panel;}
            if(splatControls){splatDensityMinus.color=SplatDensityMinusRect.Contains(p)?theme.hover:theme.panel;splatDensityPlus.color=SplatDensityPlusRect.Contains(p)?theme.hover:theme.panel;splatDegreeMinus.color=SplatDegreeMinusRect.Contains(p)?theme.hover:theme.panel;splatDegreePlus.color=SplatDegreePlusRect.Contains(p)?theme.hover:theme.panel;}
            if(hoverRow!=prior)HoverChanged?.Invoke(hoverRow>=0&&offset+hoverRow<filtered.Count?filtered[offset+hoverRow].Key:(PresentationKey?)null);Refresh();
            if(!held){Captured=false;return;}if(!pressed)return;Captured=true;
            if(splatControls){if(SplatDensityMinusRect.Contains(p)){SplatDensityStepRequested?.Invoke(-1);return;}if(SplatDensityPlusRect.Contains(p)){SplatDensityStepRequested?.Invoke(1);return;}if(SplatDegreeMinusRect.Contains(p)){SplatDegreeStepRequested?.Invoke(-1);return;}if(SplatDegreePlusRect.Contains(p)){SplatDegreeStepRequested?.Invoke(1);return;}}
            if(rateEnabled&&new Rect(242,-240,42,24).Contains(p)){RateStepRequested?.Invoke(-1);return;}
            if(rateEnabled&&new Rect(292,-240,42,24).Contains(p)){RateStepRequested?.Invoke(1);return;}
            if(FilterRect.Contains(p)){SetFilter(filters[(Array.IndexOf(filters,filter)+1)%filters.Length]);return;}
            if(ViewsRect.Contains(p)&&p.x<ViewsRect.x+28){SetViewPage(viewOffset-ViewPageSize);return;}if(ViewsRect.Contains(p)&&p.x>=ViewsRect.xMax-28){SetViewPage(viewOffset+ViewPageSize);return;}
            if(hoverView>=0&&hoverView<knownViews.Count){var id=knownViews[hoverView];SetViewVisible(id,!rectangles.ContainsKey(id));return;}
            if(p.y<-264){offset=Mathf.Clamp(offset+(p.x<0?-PageRows:PageRows),0,Math.Max(0,filtered.Count-PageRows));Refresh();return;}
            if(hoverRow<0||offset+hoverRow>=filtered.Count)return;var row=filtered[offset+hoverRow];
            if(p.x<-310)SetSourceVisible(row.Id,!SourceVisible(row.Id));else if(p.x>248){if(CameraAvailable?.Invoke(row.Key)==true)CameraRequested?.Invoke(row.Key);else FocusRequested?.Invoke(row.Key);}else SelectionRequested?.Invoke(row.Key);
        }
        public void Release(){Captured=false;hoverRow=hoverView=-1;treeHovered=false;Refresh();HoverChanged?.Invoke(null);}
        void OnDisable(){Release();}
    }
}
