using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.UI;

namespace RerunXR.Presentation
{
    /// <summary>Whole-recording catalogue with bounded recycled rows and contextual navigation.</summary>
    public sealed partial class ReplayWorkspacePanels : MonoBehaviour
    {
        const float Width=800,Height=920,RowPitch=68,FooterPitch=68;
        Vector2 browserDimensions=new Vector2(Width,Height);
        float ContentTop=>chrome!=null?chrome.ContentRect.yMax-12:browserDimensions.y/2-72;
        float ContentBottom=>chrome!=null?chrome.ContentRect.yMin+12:-browserDimensions.y/2+24;
        int WindowRowCount=>(Math.Min(ViewPageSize,WindowViews.Count)+1)/2;
        float WindowHeadingHeight=>WindowViews.Count>ViewPageSize?60:24;
        float RowTop=>ContentTop-(WindowViews.Count>0?WindowHeadingHeight+8+WindowRowCount*RowPitch+16:0);
        bool DetailVisible=>!string.IsNullOrEmpty(budgetNotice);
        float OptionalFooterHeight=>(DetailVisible?32:0)+(CameraActionVisible?FooterPitch:0)+(rateEnabled?FooterPitch:0)+(splatControls?FooterPitch:0);
        int Capacity(float bottom)=>Mathf.Clamp(Mathf.FloorToInt((RowTop-bottom+8)/RowPitch),1,32);
        bool NeedsPaging=>filtered.Count>Capacity(ContentBottom+OptionalFooterHeight);
        float ListBottom=>ContentBottom+OptionalFooterHeight+(NeedsPaging?FooterPitch:0);
        int PageRows=>Capacity(ListBottom);
        Rect CurrentBounds=>RerunPanelChrome.Bounds(browserDimensions);float Left=>-browserDimensions.x/2+24;float InnerWidth=>browserDimensions.x-48;
        readonly List<(Graphic Graphic,Func<Rect> Area)> layoutSlots=new List<(Graphic,Func<Rect>)>();
        Rect CurrentPreviousPage=>new Rect(Left,ContentBottom,(InnerWidth-16)/2,60);
        Rect CurrentNextPage=>new Rect(8,ContentBottom,(InnerWidth-16)/2,60);
        Rect CurrentPreviousViews=>new Rect(browserDimensions.x/2-160,ContentTop-60,60,60);
        Rect CurrentNextViews=>new Rect(browserDimensions.x/2-92,ContentTop-60,60,60);
        float DetailY=>ContentBottom+(NeedsPaging?FooterPitch:0);
        float CameraY=>DetailY+(DetailVisible?32:0);
        Rect CurrentCamera=>new Rect(browserDimensions.x/2-172,CameraY,148,60);
        bool CameraActionVisible=>selected.HasValue&&CameraAvailable?.Invoke(selected.Value)==true;
        float CapY=>CameraY+(CameraActionVisible?FooterPitch:0);
        float SplatY=>CapY+(rateEnabled?FooterPitch:0);
        public Vector2 ContentSize=>browserDimensions;public int RowCapacity=>PageRows;
        public IEnumerable<Rect> BrowserControlBounds {
            get {if(previousViewFill!=null&&previousViewFill.gameObject.activeSelf)yield return CurrentPreviousViews;if(nextViewFill!=null&&nextViewFill.gameObject.activeSelf)yield return CurrentNextViews;if(previousPageFill!=null&&previousPageFill.gameObject.activeSelf)yield return CurrentPreviousPage;if(nextPageFill!=null&&nextPageFill.gameObject.activeSelf)yield return CurrentNextPage;
                foreach(var button in viewButtons)if(button.Fill.gameObject.activeSelf)yield return button.Rect;
                for(int i=0;i<PageRows&&i<rowFills.Count;i++)if(rowFills[i].gameObject.activeSelf)yield return SourceRowRect(i);
                if(rateEnabled){yield return new Rect(browserDimensions.x/2-160,CapY,60,60);yield return new Rect(browserDimensions.x/2-92,CapY,60,60);}
                if(splatControls)foreach(float x in new[]{-210,-142,148,216})yield return new Rect(x,SplatY,60,60);
                if(selectedCamera!=null&&selectedCamera.gameObject.activeSelf)yield return CurrentCamera;
            }
        }
        List<uint> WindowViews=>knownViews.Where(id=>!hasTreeView||id!=treeView).ToList();
        public const float SourceRowHeight=60;
        public static readonly Vector2 BrowserSize=new Vector2(Width,Height);
        public static readonly Rect BrowserRect=new Rect(-Width/2,-Height/2,Width,Height);
        sealed class Row {public string Path,Reason,Label;public uint Id;public bool Spatial,Image,Chart;public PresentationKey? Key;public bool Actionable=>Key.HasValue;}
        sealed class Button {public RoundedPanelGraphic Fill;public Image Icon;public Text Label;public uint Id;public Rect Rect;}
        sealed class Tabs {public uint Id;public uint? ActiveView;public Rect Bounds=new Rect(-400,-48,800,96);public Rect Area;public GameObject Root;public Canvas Canvas;public CanvasGroup Group;public readonly List<Button> Buttons=new List<Button>();public string[] Names;}
        readonly List<Row> source=new List<Row>(),filtered=new List<Row>();
        readonly HashSet<string> pendingSourceDefaults=new HashSet<string>(StringComparer.Ordinal);
        readonly Dictionary<uint,Rect> rectangles=new Dictionary<uint,Rect>();
        readonly Dictionary<uint,float> retiringSources=new Dictionary<uint,float>();
        readonly HashSet<uint> hiddenViews=new HashSet<uint>(),hiddenSources=new HashSet<uint>();
        readonly List<uint> knownViews=new List<uint>();
        readonly Dictionary<uint,string> viewNames=new Dictionary<uint,string>();
        readonly Dictionary<uint,int> activeTabs=new Dictionary<uint,int>();
        readonly Dictionary<uint,bool> visibilityOverrides=new Dictionary<uint,bool>();
        BlueprintLayout parsedLayout;
        public IReadOnlyDictionary<uint,int> ActiveTabOverrides=>activeTabs;
        public IReadOnlyDictionary<uint,bool> VisibilityOverrides=>visibilityOverrides;
        readonly Dictionary<uint,Tabs> tabs=new Dictionary<uint,Tabs>();
        readonly List<Image> typeIcons=new List<Image>();Text emptyList;
        readonly List<Text> labels=new List<Text>(),rowStatuses=new List<Text>();
        RoundedPanelGraphic selectedCamera;

