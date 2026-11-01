using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.UI;

namespace RerunXR.Presentation
{
    /// <summary>Source-derived layout, interactive tab containers and five large recycled source rows.</summary>
    public sealed partial class ReplayWorkspacePanels : MonoBehaviour
    {
        const int RowCount=9;int PageRows=>splatControls?7:rateEnabled?8:9;
        const float Width=800,Height=1040,RowTop=340;
        public const float SourceRowHeight=60;
        public static readonly Vector2 BrowserSize=new Vector2(Width,Height);
        public static readonly Rect BrowserRect=new Rect(-Width/2,-Height/2,Width,Height);
        sealed class Row {public string Path,Source,Reason;public uint Id;public bool Unsupported,Spatial;public PresentationKey Key;}
        sealed class Button {public RoundedPanelGraphic Fill;public Image Icon;public Text Label;public uint Id;public Rect Rect;}
        sealed class Tabs {public uint Id;public uint? ActiveView;public Rect Bounds=new Rect(-400,-48,800,96);public Rect Area;public GameObject Root;public Canvas Canvas;public CanvasGroup Group;public readonly List<Button> Buttons=new List<Button>();public string[] Names;}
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
        readonly List<RoundedPanelGraphic> eyeFills=new List<RoundedPanelGraphic>();
        RoundedPanelGraphic selectedCamera;
        static readonly Rect SelectedCameraRect=new Rect(228,-380,136,72);
        readonly List<Image> visibilityIcons=new List<Image>(),focusIcons=new List<Image>();
        readonly List<Text> focusLabels=new List<Text>();
        readonly List<RoundedPanelGraphic> rowFills=new List<RoundedPanelGraphic>();
        readonly List<Button> viewButtons=new List<Button>();
        readonly string[] filters={"3D","","/plots","/tf","unsupported"};
        RectTransform tree;
        Transform sceneAnchor;
        uint treeView;bool hasTreeView;int viewOffset;string budgetNotice="";
        const int ViewPageSize=4;Text previousViews,nextViews;
        RoundedPanelGraphic previousViewFill,nextViewFill,previousPageFill,nextPageFill,filterFill;Text previousPageLabel,nextPageLabel;Vector2 hoverPoint=new Vector2(float.PositiveInfinity,float.PositiveInfinity);
        public int ViewControlPoolCount=>viewButtons.Count;public int ViewPageOffset=>viewOffset;
        RerunPanelChrome chrome;
        Text filterText,detail,selectionDetails,capLabel;
        RoundedPanelGraphic capMinus,capPlus;
        bool rateEnabled,splatControls;
        Text splatDensityLabel,splatDegreeLabel;readonly List<GameObject> splatControlNodes=new List<GameObject>();
        RoundedPanelGraphic splatDensityMinus,splatDensityPlus,splatDegreeMinus,splatDegreePlus;
        public event Action<int> SplatDensityStepRequested,SplatDegreeStepRequested;
        public static readonly Rect SplatDensityMinusRect=new Rect(-210,-240,60,60),SplatDensityPlusRect=new Rect(-142,-240,60,60),SplatDegreeMinusRect=new Rect(148,-240,60,60),SplatDegreePlusRect=new Rect(216,-240,60,60);
        public static readonly Rect CapMinusRect=new Rect(244,-308,60,60),CapPlusRect=new Rect(312,-308,60,60);
        public static readonly Rect PreviousPageRect=new Rect(-376,-492,368,60),NextPageRect=new Rect(8,-492,368,60);
        public static Rect PreviousViewsRect=>new Rect(ViewsRect.x,ViewsRect.y,110,60);
        public static Rect NextViewsRect=>new Rect(ViewsRect.xMax-110,ViewsRect.y,110,60);
        public Rect SourceResetRect(int row){var rect=SourceRowRect(row);return new Rect(336,rect.y,40,rect.height);}
        public bool SplatControlsVisible=>splatControls;
        readonly List<CameraActionGraphic> cameraFocusIcons=new List<CameraActionGraphic>();
        public void SetSplatControls(int count,int degree,bool visible){if(selectionDetails==null)return;bool changed=splatControls!=visible;splatControls=visible;foreach(var node in splatControlNodes)node.SetActive(visible);splatDensityLabel.text=$"Density: {count/1000f:0.#}k";splatDegreeLabel.text=$"SH degree: {degree}";var rect=new Rect(-364,-380,728,72);selectionDetails.rectTransform.anchoredPosition=rect.center;selectionDetails.rectTransform.sizeDelta=rect.size;if(changed)Refresh();}