        readonly List<Image> visibilityIcons=new List<Image>(),focusIcons=new List<Image>();
        readonly List<Text> focusLabels=new List<Text>();
        readonly List<RoundedPanelGraphic> rowFills=new List<RoundedPanelGraphic>();
        readonly List<Button> viewButtons=new List<Button>();
        RectTransform tree;
        Transform sceneAnchor;
        uint treeView;bool hasTreeView;int viewOffset;string budgetNotice="";
        const int ViewPageSize=4;Text previousViews,nextViews;
        RoundedPanelGraphic previousViewFill,nextViewFill,previousPageFill,nextPageFill;Text previousPageLabel,nextPageLabel;Vector2 hoverPoint=new Vector2(float.PositiveInfinity,float.PositiveInfinity);
        public int ViewControlPoolCount=>viewButtons.Count;public int ViewPageOffset=>viewOffset;
        RerunPanelChrome chrome;
        uint? pendingSource;PresentationKey? pendingSourceKey;bool pendingSourceActionable,sourceDragging;Vector2 sourcePress;int sourcePressOffset;
        Text detail,capLabel,windowsLabel;RoundedPanelGraphic windowsDivider;
        RoundedPanelGraphic capMinus,capPlus;
        bool rateEnabled,splatControls;
        Text splatDensityLabel,splatDegreeLabel;readonly List<GameObject> splatControlNodes=new List<GameObject>();
        RoundedPanelGraphic splatDensityMinus,splatDensityPlus,splatDegreeMinus,splatDegreePlus;
        public event Action<int> SplatDensityStepRequested,SplatDegreeStepRequested;
        public Rect SplatDensityMinusBounds=>new Rect(-210,SplatY,60,60);
        public Rect SplatDensityPlusBounds=>new Rect(-142,SplatY,60,60);
        public Rect SplatDegreeMinusBounds=>new Rect(148,SplatY,60,60);
        public Rect SplatDegreePlusBounds=>new Rect(216,SplatY,60,60);
        public bool SplatControlsVisible=>splatControls;
        readonly List<CameraActionGraphic> cameraFocusIcons=new List<CameraActionGraphic>();
        public void SetSplatControls(int count,int degree,bool visible){if(splatDensityLabel==null)return;bool changed=splatControls!=visible;splatControls=visible;foreach(var node in splatControlNodes)node.SetActive(visible);splatDensityLabel.text=UiLocalization.Format("Density: {0:0.#}k",count/1000f);splatDegreeLabel.text=UiLocalization.Format("SH degree: {0}",degree);if(changed)Relayout();}

        public event Action<int> RateStepRequested;
        public string QualityControlsText=>capLabel==null?"":capLabel.text;
        public void SetQualityControls(int cap,bool enabled,bool fixedQuality=false){if(capLabel==null)return;bool changed=rateEnabled!=enabled;capLabel.text=fixedQuality?UiLocalization.Text("Fixed prepared quality"):UiLocalization.Format("CLASS cap: {0} Hz",cap);rateEnabled=enabled;capLabel.gameObject.SetActive(enabled);capMinus.gameObject.SetActive(enabled);capPlus.gameObject.SetActive(enabled);capLabel.color=enabled?theme.text:theme.textSubdued;capMinus.color=capPlus.color=enabled?theme.panel:theme.title;if(changed)Relayout();}
        RerunTheme theme;
        string recordingId="";
        int offset,hoverRow=-1,hoverView=-1;
        bool treeHovered;
        PresentationKey? selected;
        JObject blueprint,recording;
        SceneEntity[] representations=Array.Empty<SceneEntity>();
        public int RecycledRowCount=>labels.Count;
        public int VisibleRowCount=>labels.Count(label=>label.gameObject.activeSelf);
        public int CatalogEntryCount=>source.Count;
        public int FirstVisibleEntry=>offset;
        public uint[] VisibleSourceIds=>filtered.Skip(offset).Take(PageRows).Select(row=>row.Id).ToArray();
        public bool CanToggleSource(uint id)=>source.Any(row=>row.Id==id&&row.Actionable);
        public int TabContainerCount=>tabs.Count;
        public RerunPanelChrome Chrome=>chrome;
        public PresentationKey? SelectedEntity=>selected;
        public bool IsSelected(uint entityIndex)=>selected.HasValue&&selected.Value.EntityIndex==entityIndex;
        public bool BrowserVisible=>tree!=null&&tree.GetComponent<Canvas>().enabled&&tree.gameObject.activeInHierarchy;
        public Vector3[] BrowserWorldCorners {get {if(tree==null)return Array.Empty<Vector3>();var corners=new Vector3[4];tree.GetWorldCorners(corners);return corners;}}
        public bool Captured {get;private set;}
        public uint[] VisibleViews=>knownViews.Where(v=>!hiddenViews.Contains(v)&&(rectangles.TryGetValue(v,out var rect)&&rect.width>0&&rect.height>0)).ToArray();
        public bool SourceVisible(uint id)=>!hiddenSources.Contains(id);
        public bool RetainSourcePresentation(uint id)=>SourceVisible(id)||retiringSources.ContainsKey(id);
        public event Action VisibilityChanged;
        public event Action<PresentationKey> CameraRequested;
        public Func<PresentationKey,bool> CameraAvailable;
        public event Action<PresentationKey?> HoverChanged;
        public void SetAnchor(Transform anchor){sceneAnchor=anchor;}
        public void SetSelected(PresentationKey? key){selected=key;Refresh();}
        public static Rect ViewsRect=>new Rect(-376,340,752,60);
        public Rect SourceRowRect(int row)=>new Rect(Left,RowTop-(row+1)*RowPitch+8,InnerWidth,SourceRowHeight);
        public Rect SourceVisibilityRect(int row)=>SourceRowRect(row);
        public Func<string,string> DisplayName;
        readonly Dictionary<int,(uint Id,PresentationKey? Key)> rowBindings=new Dictionary<int,(uint,PresentationKey?)>();
        void Slot(Graphic graphic,Func<Rect> area){layoutSlots.Add((graphic,area));}
        Text Caption(string text,Func<Rect> area,int size=18){var label=RerunPanelChrome.Label(tree,text,area(),theme,size);Slot(label,area);return label;}
        RoundedPanelGraphic ButtonSlot(string name,string text,Func<Rect> area,out Text label){var fill=UiButton.Create(tree,name,area(),text,theme,out label,false,18);Slot(fill,area);Slot(label,()=>RerunPanelChrome.Inset(area(),12));return fill;}
        public void ResizeBrowser(Vector2 size){browserDimensions=new Vector2(Mathf.Clamp(size.x,800,1600),Mathf.Clamp(size.y,800,2400));chrome.Resize(browserDimensions);Relayout();}
        public void Initialize(RerunTheme colors)
        {
            OnEnable();theme=colors;var root=new GameObject("Recorded entity browser",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));root.transform.SetParent(transform,false);
            tree=root.GetComponent<RectTransform>();root.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;chrome=root.AddComponent<RerunPanelChrome>();chrome.Initialize(theme,PanelIcon.Entities,UiLocalization.Text("Recorded entities"),browserDimensions);
            var window=root.GetComponent<PanelWindowController>();window.CanClose=false;window.ResizeContent=ResizeBrowser;
            windowsLabel=Caption(UiLocalization.Text("Windows"),()=>new Rect(Left,ContentTop-WindowHeadingHeight,InnerWidth-160,WindowHeadingHeight),20);
            previousViewFill=ButtonSlot("Previous windows","<",()=>CurrentPreviousViews,out previousViews);nextViewFill=ButtonSlot("Next windows",">",()=>CurrentNextViews,out nextViews);
            windowsDivider=RerunPanelChrome.Surface(tree,"Windows subsection divider",new Rect(),theme.stroke);Slot(windowsDivider,()=>new Rect(Left,RowTop+8,InnerWidth,1));
            emptyList=Caption("",()=>new Rect(Left,ListBottom+20,InnerWidth,Mathf.Max(60,RowTop-ListBottom-40)),22);emptyList.alignment=TextAnchor.MiddleCenter;
            selectedCamera=ButtonSlot(UiLocalization.Text("Look through camera"),UiLocalization.Text("Camera"),()=>CurrentCamera,out var cameraLabel);ControlHover.Bind(selectedCamera,theme);
            capLabel=Caption(UiLocalization.Text("CLASS cap"),()=>new Rect(Left,CapY,InnerWidth-144,60),16);
            capMinus=ButtonSlot("Decrease class cap","−",()=>new Rect(browserDimensions.x/2-160,CapY,60,60),out _);
            capPlus=ButtonSlot("Increase class cap","+",()=>new Rect(browserDimensions.x/2-92,CapY,60,60),out _);
            splatDensityLabel=Caption(UiLocalization.Text("Density"),()=>new Rect(Left,SplatY,154,60),16);splatDegreeLabel=Caption(UiLocalization.Text("SH degree"),()=>new Rect(0,SplatY,136,60),16);
            // These source quality controls occupy their own footer row.
            splatDensityMinus=ButtonSlot("Decrease splat density","−",()=>new Rect(-210,SplatY,60,60),out _);
            splatDensityPlus=ButtonSlot("Increase splat density","+",()=>new Rect(-142,SplatY,60,60),out _);
            splatDegreeMinus=ButtonSlot("Decrease SH degree","−",()=>new Rect(148,SplatY,60,60),out _);
            splatDegreePlus=ButtonSlot("Increase SH degree","+",()=>new Rect(216,SplatY,60,60),out _);
            detail=Caption("",()=>new Rect(Left,DetailY,InnerWidth,24),14);detail.color=theme.textSubdued;
            previousPageFill=ButtonSlot("Previous entity page","Page up",()=>CurrentPreviousPage,out previousPageLabel);
            nextPageFill=ButtonSlot("Next entity page","Page down",()=>CurrentNextPage,out nextPageLabel);
            Relayout();
        }
        void Relayout(){
            if(chrome==null)return;foreach(var slot in layoutSlots){var area=slot.Area();slot.Graphic.rectTransform.anchoredPosition=area.center;slot.Graphic.rectTransform.sizeDelta=area.size;}
            while(labels.Count<PageRows){int i=labels.Count;var area=SourceRowRect(i);rowFills.Add(UiButton.Surface(tree,"Source row",area,theme));visibilityIcons.Add(RerunPanelChrome.Icon(tree,PanelIcon.Visible,new Rect(),theme.text));typeIcons.Add(RerunPanelChrome.Icon(tree,PanelIcon.Entities,new Rect(),theme.text));labels.Add(RerunPanelChrome.Label(tree,"",area,theme,24));rowStatuses.Add(RerunPanelChrome.Label(tree,"",area,theme,14));}
            for(int i=0;i<labels.Count;i++){var area=SourceRowRect(i);void Place(Graphic graphic,Rect bounds){graphic.rectTransform.anchoredPosition=bounds.center;graphic.rectTransform.sizeDelta=bounds.size;}Place(rowFills[i],area);Place(visibilityIcons[i],new Rect(area.x+18,area.center.y-14,28,28));Place(typeIcons[i],new Rect(area.x+68,area.center.y-14,28,28));Place(labels[i],new Rect(area.x+112,area.y,area.width-124,area.height));Place(rowStatuses[i],new Rect(area.x+112,area.y+3,area.width-124,20));}
            offset=Math.Min(offset,Math.Max(0,filtered.Count-PageRows));RebuildViews();Refresh();
        }
        Button MakeButton(Transform parent,Rect rect,uint id,string name,PanelIcon icon)
        {
            return new Button {Id=id,Rect=rect,Fill=UiButton.Surface(parent,"View tab",rect,theme),
                Icon=RerunPanelChrome.Icon(parent,icon,new Rect(rect.x+12,rect.center.y-14,28,28),theme.text),
                Label=RerunPanelChrome.Label(parent,name,new Rect(rect.x+48,rect.y,Mathf.Max(0,rect.width-56),rect.height),theme,16)};
        }
        static string ShortName(string name){var end=name.LastIndexOf('/');return end>=0?name.Substring(end+1):name;}
        /// <summary>Called once for every source load. Defaults are consumed only
        /// when its unfiltered descriptors first arrive; ordinary updates keep choices.</summary>
        public void ConfigureSourceAdmissionDefaults(IEnumerable<string> hiddenPaths){
            pendingSourceDefaults.Clear();foreach(var path in hiddenPaths)pendingSourceDefaults.Add(path);
        }
        void AdmitSourceDefaults(){
            foreach(var path in pendingSourceDefaults.ToArray()){
                var admitted=source.Where(row=>row.Path==path).ToArray();if(admitted.Length==0)continue;
                foreach(var row in admitted)hiddenSources.Add(row.Id);
                pendingSourceDefaults.Remove(path);
            }
        }
        public void Apply(JObject layout,JObject catalog,IEnumerable<SceneEntity> values)
        {
            if(tree==null)return;var candidate=layout==null?null:BlueprintLayout.Read(layout);blueprint=layout;parsedLayout=candidate;recording=catalog;representations=values.ToArray();
            var incoming=(string)catalog?["store_id"]??"";bool sameRecording=incoming==recordingId;
            if(incoming!=recordingId){rowBindings.Clear();pendingSource=null;hoverRow=-1;HoverChanged?.Invoke(null);recordingId=incoming;hiddenSources.Clear();retiringSources.Clear();hiddenViews.Clear();activeTabs.Clear();visibilityOverrides.Clear();offset=0;}
            var previous=new HashSet<uint>(VisibleViews);hasTreeView=false;budgetNotice=(string)layout?["budget_notice"]??"";knownViews.Clear();viewNames.Clear();rectangles.Clear();
            foreach(var tab in tabs.Values)tab.Area=new Rect();
            if(layout?["views"] is JArray views)foreach(var view in views.OfType<JObject>())if(view["view_id"]!=null){var id=(uint)view["view_id"];knownViews.Add(id);viewNames[id]=(string)view["name"]??(string)view["class"]??id.ToString();if((string)view["class"]=="EntityTree"){treeView=id;hasTreeView=true;}}
            var containers=(layout?["containers"] as JArray)?.OfType<JObject>().ToDictionary(c=>(uint)c["container_id"],c=>c)??new Dictionary<uint,JObject>();
            foreach(var id in activeTabs.Keys.Where(id=>parsedLayout==null||!parsedLayout.Containers.ContainsKey(id)||parsedLayout.Containers[id].Kind!="Tabs"||activeTabs[id]>=parsedLayout.Containers[id].Children.Length).ToArray())activeTabs.Remove(id);
            foreach(var id in visibilityOverrides.Keys.Where(id=>!knownViews.Contains(id)||parsedLayout?.Recorded==false&&parsedLayout.Views.TryGetValue(id,out var definition)&&definition.Visible==visibilityOverrides[id]).ToArray())visibilityOverrides.Remove(id);
            if(parsedLayout!=null)foreach(var pair in parsedLayout.Resolve(activeTabs,visibilityOverrides,(id,area)=>{if(containers.TryGetValue(id,out var container)&&(string)container["kind"]=="Tabs")LayoutContainer(id,new Rect((float)area.X,(float)area.Y,(float)area.Width,(float)area.Height),containers,new HashSet<uint>());}))rectangles[pair.Key]=new Rect((float)pair.Value.X,(float)pair.Value.Y,(float)pair.Value.Width,(float)pair.Value.Height);
            foreach(var id in tabs.Keys.Where(id=>!containers.TryGetValue(id,out var container)||(string)container["kind"]!="Tabs").ToArray()){Destroy(tabs[id].Root);tabs.Remove(id);activeTabs.Remove(id);}
            uint? top=sameRecording&&offset<filtered.Count?(uint?)filtered[offset].Id:null;
            var descriptors=ActionableEntityDescriptor.Build(representations,catalog);
            var active=descriptors.Select(entity=>new RecordedEntityBrowserEntry(entity.Key.EntityIndex,entity.Path,entity.Key,entity.Spatial,entity.Image,entity.Chart));
            source.Clear();
            foreach(var entry in RecordedEntityBrowserCatalog.Build(catalog,active).Where(entry=>entry.Key.HasValue))source.Add(new Row {Id=entry.Id,Key=entry.Key,Path=entry.Path,Reason=entry.Key.HasValue?"":UiLocalization.Text("No current presentation"),Spatial=entry.Spatial,Image=entry.Image,Chart=entry.Chart});
            foreach(var row in source)row.Label=DisplayName?.Invoke(row.Path)??ActionableEntityDescriptor.FriendlyName(row.Path);
            var duplicateNames=new HashSet<string>(source.GroupBy(row=>row.Label,StringComparer.Ordinal).Where(group=>group.Count()>1).Select(group=>group.Key),StringComparer.Ordinal);
            foreach(var row in source)if(duplicateNames.Contains(row.Label))row.Reason=string.IsNullOrEmpty(row.Reason)?row.Path:row.Reason+" · "+row.Path;
            if(pendingSource.HasValue&&!source.Any(row=>row.Id==pendingSource.Value&&Nullable.Equals(row.Key,pendingSourceKey))){pendingSource=null;Captured=false;}
            AdmitSourceDefaults();filtered.Clear();filtered.AddRange(source);
            if(top.HasValue){int at=filtered.FindIndex(row=>row.Id==top.Value);if(at>=0)offset=at;}
            offset=Math.Min(offset,Math.Max(0,filtered.Count-PageRows));
            Relayout();
            if(!previous.SetEquals(VisibleViews))VisibilityChanged?.Invoke();
        }
        public void SetViewPage(int offset){viewOffset=Mathf.Clamp(offset,0,Math.Max(0,WindowViews.Count-ViewPageSize));RebuildViews();Refresh();}
        void RebuildViews()
        {
            if(tree==null)return;var windows=WindowViews;viewOffset=Mathf.Clamp(viewOffset,0,Math.Max(0,windows.Count-ViewPageSize));int count=Math.Min(ViewPageSize,windows.Count-viewOffset);
            while(viewButtons.Count<ViewPageSize)viewButtons.Add(MakeButton(tree,new Rect(),0,"",PanelIcon.Visible));
            for(int i=0;i<viewButtons.Count;i++){
                var button=viewButtons[i];bool used=i<count;button.Fill.gameObject.SetActive(used);button.Icon.gameObject.SetActive(used);button.Label.gameObject.SetActive(used);if(!used)continue;
                var nextId=windows[viewOffset+i];if(button.Id!=nextId)ButtonActivationGuard.Rearm(button.Fill);button.Id=nextId;float width=(InnerWidth-16)/2;button.Rect=new Rect(Left+(i%2)*(width+16),ContentTop-WindowHeadingHeight-8-60-(i/2)*RowPitch,width,60);
                button.Fill.rectTransform.anchoredPosition=button.Rect.center;button.Fill.rectTransform.sizeDelta=button.Rect.size;button.Icon.rectTransform.anchoredPosition=new Vector2(button.Rect.x+30,button.Rect.center.y);
                button.Label.rectTransform.anchoredPosition=new Vector2(button.Rect.x+60+(button.Rect.width-72)/2,button.Rect.center.y);button.Label.rectTransform.sizeDelta=new Vector2(button.Rect.width-72,60);button.Label.text=ShortName(viewNames[button.Id]);
            }
        }
        public Rect WindowControlRect(uint id)=>viewButtons.FirstOrDefault(button=>button.Id==id)?.Rect??Rect.zero;
        PanelWindowController ViewWindow(uint id)=>PanelMotion.ViewTransform(id)?.GetComponent<PanelWindowController>();
        bool WindowShown(uint id)=>rectangles.ContainsKey(id)&&!(ViewWindow(id)?.Closed??false);
        void WindowStateChanged(PanelWindowController window,PanelWindowController.WindowChange change){
            if(tree==null||sceneAnchor==null||window==null||window.Target==null||window.Target.GetComponent<PanelGrabAnchor>()?.Workspace?.transform!=sceneAnchor)return;
            var matching=knownViews.Where(id=>ViewWindow(id)==window).ToArray();
            if(change==PanelWindowController.WindowChange.Closed)foreach(var id in matching)if(!hiddenViews.Contains(id))SetViewVisible(id,false);
            if(matching.Length>0)Refresh();
        }
        void OnEnable(){PanelWindowController.Changed-=WindowStateChanged;PanelWindowController.Changed+=WindowStateChanged;}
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
            bool retired=false;foreach(var pair in retiringSources.ToArray())if(PresentationTime.Now>=pair.Value){retiringSources.Remove(pair.Key);retired=true;}if(retired)VisibilityChanged?.Invoke();
            foreach(var window in PanelWindowController.Windows)if(window!=null)window.FooterHeight=0;
            if(tree==null||sceneAnchor==null)return;var workspace=sceneAnchor.GetComponent<MotionSystem>();if(workspace==null)return;
            Rect rect=default;bool hasTreeRect=hasTreeView&&TryGetViewRect(treeView,out rect);
            bool browserVisible=representations.Length>0||recording!=null;var tour=OnboardingController.Active;if(tour!=null&&tour.Running&&!tour.SampleIntroductionOnly&&(tour.Step==TutorialStep.Camera||tour.Step==TutorialStep.Play||tour.Step==TutorialStep.RobotPlayback))browserVisible=false;
            PanelMotion.SetPersistenceKey(tree,"entities",PanelSeat.Entities);
            // The browser is application UI: use a readable left-side default even
            // when the recording authored a small right-side entity-tree slot.
            // PanelMotion still resolves the user's persistent displacement.
            PanelMotion.ResolveSlot(workspace,new Vector3(-.85f,.3f,0),out var browserPosition,out var browserRotation);
            var browserMotion=PanelMotion.Apply(tree,workspace,browserPosition,browserRotation,.000625f*theme.xrScale,browserVisible,hasTreeView?knownViews.IndexOf(treeView):0);
            PanelWindowController.PresentCanvas(tree.GetComponent<Canvas>(),browserMotion);tree.GetComponent<CanvasGroup>().alpha=browserMotion.Opacity;
            foreach(var tab in tabs.Values){var target=tab.ActiveView.HasValue?PanelMotion.ViewTransform(tab.ActiveView.Value):null;
                if(target!=null&&target.GetComponent<RerunPanelChrome>() is RerunPanelChrome parentChrome){float height=Mathf.Max(96,.03f/Mathf.Max(.000001f,target.lossyScale.x));float width=parentChrome.PanelSize.x;tab.Bounds=new Rect(-width/2,-height/2,width,height);tab.Root.GetComponent<RectTransform>().sizeDelta=tab.Bounds.size;tab.Root.transform.SetPositionAndRotation(target.TransformPoint(new Vector3(0,-parentChrome.PanelSize.y/2-height/2-8,0)),target.rotation);tab.Root.transform.localScale=target.lossyScale;for(int i=0;i<tab.Buttons.Count;i++){var button=tab.Buttons[i];if(i>=tab.Names.Length)continue;button.Rect=new Rect(-width/2+i*width/tab.Names.Length,-height/2,width/tab.Names.Length-8,height);button.Fill.rectTransform.anchoredPosition=button.Rect.center;button.Fill.rectTransform.sizeDelta=button.Rect.size;button.Label.rectTransform.anchoredPosition=button.Rect.center;button.Label.rectTransform.sizeDelta=button.Rect.size;button.Label.fontSize=Mathf.RoundToInt(20*height/96);button.Icon.gameObject.SetActive(false);}var parentCanvas=target.GetComponent<Canvas>();tab.Canvas.enabled=parentCanvas!=null&&parentCanvas.enabled&&PanelWindowController.AllowsContent(target);tab.Group.alpha=1;var window=target.GetComponent<PanelWindowController>();if(window!=null)window.FooterHeight=height+8;continue;}
                var area=tab.Area;PanelMotion.ResolveSlot(workspace,new Vector3((area.center.x-.5f)*1.6f,.35f+(.5f-area.y)*.9f-.018f,0),out var position,out var rotation);var animated=PanelMotion.Apply(tab.Root.transform,workspace,position,rotation,Mathf.Max(0,area.width*1.6f/Width*.94f),area.width>0&&area.height>0,0);tab.Canvas.enabled=animated.Visibility!=WorkspaceVisibility.Hidden;tab.Group.alpha=animated.Opacity;}
        }
        public bool TryGetViewRect(uint id,out Rect rect)=>rectangles.TryGetValue(id,out rect);
        public int HiddenViewCount=>hiddenViews.Count;
        public void RestoreViews(){hiddenViews.Clear();visibilityOverrides.Clear();Apply(blueprint,recording,representations);VisibilityChanged?.Invoke();}
        public void SetViewVisible(uint id,bool visible){
            if(!knownViews.Contains(id))throw new ArgumentOutOfRangeException(nameof(id));
            if(parsedLayout!=null){var candidate=new Dictionary<uint,bool>(visibilityOverrides){[id]=visible};try{parsedLayout.Resolve(activeTabs,candidate);}catch(System.IO.InvalidDataException error){budgetNotice=error.Message;Refresh();return;}}
            // Commit the view state before Open emits its notification.
            visibilityOverrides[id]=visible;if(visible)hiddenViews.Remove(id);else hiddenViews.Add(id);
            if(visible)ViewWindow(id)?.Open();
            Apply(blueprint,recording,representations);VisibilityChanged?.Invoke();
        }
        public void SetSourceVisible(uint id,bool visible){
            if(!(visible?hiddenSources.Remove(id):hiddenSources.Add(id)))return;
            // Source visibility does not close its view. A shared view and an
            // explicit user close must survive a source off/on cycle independently.
            bool hasPanel=false;
            foreach(var view in representations.Where(e=>ActionableEntityDescriptor.Contributes(e,id)).Select(e=>e.view_id).Distinct()){
                var window=ViewWindow(view);if(window==null)continue;hasPanel=true;
                window.SetSourceContentVisible(representations.Any(e=>e.view_id==view&&ActionableEntityDescriptor.SourceIds(e).Any(SourceVisible)));
            }
            if(visible)retiringSources.Remove(id);else if(hasPanel)retiringSources[id]=PresentationTime.Now+RerunTheme.PanelRevealSeconds;
            Refresh();VisibilityChanged?.Invoke();
        }
        public bool TutorialSourceControl(string path,out Transform frame,out Rect bounds,out uint id){frame=tree;bounds=default;id=0;var index=filtered.FindIndex(row=>row.Path==path);if(index<0)return false;if(index<offset||index>=offset+PageRows){offset=Mathf.Clamp(index,0,Mathf.Max(0,filtered.Count-PageRows));Refresh();}id=filtered[index].Id;bounds=SourceVisibilityRect(index-offset);return BrowserVisible&&filtered[index].Actionable;}
        void Refresh()
        {
            if(chrome==null||detail==null)return;
            void Page(RoundedPanelGraphic fill,Text label,Rect area,bool available){if(fill==null)return;fill.gameObject.SetActive(available);if(label!=null)label.gameObject.SetActive(available);fill.color=area.Contains(hoverPoint)?theme.hover:theme.title;}
            Page(previousViewFill,previousViews,CurrentPreviousViews,viewOffset>0);Page(nextViewFill,nextViews,CurrentNextViews,viewOffset+ViewPageSize<WindowViews.Count);
            Page(previousPageFill,previousPageLabel,CurrentPreviousPage,offset>0);Page(nextPageFill,nextPageLabel,CurrentNextPage,offset+PageRows<filtered.Count);

            chrome.Metadata.text=filtered.Count==0?"0 / 0":$"{offset+1}–{Math.Min(offset+PageRows,filtered.Count)} / {filtered.Count}";
            windowsLabel.gameObject.SetActive(WindowViews.Count>0);windowsDivider.gameObject.SetActive(WindowViews.Count>0);
            detail.gameObject.SetActive(DetailVisible);
            bool showCamera=CameraActionVisible;bool cameraLayoutChanged=selectedCamera.gameObject.activeSelf!=showCamera;selectedCamera.gameObject.SetActive(showCamera);int cameraSlot=layoutSlots.FindIndex(item=>item.Graphic==selectedCamera);if(cameraSlot>=0)layoutSlots[cameraSlot+1].Graphic.gameObject.SetActive(showCamera);if(cameraLayoutChanged){Relayout();return;}
            foreach(var slot in layoutSlots){string name=slot.Graphic.name;if(name=="Decrease class cap"||name=="Increase class cap"||slot.Graphic==capLabel)slot.Graphic.gameObject.SetActive(rateEnabled);}
            capMinus.gameObject.SetActive(rateEnabled);capPlus.gameObject.SetActive(rateEnabled);
            foreach(var graphic in new Graphic[]{splatDensityLabel,splatDegreeLabel,splatDensityMinus,splatDensityPlus,splatDegreeMinus,splatDegreePlus})graphic.gameObject.SetActive(splatControls);
            // Labels are siblings in the shared button template; hide them with their surfaces.
            foreach(var pair in new[]{(capMinus,rateEnabled),(capPlus,rateEnabled),(splatDensityMinus,splatControls),(splatDensityPlus,splatControls),(splatDegreeMinus,splatControls),(splatDegreePlus,splatControls)}){int at=layoutSlots.FindIndex(item=>item.Graphic==pair.Item1);if(at>=0&&at+1<layoutSlots.Count)layoutSlots[at+1].Graphic.gameObject.SetActive(pair.Item2);}
            chrome.SetState(treeHovered,false);
            for(int i=0;i<labels.Count;i++){
                var at=offset+i;var used=i<PageRows&&at<filtered.Count;labels[i].gameObject.SetActive(used);typeIcons[i].gameObject.SetActive(used);rowStatuses[i].gameObject.SetActive(false);visibilityIcons[i].gameObject.SetActive(false);rowFills[i].gameObject.SetActive(used);if(!used){rowBindings.Remove(i);continue;}var row=filtered[at];var binding=(row.Id,row.Key);if(!rowBindings.TryGetValue(i,out var priorBinding)||!priorBinding.Equals(binding)){rowBindings[i]=binding;ButtonActivationGuard.Rearm(rowFills[i]);if(hoverRow==i)HoverChanged?.Invoke(row.Key);}
                typeIcons[i].sprite=theme.Icon(row.Image?PanelIcon.Image:row.Chart?PanelIcon.Plot:row.Spatial?PanelIcon.Spatial:PanelIcon.Entities);labels[i].text=row.Label;labels[i].color=theme.text;
                var area=SourceRowRect(i);string status=row.Reason;
                rowStatuses[i].text=status;rowStatuses[i].color=Color.Lerp(theme.textSubdued,theme.text,.9f);rowStatuses[i].gameObject.SetActive(!string.IsNullOrEmpty(status));
                labels[i].rectTransform.anchoredPosition=new Vector2(area.x+112+(area.width-124)/2,area.y+(string.IsNullOrEmpty(status)?30:40));labels[i].rectTransform.sizeDelta=new Vector2(area.width-124,string.IsNullOrEmpty(status)?60:32);
                visibilityIcons[i].gameObject.SetActive(row.Actionable);visibilityIcons[i].sprite=theme.Icon(SourceVisible(row.Id)?PanelIcon.Visible:PanelIcon.Hidden);visibilityIcons[i].color=SourceVisible(row.Id)?theme.text:theme.textSubdued;
                rowFills[i].color=i==hoverRow?theme.hover:theme.title;
            }
            foreach(var button in viewButtons)if(button.Fill.gameObject.activeSelf){button.Icon.sprite=theme.Icon(WindowShown(button.Id)?PanelIcon.Visible:PanelIcon.Hidden);button.Fill.color=hoverView==knownViews.IndexOf(button.Id)?theme.hover:theme.title;bool minimized=ViewWindow(button.Id)?.Minimized??false;button.Icon.color=minimized?theme.warning:theme.text;button.Label.text=ShortName(viewNames[button.Id])+(minimized?UiLocalization.Text(" (minimized)"):"");}
            emptyList.gameObject.SetActive(filtered.Count==0);emptyList.text=UiLocalization.Text("No recorded entities.");detail.text=budgetNotice;
        }
        bool Hit(Transform surface,Rect bounds,bool visible,Ray ray,out float distance){distance=0;return visible&&surface.GetComponent<Canvas>().enabled&&PanelWindowController.AllowsContent(surface)&&new Plane(surface.forward,surface.position).Raycast(ray,out distance)&&distance>=0&&distance<=5&&bounds.Contains((Vector2)surface.InverseTransformPoint(ray.GetPoint(distance)));}
        bool TreeHit(Ray ray,out float distance)=>Hit(tree,CurrentBounds,BrowserVisible&&tree.GetComponent<CanvasGroup>().alpha>.8f,ray,out distance);
        public bool RaycastDistance(Ray ray,out float distance){distance=float.PositiveInfinity;if(tree!=null&&TreeHit(ray,out var hit))distance=hit;foreach(var tab in tabs.Values)if(Hit(tab.Root.transform,tab.Bounds,tab.Canvas.enabled&&tab.Group.alpha>.8f,ray,out hit)&&hit<distance)distance=hit;return !float.IsPositiveInfinity(distance);}
        public bool TryNearSurface(Vector3 tip,out Ray ray,out float distance)
        {
            var nearest=float.PositiveInfinity;Ray result=default;
            void Consider(Transform surface,Rect bounds,bool visible){if(!visible)return;var delta=Mathf.Abs(Vector3.Dot(tip-surface.position,surface.forward));if(delta>.06f||delta>=nearest||!bounds.Contains((Vector2)surface.InverseTransformPoint(tip)))return;nearest=delta;result=new Ray(tip-surface.forward*.1f,surface.forward);}
            if(tree!=null)Consider(tree,CurrentBounds,BrowserVisible&&tree.GetComponent<CanvasGroup>().alpha>.8f);
            foreach(var tab in tabs.Values)Consider(tab.Root.transform,tab.Bounds,tab.Canvas.enabled&&tab.Group.alpha>.8f);
            ray=result;distance=nearest;return !float.IsPositiveInfinity(nearest);
        }
        public bool NearSurface(Vector3 point){if(tree!=null&&Mathf.Abs(Vector3.Dot(point-tree.position,tree.forward))<.012f&&TreeHit(new Ray(point-tree.forward*.02f,tree.forward),out _))return true;return tabs.Values.Any(tab=>Mathf.Abs(Vector3.Dot(point-tab.Root.transform.position,tab.Root.transform.forward))<.012f&&Hit(tab.Root.transform,tab.Bounds,tab.Canvas.enabled&&tab.Group.alpha>.8f,new Ray(point-tab.Root.transform.forward*.02f,tab.Root.transform.forward),out _));}
        // Pointer actions retain a single capture owner. This pass combines the
        // independent eye and hand/controller hover targets after action routing.
        public void UpdateHover(IReadOnlyList<ControlHover.Pointer> pointers)
        {
            if (tree == null || chrome == null) return;
            var points = new List<Vector2>();
            var rows = new HashSet<int>();
            var views = new HashSet<int>();
            var tabHits = new Dictionary<uint, HashSet<int>>();
            foreach (var pointer in pointers)
            {
                if (!RaycastDistance(pointer.Ray, out var nearest) ||
                    nearest > pointer.Nearest + .0001f) continue;
                foreach (var tab in tabs.Values)
                {
                    if (!Hit(tab.Root.transform, tab.Bounds, tab.Canvas.enabled && tab.Group.alpha > .8f,
                            pointer.Ray, out var tabDistance) || Mathf.Abs(tabDistance - nearest) > .0001f)
                        continue;
                    var local = (Vector2)tab.Root.transform.InverseTransformPoint(pointer.Ray.GetPoint(tabDistance));
                    int index = tab.Buttons.FindIndex(button => button.Rect.Contains(local));
                    if (index < 0) continue;
                    if (!tabHits.TryGetValue(tab.Id, out var indexes))
                        tabHits[tab.Id] = indexes = new HashSet<int>();
                    indexes.Add(index);
                }
                if (!TreeHit(pointer.Ray, out var treeDistance) || Mathf.Abs(treeDistance - nearest) > .0001f)
                    continue;
                var point = (Vector2)tree.InverseTransformPoint(pointer.Ray.GetPoint(treeDistance));
                points.Add(point);
                for (int index = 0; index < Math.Min(PageRows, labels.Count); index++)
                    if (SourceRowRect(index).Contains(point)) rows.Add(index);
                foreach (var button in viewButtons)
                    if (button.Fill.gameObject.activeSelf && button.Rect.Contains(point))
                        views.Add(knownViews.IndexOf(button.Id));
            }

            int previous = hoverRow;
            hoverRow = rows.Count == 0 ? -1 : rows.Min();
            hoverView = views.Count == 0 ? -1 : views.Min();
            treeHovered = points.Count > 0;
            hoverPoint = treeHovered ? points[0] : new Vector2(float.PositiveInfinity, float.PositiveInfinity);
            if (hoverRow != previous)
                HoverChanged?.Invoke(hoverRow >= 0 && offset + hoverRow < filtered.Count
                    ? filtered[offset + hoverRow].Key : (PresentationKey?)null);
            Refresh();

            for (int index = 0; index < rowFills.Count; index++)
                if (rowFills[index].gameObject.activeSelf)
                    rowFills[index].color = rows.Contains(index) ? theme.hover : theme.title;
            foreach (var button in viewButtons)
                if (button.Fill.gameObject.activeSelf)
                    button.Fill.color = views.Contains(knownViews.IndexOf(button.Id)) ? theme.hover : theme.title;
            void Paint(RoundedPanelGraphic graphic, Rect area, Color idle)
            {
                if (graphic != null && graphic.gameObject.activeSelf)
                    graphic.color = points.Any(point => area.Contains(point)) ? theme.hover : idle;
            }
            Paint(previousViewFill, CurrentPreviousViews, theme.title);
            Paint(nextViewFill, CurrentNextViews, theme.title);
            Paint(previousPageFill, CurrentPreviousPage, theme.title);
            Paint(nextPageFill, CurrentNextPage, theme.title);
            Paint(capMinus, new Rect(browserDimensions.x/2-160,CapY,60,60), theme.panel);
            Paint(capPlus, new Rect(browserDimensions.x/2-92,CapY,60,60), theme.panel);
            Paint(splatDensityMinus, SplatDensityMinusBounds, theme.panel);
            Paint(splatDensityPlus, SplatDensityPlusBounds, theme.panel);
            Paint(splatDegreeMinus, SplatDegreeMinusBounds, theme.panel);
            Paint(splatDegreePlus, SplatDegreePlusBounds, theme.panel);
            foreach (var tab in tabs.Values)
                for (int index = 0; index < tab.Buttons.Count; index++)
                    tab.Buttons[index].Fill.color = index == ActiveTab(tab.Id) ? theme.selection :
                        tabHits.TryGetValue(tab.Id, out var hits) && hits.Contains(index) ? theme.hover : theme.title;
        }

        public void Pointer(Ray ray,bool pressed,bool held)
        {
            // A half-row move deliberately scrolls (even at a list boundary).
            // Smaller pinch motion keeps the release-click eligible.
            if(pendingSource.HasValue){if(held){if(new Plane(tree.forward,tree.position).Raycast(ray,out var dragDistance)){var point=(Vector2)tree.InverseTransformPoint(ray.GetPoint(dragDistance));sourceDragging|=Mathf.Abs(point.y-sourcePress.y)>=RowPitch*.5f;if(sourceDragging){offset=Mathf.Clamp(sourcePressOffset+Mathf.RoundToInt((point.y-sourcePress.y)/RowPitch),0,Math.Max(0,filtered.Count-PageRows));Refresh();}}}else{var id=pendingSource.Value;pendingSource=null;Captured=false;if(!sourceDragging&&TreeHit(ray,out var releaseDistance)){var releasePoint=(Vector2)tree.InverseTransformPoint(ray.GetPoint(releaseDistance));int releaseRow=filtered.FindIndex(item=>item.Id==id)-offset;if(pendingSourceActionable&&releaseRow>=0&&releaseRow<PageRows&&filtered[offset+releaseRow].Actionable&&Nullable.Equals(filtered[offset+releaseRow].Key,pendingSourceKey)&&SourceRowRect(releaseRow).Contains(releasePoint))SetSourceVisible(id,!SourceVisible(id));}}return;}
            var prior=hoverRow;hoverRow=hoverView=-1;treeHovered=false;
            if(!RaycastDistance(ray,out var nearest)){if(prior>=0)HoverChanged?.Invoke(null);Refresh();if(!held)Captured=false;return;}
            foreach(var tab in tabs.Values)if(tab.Names.Length>0&&Hit(tab.Root.transform,tab.Bounds,tab.Canvas.enabled&&tab.Group.alpha>.8f,ray,out var distance)&&Mathf.Abs(distance-nearest)<.0001f){var local=(Vector2)tab.Root.transform.InverseTransformPoint(ray.GetPoint(distance));var index=tab.Buttons.FindIndex(b=>b.Rect.Contains(local));for(int i=0;i<tab.Buttons.Count;i++)tab.Buttons[i].Fill.color=i==ActiveTab(tab.Id)?theme.selection:i==index?theme.hover:theme.title;if(held&&pressed&&index>=0){Captured=true;SetActiveTab(tab.Id,index);}else if(!held)Captured=false;return;}
            if(!TreeHit(ray,out var treeDistance))return;treeHovered=true;var p=(Vector2)tree.InverseTransformPoint(ray.GetPoint(treeDistance));hoverPoint=p;
            for(int i=0;i<viewButtons.Count;i++)if(viewButtons[i].Fill.gameObject.activeSelf&&viewButtons[i].Rect.Contains(p)){hoverView=knownViews.IndexOf(viewButtons[i].Id);break;}
            for(int i=0;i<Math.Min(PageRows,labels.Count);i++)if(SourceRowRect(i).Contains(p)){hoverRow=i;break;}
            if(rateEnabled){capMinus.color=new Rect(browserDimensions.x/2-160,CapY,60,60).Contains(p)?theme.hover:theme.panel;capPlus.color=new Rect(browserDimensions.x/2-92,CapY,60,60).Contains(p)?theme.hover:theme.panel;}
            if(splatControls){splatDensityMinus.color=SplatDensityMinusBounds.Contains(p)?theme.hover:theme.panel;splatDensityPlus.color=SplatDensityPlusBounds.Contains(p)?theme.hover:theme.panel;splatDegreeMinus.color=SplatDegreeMinusBounds.Contains(p)?theme.hover:theme.panel;splatDegreePlus.color=SplatDegreePlusBounds.Contains(p)?theme.hover:theme.panel;}
            if(hoverRow!=prior)HoverChanged?.Invoke(hoverRow>=0&&offset+hoverRow<filtered.Count?filtered[offset+hoverRow].Key:(PresentationKey?)null);Refresh();
            if(!held){Captured=false;return;}if(!pressed)return;Captured=true;
            if(splatControls){if(SplatDensityMinusBounds.Contains(p)){SplatDensityStepRequested?.Invoke(-1);return;}if(SplatDensityPlusBounds.Contains(p)){SplatDensityStepRequested?.Invoke(1);return;}if(SplatDegreeMinusBounds.Contains(p)){SplatDegreeStepRequested?.Invoke(-1);return;}if(SplatDegreePlusBounds.Contains(p)){SplatDegreeStepRequested?.Invoke(1);return;}}
            if(rateEnabled&&new Rect(browserDimensions.x/2-160,CapY,60,60).Contains(p)){RateStepRequested?.Invoke(-1);return;}
            if(rateEnabled&&new Rect(browserDimensions.x/2-92,CapY,60,60).Contains(p)){RateStepRequested?.Invoke(1);return;}

            if(viewOffset>0&&CurrentPreviousViews.Contains(p)){SetViewPage(viewOffset-ViewPageSize);return;}if(viewOffset+ViewPageSize<WindowViews.Count&&CurrentNextViews.Contains(p)){SetViewPage(viewOffset+ViewPageSize);return;}
            if(hoverView>=0&&hoverView<knownViews.Count){var id=knownViews[hoverView];if(ViewWindow(id)?.Minimized==true)ViewWindow(id).Open();else SetViewVisible(id,!WindowShown(id));return;}
            if(previousPageFill.gameObject.activeInHierarchy&&offset>0&&CurrentPreviousPage.Contains(p)){ScrollSources(-PageRows);return;}
            if(nextPageFill.gameObject.activeInHierarchy&&offset+PageRows<filtered.Count&&CurrentNextPage.Contains(p)){ScrollSources(PageRows);return;}
            if(selectedCamera.gameObject.activeSelf&&CurrentCamera.Contains(p)){CameraRequested?.Invoke(selected.Value);return;}
            if(hoverRow<0||offset+hoverRow>=filtered.Count)return;var row=filtered[offset+hoverRow];
            pendingSource=row.Id;pendingSourceKey=row.Key;pendingSourceActionable=row.Actionable;sourcePress=p;sourcePressOffset=offset;sourceDragging=false;
        }
        public void ScrollSources(int rows){offset=Mathf.Clamp(offset+rows,0,Math.Max(0,filtered.Count-PageRows));Refresh();}
        public bool ScrollAt(Ray ray,int rows){if(!TreeHit(ray,out _))return false;ScrollSources(rows);return true;}
        public void Release(){pendingSource=null;hoverPoint=new Vector2(float.PositiveInfinity,float.PositiveInfinity);Captured=false;hoverRow=hoverView=-1;treeHovered=false;Refresh();HoverChanged?.Invoke(null);}
        void OnDisable(){PanelWindowController.Changed-=WindowStateChanged;Release();}
    }
}