        public event Action<int> RateStepRequested;
        public string SelectionDetailsText=>selectionDetails==null?"":selectionDetails.text;
        public void SetSelectionDetails(string text,int cap,bool enabled,bool fixedQuality=false){if(selectionDetails==null)return;selectionDetails.text=text??"Select a source";bool changed=rateEnabled!=enabled;capLabel.text=fixedQuality?"Fixed prepared quality":$"CLASS cap: {cap} Hz";rateEnabled=enabled;capLabel.gameObject.SetActive(enabled);capMinus.gameObject.SetActive(enabled);capPlus.gameObject.SetActive(enabled);capLabel.color=enabled?theme.text:theme.textSubdued;capMinus.color=capPlus.color=enabled?theme.panel:theme.title;if(changed)Refresh();}
        RerunTheme theme;
        string filter="3D",recordingId="";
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
        public static Rect FilterRect=>new Rect(-376,408,752,60);
        public static Rect ViewsRect=>new Rect(-376,340,752,60);
        public Rect SourceRowRect(int row)=>new Rect(-376,RowTop-(row+1)*68,752,SourceRowHeight);
        public Rect SourceVisibilityRect(int row){var rect=SourceRowRect(row);return new Rect(rect.x,rect.y,64,rect.height);}
        public Rect SourceFocusRect(int row){var rect=SourceRowRect(row);return new Rect(228,rect.y,96,rect.height);}
        public void Initialize(RerunTheme colors)
        {
            theme=colors;
            var root=new GameObject("Recorded entity browser",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));root.transform.SetParent(transform,false);
            tree=root.GetComponent<RectTransform>();tree.sizeDelta=new Vector2(Width,Height);root.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;
            chrome=root.AddComponent<RerunPanelChrome>();chrome.Initialize(theme,PanelIcon.Entities,"Recorded entities",new Vector2(Width,Height));
            filterFill=RerunPanelChrome.Surface(tree,"Entity filter",FilterRect,theme.title,theme.radiusChip);
            RerunPanelChrome.Icon(tree,PanelIcon.Filter,new Rect(-368,330,28,28),theme.text);
            filterText=RerunPanelChrome.Label(tree,"",new Rect(-324,314,692,60),theme,18);
            previousViewFill=RerunPanelChrome.Surface(tree,"Previous view page",PreviousViewsRect,theme.title,theme.radiusChip);
            nextViewFill=RerunPanelChrome.Surface(tree,"Next view page",NextViewsRect,theme.title,theme.radiusChip);
            previousViews=RerunPanelChrome.Label(tree,"Previous",PreviousViewsRect,theme,16);previousViews.alignment=TextAnchor.MiddleCenter;
            nextViews=RerunPanelChrome.Label(tree,"Next",NextViewsRect,theme,16);nextViews.alignment=TextAnchor.MiddleCenter;
            for(int i=0;i<RowCount;i++){
                var rect=SourceRowRect(i);rowFills.Add(RerunPanelChrome.Surface(tree,"Entity interaction row",rect,Color.clear,theme.radiusChip));
                eyeFills.Add(RerunPanelChrome.Surface(tree,"Visibility hover",SourceVisibilityRect(i),Color.clear,theme.radiusChip));
                visibilityIcons.Add(RerunPanelChrome.Icon(tree,PanelIcon.Visible,new Rect(rect.x+18,rect.center.y-14,28,28),theme.text));
                labels.Add(RerunPanelChrome.Label(tree,"",new Rect(rect.x+76,rect.y,rect.width-88,rect.height),theme,18));labels[i].horizontalOverflow=HorizontalWrapMode.Wrap;labels[i].verticalOverflow=VerticalWrapMode.Truncate;labels[i].supportRichText=false;
                focusLabels.Add(RerunPanelChrome.Label(tree,"Focus",new Rect(228,rect.y,96,rect.height),theme,16));
                var cameraObject=new GameObject("Camera action",typeof(RectTransform),typeof(CanvasRenderer),typeof(CameraActionGraphic));cameraObject.transform.SetParent(tree,false);var cameraGlyph=cameraObject.GetComponent<CameraActionGraphic>();cameraGlyph.color=theme.text;cameraGlyph.raycastTarget=false;cameraGlyph.rectTransform.anchoredPosition=new Vector2(276,rect.center.y);cameraGlyph.rectTransform.sizeDelta=new Vector2(30,30);cameraGlyph.gameObject.SetActive(false);cameraFocusIcons.Add(cameraGlyph);
                focusIcons.Add(RerunPanelChrome.Icon(tree,PanelIcon.Reset,new Rect(342,rect.center.y-14,28,28),theme.textSubdued));
            }
            RerunPanelChrome.Surface(tree,"Selection details card",new Rect(-376,-380,752,72),theme.title,theme.radiusWell);
            selectedCamera=ControlHover.Bind(RerunPanelChrome.Surface(tree,"Look through camera",SelectedCameraRect,theme.title,theme.radiusChip),theme);
            var cameraLabel=RerunPanelChrome.Label(selectedCamera.transform,"Camera",new Rect(-64,-30,128,60),theme,18);cameraLabel.alignment=TextAnchor.MiddleCenter;
            selectionDetails=RerunPanelChrome.Label(tree,"Select a source for delivered / source values",new Rect(-364,-380,728,72),theme,18);
            capLabel=RerunPanelChrome.Label(tree,"CLASS cap",new Rect(-364,-308,560,56),theme,16,true);
            capMinus=RerunPanelChrome.Surface(tree,"Decrease class cap",CapMinusRect,theme.panel,theme.radiusChip);
            capPlus=RerunPanelChrome.Surface(tree,"Increase class cap",CapPlusRect,theme.panel,theme.radiusChip);
            RerunPanelChrome.Icon(tree,PanelIcon.ZoomOut,new Rect(CapMinusRect.center.x-14,CapMinusRect.center.y-14,28,28),theme.text);
            RerunPanelChrome.Icon(tree,PanelIcon.ZoomIn,new Rect(CapPlusRect.center.x-14,CapPlusRect.center.y-14,28,28),theme.text);
            splatDensityLabel=RerunPanelChrome.Label(tree,"CLASS density",new Rect(-376,-240,154,56),theme,16);splatDegreeLabel=RerunPanelChrome.Label(tree,"CLASS SH",new Rect(0,-240,136,56),theme,16);
            splatControlNodes.Add(splatDensityLabel.gameObject);splatControlNodes.Add(splatDegreeLabel.gameObject);
            RoundedPanelGraphic SplatControl(string name,Rect rect,string text){var fill=RerunPanelChrome.Surface(tree,name,rect,theme.panel,theme.radiusChip);splatControlNodes.Add(fill.gameObject);var label=RerunPanelChrome.Label(tree,text,rect,theme,24);label.alignment=TextAnchor.MiddleCenter;splatControlNodes.Add(label.gameObject);return fill;}
            splatDensityMinus=SplatControl("Decrease splat density",SplatDensityMinusRect,"−");splatDensityPlus=SplatControl("Increase splat density",SplatDensityPlusRect,"+");splatDegreeMinus=SplatControl("Decrease SH degree",SplatDegreeMinusRect,"−");splatDegreePlus=SplatControl("Increase SH degree",SplatDegreePlusRect,"+");SetSplatControls(1000000,0,false);SetSelectionDetails("Select a source",0,false);
            detail=RerunPanelChrome.Label(tree,"",new Rect(-364,-420,728,28),theme,14);detail.color=theme.textSubdued;
            previousPageFill=RerunPanelChrome.Surface(tree,"Previous entity page",PreviousPageRect,theme.title,theme.radiusChip);
            previousPageLabel=RerunPanelChrome.Label(tree,"Previous",PreviousPageRect,theme,18);previousPageLabel.alignment=TextAnchor.MiddleCenter;
            nextPageFill=RerunPanelChrome.Surface(tree,"Next entity page",NextPageRect,theme.title,theme.radiusChip);
            nextPageLabel=RerunPanelChrome.Label(tree,"Next",new Rect(24,-410,300,60),theme,18);nextPageLabel.alignment=TextAnchor.MiddleRight;
        }
        Button MakeButton(Transform parent,Rect rect,uint id,string name,PanelIcon icon)
        {
            return new Button {Id=id,Rect=rect,Fill=RerunPanelChrome.Surface(parent,"View tab",rect,theme.title,theme.radiusChip),
                Icon=RerunPanelChrome.Icon(parent,icon,new Rect(rect.x+12,rect.center.y-14,28,28),theme.text),
                Label=RerunPanelChrome.Label(parent,name,new Rect(rect.x+48,rect.y,Mathf.Max(0,rect.width-56),rect.height),theme,16)};
        }
        static string ShortName(string name){var end=name.LastIndexOf('/');return end>=0?name.Substring(end+1):name;}
        public void Apply(JObject layout,JObject catalog,IEnumerable<SceneEntity> values)
        {
            if(tree==null)return;var candidate=layout==null?null:BlueprintLayout.Read(layout);blueprint=layout;parsedLayout=candidate;recording=catalog;representations=values.ToArray();
            var incoming=(string)catalog?["store_id"]??"";
            if(incoming!=recordingId){recordingId=incoming;hiddenSources.Clear();hiddenViews.Clear();activeTabs.Clear();visibilityOverrides.Clear();offset=0;filter="3D";}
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
            foreach(var row in source)row.Spatial=representations.Any(e=>e.entity_idx==row.Id&&(e.kind=="points"||e.kind=="mesh"||e.kind=="lines"||e.kind=="boxes"||e.kind=="arrows"||e.kind=="volume"||e.kind=="depth"||e.kind=="transform"||e.kind=="urdf"||e.kind=="skeleton"||e.kind=="instances"||e.kind=="labels"||e.kind=="voxel_grid"||e.kind=="grid_map"||e.kind=="splats"));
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
                button.Id=knownViews[viewOffset+i];float width=(ViewsRect.width-236)/Math.Max(1,count);button.Rect=new Rect(ViewsRect.x+118+i*width,ViewsRect.y,width-8,ViewsRect.height);
                button.Fill.rectTransform.anchoredPosition=button.Rect.center;button.Fill.rectTransform.sizeDelta=button.Rect.size;
                button.Icon.rectTransform.anchoredPosition=new Vector2(button.Rect.x+26,button.Rect.center.y);
                button.Label.rectTransform.anchoredPosition=new Vector2(button.Rect.x+48+(button.Rect.width-56)/2,button.Rect.center.y);button.Label.rectTransform.sizeDelta=new Vector2(Math.Max(0,button.Rect.width-56),button.Rect.height);button.Label.text=ShortName(viewNames[button.Id]);
            }
            if(previousViews!=null)previousViews.gameObject.SetActive(viewOffset>0);if(nextViews!=null)nextViews.gameObject.SetActive(viewOffset+count<knownViews.Count);
        }
        void LayoutContainer(uint id,Rect area,Dictionary<uint,JObject> containers,HashSet<uint> ancestors)
        {
            if(!ancestors.Add(id)||!containers.TryGetValue(id,out var container))return;
            var children=(container["children"] as JArray)?.OfType<JObject>().ToArray()??Array.Empty<JObject>();
            var kind=(string)container["kind"]??"Horizontal";
            var active=activeTabs.TryGetValue(id,out var stored)?stored:(int?)container["active_tab"]??0;active=Mathf.Clamp(active,0,Math.Max(0,children.Length-1));
            if(kind=="Tabs"){
                if(!tabs.TryGetValue(id,out var strip)){var go=new GameObject("Rerun tab container",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));go.transform.SetParent(transform,false);go.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;strip=new Tabs {Id=id,Root=go,Canvas=go.GetComponent<Canvas>(),Group=go.GetComponent<CanvasGroup>()};go.GetComponent<RectTransform>().sizeDelta=new Vector2(Width,theme.titleBarHeight);tabs.Add(id,strip);}
                strip.ActiveView=children.Length>active?(uint?)children[active]["view_id"]:null;strip.Area=area;strip.Names=children.Select(child=>child["view_id"]!=null&&viewNames.TryGetValue((uint)child["view_id"],out var name)?ShortName(name):"Group").ToArray();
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
            foreach(var window in PanelWindowController.Windows)if(window!=null)window.FooterHeight=0;
            if(tree==null||sceneAnchor==null)return;var workspace=sceneAnchor.GetComponent<MotionSystem>();if(workspace==null)return;
            Rect rect=default;bool hasTreeRect=hasTreeView&&TryGetViewRect(treeView,out rect);
            bool browserVisible=representations.Length>0||recording!=null;
            PanelMotion.SetPersistenceKey(tree,"entities");
            // The browser is application UI: use a readable left-side default even
            // when the recording authored a small right-side entity-tree slot.
            // PanelMotion still resolves the user's persistent displacement.
            PanelMotion.ResolveSlot(workspace,new Vector3(-.85f,.3f,0),out var browserPosition,out var browserRotation);
            var browserMotion=PanelMotion.Apply(tree,workspace,browserPosition,browserRotation,.000625f*theme.xrScale,browserVisible,hasTreeView?knownViews.IndexOf(treeView):0);
            tree.GetComponent<Canvas>().enabled=browserMotion.Visibility!=WorkspaceVisibility.Hidden;tree.GetComponent<CanvasGroup>().alpha=browserMotion.Opacity;
            foreach(var tab in tabs.Values){var target=tab.ActiveView.HasValue?PanelMotion.ViewTransform(tab.ActiveView.Value):null;
                if(target!=null&&target.GetComponent<RerunPanelChrome>() is RerunPanelChrome parentChrome){float height=Mathf.Max(96,.03f/Mathf.Max(.000001f,target.lossyScale.x));float width=parentChrome.PanelSize.x;tab.Bounds=new Rect(-width/2,-height/2,width,height);tab.Root.GetComponent<RectTransform>().sizeDelta=tab.Bounds.size;tab.Root.transform.SetPositionAndRotation(target.TransformPoint(new Vector3(0,-parentChrome.PanelSize.y/2-height/2-8,0)),target.rotation);tab.Root.transform.localScale=target.lossyScale;for(int i=0;i<tab.Buttons.Count;i++){var button=tab.Buttons[i];if(i>=tab.Names.Length)continue;button.Rect=new Rect(-width/2+i*width/tab.Names.Length,-height/2,width/tab.Names.Length-8,height);button.Fill.rectTransform.anchoredPosition=button.Rect.center;button.Fill.rectTransform.sizeDelta=button.Rect.size;button.Label.rectTransform.anchoredPosition=button.Rect.center;button.Label.rectTransform.sizeDelta=button.Rect.size;button.Label.fontSize=Mathf.RoundToInt(20*height/96);button.Icon.gameObject.SetActive(false);}var parentCanvas=target.GetComponent<Canvas>();tab.Canvas.enabled=parentCanvas!=null&&parentCanvas.enabled&&PanelWindowController.AllowsContent(target);tab.Group.alpha=1;var window=target.GetComponent<PanelWindowController>();if(window!=null)window.FooterHeight=height+8;continue;}
                var area=tab.Area;PanelMotion.ResolveSlot(workspace,new Vector3((area.center.x-.5f)*1.6f,.35f+(.5f-area.y)*.9f-.018f,0),out var position,out var rotation);var animated=PanelMotion.Apply(tab.Root.transform,workspace,position,rotation,Mathf.Max(0,area.width*1.6f/Width*.94f),area.width>0&&area.height>0,0);tab.Canvas.enabled=animated.Visibility!=WorkspaceVisibility.Hidden;tab.Group.alpha=animated.Opacity;}
        }
        public bool TryGetViewRect(uint id,out Rect rect)=>rectangles.TryGetValue(id,out rect);
        public int HiddenViewCount=>hiddenViews.Count;
        public void RestoreViews(){hiddenViews.Clear();visibilityOverrides.Clear();Apply(blueprint,recording,representations);VisibilityChanged?.Invoke();}
        public void SetViewVisible(uint id,bool visible){if(!knownViews.Contains(id))throw new ArgumentOutOfRangeException(nameof(id));if(parsedLayout!=null){var candidate=new Dictionary<uint,bool>(visibilityOverrides){[id]=visible};try{parsedLayout.Resolve(activeTabs,candidate);}catch(System.IO.InvalidDataException error){budgetNotice=error.Message;Refresh();return;}}visibilityOverrides[id]=visible;if(visible)hiddenViews.Remove(id);else hiddenViews.Add(id);Apply(blueprint,recording,representations);VisibilityChanged?.Invoke();}
        public void SetSourceVisible(uint id,bool visible){if(visible?hiddenSources.Remove(id):hiddenSources.Add(id)){Refresh();VisibilityChanged?.Invoke();}}
        public void SetFilter(string value){filter=value??"";offset=0;Refilter();}
        void Refilter(){filtered.Clear();filtered.AddRange(source.Where(row=>filter.Length==0||(filter=="3D"?row.Spatial:filter=="unsupported"?row.Unsupported||!string.IsNullOrEmpty(row.Reason):row.Path.IndexOf(filter,StringComparison.OrdinalIgnoreCase)>=0||row.Reason.IndexOf(filter,StringComparison.OrdinalIgnoreCase)>=0)));offset=Math.Min(offset,Math.Max(0,filtered.Count-PageRows));Refresh();}
        void Refresh()
        {
            if(chrome==null)return;
            void Page(RoundedPanelGraphic fill,Text label,Rect area,bool available){if(fill==null)return;fill.gameObject.SetActive(available);if(label!=null)label.gameObject.SetActive(available);fill.color=area.Contains(hoverPoint)?theme.hover:theme.title;}
            Page(previousViewFill,previousViews,PreviousViewsRect,viewOffset>0);Page(nextViewFill,nextViews,NextViewsRect,viewOffset+ViewPageSize<knownViews.Count);
            Page(previousPageFill,previousPageLabel,PreviousPageRect,offset>0);Page(nextPageFill,nextPageLabel,NextPageRect,offset+PageRows<filtered.Count);
            filterFill.color=FilterRect.Contains(hoverPoint)?theme.hover:theme.title;
            chrome.Metadata.text=$"{filtered.Count}/{source.Count}";filterText.text="Filter: "+(filter.Length==0?"All":filter)+"   · click to change";
            bool showCamera=selected.HasValue&&CameraAvailable?.Invoke(selected.Value)==true;selectedCamera.gameObject.SetActive(showCamera);selectionDetails.rectTransform.sizeDelta=new Vector2(showCamera?570:728,72);selectionDetails.rectTransform.anchoredPosition=new Vector2(showCamera?-79:0,-344);
            chrome.SetState(treeHovered,selected.HasValue&&source.Any(row=>row.Id==selected.Value.EntityIndex));
            for(int i=0;i<labels.Count;i++){
                var at=offset+i;var used=i<PageRows&&at<filtered.Count;labels[i].gameObject.SetActive(used);focusLabels[i].gameObject.SetActive(false);focusIcons[i].gameObject.SetActive(false);visibilityIcons[i].gameObject.SetActive(used);rowFills[i].gameObject.SetActive(used);eyeFills[i].gameObject.SetActive(used);cameraFocusIcons[i].gameObject.SetActive(false);if(!used)continue;var row=filtered[at];
                bool cameraAvailable=CameraAvailable?.Invoke(row.Key)==true;focusLabels[i].text=cameraAvailable?"":"Focus";cameraFocusIcons[i].gameObject.SetActive(false);
                labels[i].text=row.Path+"  · "+row.Source;labels[i].color=row.Unsupported||!string.IsNullOrEmpty(row.Reason)?theme.warning:theme.text;
                eyeFills[i].gameObject.SetActive(used);eyeFills[i].color=i==hoverRow&&SourceVisibilityRect(i).Contains(hoverPoint)?new Color(theme.text.r,theme.text.g,theme.text.b,.12f):Color.clear;
                visibilityIcons[i].sprite=theme.Icon(SourceVisible(row.Id)?PanelIcon.Visible:PanelIcon.Hidden);visibilityIcons[i].color=SourceVisible(row.Id)?theme.text:theme.textSubdued;
                rowFills[i].color=selected.HasValue&&selected.Value.EntityIndex==row.Id?theme.selection:i==hoverRow?theme.hover:Color.clear;
            }
            foreach(var button in viewButtons)if(button.Fill.gameObject.activeSelf){button.Icon.sprite=theme.Icon(rectangles.ContainsKey(button.Id)?PanelIcon.Visible:PanelIcon.Hidden);button.Fill.color=hoverView==knownViews.IndexOf(button.Id)?theme.hover:theme.title;}
            detail.text=filtered.Count==0?(filter.Length==0?"No recorded entities at this time.":"No entities match this filter. Select Filter to show All."):hoverRow>=0&&offset+hoverRow<filtered.Count?filtered[offset+hoverRow].Reason:budgetNotice;
        }
        bool Hit(Transform surface,Rect bounds,bool visible,Ray ray,out float distance){distance=0;return visible&&surface.GetComponent<Canvas>().enabled&&PanelWindowController.AllowsContent(surface)&&new Plane(surface.forward,surface.position).Raycast(ray,out distance)&&distance>=0&&distance<=5&&bounds.Contains((Vector2)surface.InverseTransformPoint(ray.GetPoint(distance)));}
        bool TreeHit(Ray ray,out float distance)=>Hit(tree,new Rect(-Width/2,-Height/2,Width,Height),BrowserVisible&&tree.GetComponent<CanvasGroup>().alpha>.8f,ray,out distance);
        public bool RaycastDistance(Ray ray,out float distance){distance=float.PositiveInfinity;if(tree!=null&&TreeHit(ray,out var hit))distance=hit;foreach(var tab in tabs.Values)if(Hit(tab.Root.transform,tab.Bounds,tab.Canvas.enabled&&tab.Group.alpha>.8f,ray,out hit)&&hit<distance)distance=hit;return !float.IsPositiveInfinity(distance);}
        public bool TryNearSurface(Vector3 tip,out Ray ray,out float distance)
        {
            var nearest=float.PositiveInfinity;Ray result=default;
            void Consider(Transform surface,Rect bounds,bool visible){if(!visible)return;var delta=Mathf.Abs(Vector3.Dot(tip-surface.position,surface.forward));if(delta>.06f||delta>=nearest||!bounds.Contains((Vector2)surface.InverseTransformPoint(tip)))return;nearest=delta;result=new Ray(tip-surface.forward*.1f,surface.forward);}
            if(tree!=null)Consider(tree,new Rect(-Width/2,-Height/2,Width,Height),BrowserVisible&&tree.GetComponent<CanvasGroup>().alpha>.8f);
            foreach(var tab in tabs.Values)Consider(tab.Root.transform,tab.Bounds,tab.Canvas.enabled&&tab.Group.alpha>.8f);
            ray=result;distance=nearest;return !float.IsPositiveInfinity(nearest);
        }
        public bool NearSurface(Vector3 point){if(tree!=null&&Mathf.Abs(Vector3.Dot(point-tree.position,tree.forward))<.012f&&TreeHit(new Ray(point-tree.forward*.02f,tree.forward),out _))return true;return tabs.Values.Any(tab=>Mathf.Abs(Vector3.Dot(point-tab.Root.transform.position,tab.Root.transform.forward))<.012f&&Hit(tab.Root.transform,tab.Bounds,tab.Canvas.enabled&&tab.Group.alpha>.8f,new Ray(point-tab.Root.transform.forward*.02f,tab.Root.transform.forward),out _));}
        public void Pointer(Ray ray,bool pressed,bool held)
        {
            var prior=hoverRow;hoverRow=hoverView=-1;treeHovered=false;
            if(!RaycastDistance(ray,out var nearest)){if(prior>=0)HoverChanged?.Invoke(null);Refresh();if(!held)Captured=false;return;}
            foreach(var tab in tabs.Values)if(tab.Names.Length>0&&Hit(tab.Root.transform,tab.Bounds,tab.Canvas.enabled&&tab.Group.alpha>.8f,ray,out var distance)&&Mathf.Abs(distance-nearest)<.0001f){var local=(Vector2)tab.Root.transform.InverseTransformPoint(ray.GetPoint(distance));var index=Mathf.Clamp(tab.Buttons.FindIndex(b=>b.Rect.Contains(local)),0,tab.Names.Length-1);for(int i=0;i<tab.Buttons.Count;i++)tab.Buttons[i].Fill.color=i==ActiveTab(tab.Id)?theme.selection:i==index?theme.hover:theme.title;if(held&&pressed){Captured=true;SetActiveTab(tab.Id,index);}else if(!held)Captured=false;return;}
            if(!TreeHit(ray,out var treeDistance))return;treeHovered=true;var p=(Vector2)tree.InverseTransformPoint(ray.GetPoint(treeDistance));hoverPoint=p;
            for(int i=0;i<viewButtons.Count;i++)if(viewButtons[i].Fill.gameObject.activeSelf&&viewButtons[i].Rect.Contains(p)){hoverView=viewOffset+i;break;}
            for(int i=0;i<PageRows;i++)if(SourceRowRect(i).Contains(p)){hoverRow=i;break;}
            if(rateEnabled){capMinus.color=CapMinusRect.Contains(p)?theme.hover:theme.panel;capPlus.color=CapPlusRect.Contains(p)?theme.hover:theme.panel;}
            if(splatControls){splatDensityMinus.color=SplatDensityMinusRect.Contains(p)?theme.hover:theme.panel;splatDensityPlus.color=SplatDensityPlusRect.Contains(p)?theme.hover:theme.panel;splatDegreeMinus.color=SplatDegreeMinusRect.Contains(p)?theme.hover:theme.panel;splatDegreePlus.color=SplatDegreePlusRect.Contains(p)?theme.hover:theme.panel;}
            if(hoverRow!=prior)HoverChanged?.Invoke(hoverRow>=0&&offset+hoverRow<filtered.Count?filtered[offset+hoverRow].Key:(PresentationKey?)null);Refresh();
            if(!held){Captured=false;return;}if(!pressed)return;Captured=true;
            if(splatControls){if(SplatDensityMinusRect.Contains(p)){SplatDensityStepRequested?.Invoke(-1);return;}if(SplatDensityPlusRect.Contains(p)){SplatDensityStepRequested?.Invoke(1);return;}if(SplatDegreeMinusRect.Contains(p)){SplatDegreeStepRequested?.Invoke(-1);return;}if(SplatDegreePlusRect.Contains(p)){SplatDegreeStepRequested?.Invoke(1);return;}}
            if(rateEnabled&&CapMinusRect.Contains(p)){RateStepRequested?.Invoke(-1);return;}
            if(rateEnabled&&CapPlusRect.Contains(p)){RateStepRequested?.Invoke(1);return;}
            if(FilterRect.Contains(p)){SetFilter(filters[(Array.IndexOf(filters,filter)+1)%filters.Length]);return;}
            if(viewOffset>0&&PreviousViewsRect.Contains(p)){SetViewPage(viewOffset-ViewPageSize);return;}if(viewOffset+ViewPageSize<knownViews.Count&&NextViewsRect.Contains(p)){SetViewPage(viewOffset+ViewPageSize);return;}
            if(hoverView>=0&&hoverView<knownViews.Count){var id=knownViews[hoverView];SetViewVisible(id,!rectangles.ContainsKey(id));return;}
            if(offset>0&&PreviousPageRect.Contains(p)||offset+PageRows<filtered.Count&&NextPageRect.Contains(p)){offset=Mathf.Clamp(offset+(PreviousPageRect.Contains(p)?-PageRows:PageRows),0,Math.Max(0,filtered.Count-PageRows));Refresh();return;}
            if(selectedCamera.gameObject.activeSelf&&SelectedCameraRect.Contains(p)){CameraRequested?.Invoke(selected.Value);return;}
            if(hoverRow<0||offset+hoverRow>=filtered.Count)return;var row=filtered[offset+hoverRow];
            if(SourceVisibilityRect(hoverRow).Contains(p))SetSourceVisible(row.Id,!SourceVisible(row.Id));else SelectionRequested?.Invoke(row.Key);
        }
        public void Release(){hoverPoint=new Vector2(float.PositiveInfinity,float.PositiveInfinity);Captured=false;hoverRow=hoverView=-1;treeHovered=false;Refresh();HoverChanged?.Invoke(null);}
        void OnDisable(){Release();}
    }
}
