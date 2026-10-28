using System;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// <summary>Twelve recycled 24px rows; source values are bounded plain-text previews, never TMP markup.</summary>
    public sealed class TablePanelRenderer:MonoBehaviour
    {
        const int Rows=12,Columns=5;const float Left=-344,Width=688,ColumnWidth=118,ClockWidth=98;
        public static readonly Vector2 PanelSize=new Vector2(720,620);
        public static readonly Rect PanelRect=new Rect(-360,-310,720,620);
        public static readonly Rect TimelineInputRect=new Rect(Left,214,180,60),StartInputRect=new Rect(Left+188,214,188,60),EndInputRect=new Rect(Left+384,214,188,60),RangeButtonRect=new Rect(Left+580,214,108,60);
        public static Rect FooterButtonRect(int index)=>new Rect(Left+index*98,-282,90,60);
        static readonly Rect DataRect=new Rect(Left,-134,Width,312);
        public uint ViewId=>descriptor?.ViewId??0;public bool Captured{get;private set;}public bool Interactive=>isActiveAndEnabled&&GetComponent<Canvas>().enabled&&GetComponent<CanvasGroup>().alpha>.8f;
        public string LastError{get;private set;}public TablePage Page{get;private set;}public ulong PendingRequest{get;private set;}public string Epoch=>descriptor?.Epoch;public string QueryTimeline=>(string)controls?["timeline"]??descriptor?.Timeline;public bool Pending=>pending;public bool RetryCanceledRequest{get;private set;}public int PoolCount=>Rows*Columns;public int VisibleRows=>Page?.Rows.Length??0;
        public event Action<ulong,string,JObject,JObject> PageRequested;public event Action<PresentationKey> SelectionRequested;
        TablePanel descriptor;RerunTheme theme;RerunPanelChrome chrome;TMP_FontAsset font;readonly TMP_Text[,] cells=new TMP_Text[Rows,Columns];readonly TMP_Text[] clocks=new TMP_Text[Rows],headers=new TMP_Text[Columns];
        TMP_Text detail;TMP_InputField timelineInput,startInput,endInput;Text fillLabel,autoLabel;JObject controls,sentControls,committedControls;int committedColumnOffset;bool pending;Action queued;uint? selectedSource;string selectedPath,selectedComponent;double nextAuto;long lastCursor=long.MinValue;int columnOffset;bool hover;long? sentAnchor;bool sentBefore;
        public void Initialize(RerunTheme colors,TMP_FontAsset textFont)
        {
            theme=colors;font=textFont;GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;GetComponent<RectTransform>().sizeDelta=PanelSize;
            chrome=gameObject.AddComponent<RerunPanelChrome>();chrome.Initialize(theme,PanelIcon.Filter,"Dataframe",PanelSize);
            MakeText("clock header","Time",new Rect(Left,154,ClockWidth,24),theme.textSubdued);
            for(int col=0;col<Columns;col++)headers[col]=MakeText("Table column","",new Rect(Left+ClockWidth+col*ColumnWidth,154,ColumnWidth-4,24),theme.text);
            for(int row=0;row<Rows;row++){
                float y=130-row*24;clocks[row]=MakeText("Recycled table clock","",new Rect(Left,y,ClockWidth-4,24),theme.textSubdued);
                for(int col=0;col<Columns;col++)cells[row,col]=MakeText("Recycled table cell","",new Rect(Left+ClockWidth+col*ColumnWidth,y,ColumnWidth-4,24),theme.text);
            }
            detail=MakeText("Table source provenance","No table page",new Rect(Left,-181,Width,28),theme.textSubdued);
            timelineInput=Input("Timeline",TimelineInputRect);timelineInput.onEndEdit.AddListener(value=>SetTimeline(value));
            startInput=Input("Start",StartInputRect);endInput=Input("End",EndInputRect);
            startInput.onEndEdit.AddListener(_=>ApplyRangeFields());endInput.onEndEdit.AddListener(_=>ApplyRangeFields());
            Button("Range",RangeButtonRect);
            string[] names={"Previous","Next","Columns <","Columns >","Latest-at","Auto-scroll","Not-null"};
            for(int i=0;i<names.Length;i++){var label=Button(names[i],FooterButtonRect(i));if(i==4)fillLabel=label;if(i==5)autoLabel=label;}
            Redraw();
        }
        TMP_Text MakeText(string name,string text,Rect rect,Color color){var go=new GameObject(name,typeof(RectTransform),typeof(CanvasRenderer),typeof(TextMeshProUGUI));go.transform.SetParent(transform,false);var value=go.GetComponent<TextMeshProUGUI>();value.font=font;value.fontSize=theme.Size(theme.smallSize);value.color=color;value.richText=false;value.textWrappingMode=TextWrappingModes.NoWrap;value.overflowMode=TextOverflowModes.Ellipsis;value.raycastTarget=false;value.rectTransform.anchoredPosition=rect.center;value.rectTransform.sizeDelta=rect.size;value.text=text;return value;}
        Text Button(string name,Rect rect){ControlHover.Bind(RerunPanelChrome.Surface(transform,name,rect,theme.title,theme.radiusChip),theme);var label=RerunPanelChrome.Label(transform,name,rect,theme,16);label.alignment=TextAnchor.MiddleCenter;return label;}
        TMP_InputField Input(string name,Rect rect){var go=new GameObject("Table "+name,typeof(RectTransform),typeof(CanvasRenderer),typeof(Image),typeof(TMP_InputField));go.transform.SetParent(transform,false);var rt=go.GetComponent<RectTransform>();rt.anchoredPosition=rect.center;rt.sizeDelta=rect.size;go.GetComponent<Image>().color=theme.dataWell;var input=go.GetComponent<TMP_InputField>();var label=MakeText(name,"",new Rect(-rect.width*.5f+4,-rect.height*.5f,rect.width-8,rect.height),theme.text);label.fontSize=18;label.transform.SetParent(go.transform,false);input.textViewport=rt;input.textComponent=label;input.characterLimit=name=="Timeline"?256:24;return input;}
        public void ApplyDescriptor(TablePanel value){bool changed=descriptor==null||descriptor.Epoch!=value.Epoch;bool clockChanged=descriptor!=null&&descriptor.Timeline!=value.Timeline;descriptor=value;timelineInput.interactable=startInput.interactable=endInput.interactable=!value.NavigationOnly;if(changed){LastError=null;Page=null;pending=false;RetryCanceledRequest=false;queued=null;columnOffset=0;selectedSource=null;committedControls=sentControls=null;committedColumnOffset=0;controls=new JObject{{"timeline",value.Query["timeline"]?.DeepClone()},{"range",value.Query["range"]?.DeepClone()},{"not_null",value.Query["not_null"]?.DeepClone()},{"latest_at",value.Query["latest_at"]?.DeepClone()},{"auto_scroll",value.Query["auto_scroll"]?.DeepClone()},{"select",null},{"entity_order",new JArray()}};timelineInput.SetTextWithoutNotify(value.Timeline);UpdateRangeFields();Request(null,false,false);}else if(clockChanged&&controls?["timeline"]?.Type==JTokenType.Null){controls["range"]=JValue.CreateNull();columnOffset=0;timelineInput.SetTextWithoutNotify(value.Timeline);UpdateRangeFields();Request(null,false,false);}Redraw();}
        public void SetRequestSequence(ulong previous){if(pending)throw new InvalidOperationException("Cannot reseed an active table request");PendingRequest=Math.Max(PendingRequest,previous);}
        public bool Apply(TablePage value){if(descriptor==null||value.ViewId!=ViewId||value.Epoch!=Epoch||value.RequestId!=PendingRequest)return false;LastError=null;Page=value;pending=false;columnOffset=value.ColumnOffset;committedColumnOffset=value.ColumnOffset;committedControls=(JObject)(sentControls??controls).DeepClone();Redraw();var next=queued;queued=null;next?.Invoke();return true;}
        public void Fail(ulong request,string error){if(request!=PendingRequest)return;LastError=error;pending=false;if(queued==null){controls=(JObject)(committedControls??sentControls??controls).DeepClone();columnOffset=committedColumnOffset;timelineInput.SetTextWithoutNotify((string)controls["timeline"]??descriptor.Timeline);UpdateRangeFields();}Redraw();var next=queued;queued=null;next?.Invoke();}
        public void Request(long? anchor,bool before,bool manual=true){if(descriptor==null)return;if(manual&&controls!=null)controls["auto_scroll"]=false;Action send=()=>{if(descriptor==null)return;LastError=null;RetryCanceledRequest=false;sentAnchor=anchor;sentBefore=before;pending=true;PendingRequest=checked(PendingRequest+1);var window=new JObject{{"anchor",anchor.HasValue?new JValue(anchor.Value):JValue.CreateNull()},{"direction",before?"before":"after"},{"rows",Rows},{"column_offset",columnOffset},{"columns",Columns}};sentControls=(JObject)controls.DeepClone();PageRequested?.Invoke(PendingRequest,Epoch,window,(JObject)sentControls.DeepClone());chrome.Metadata.text="Loading table window…";};if(pending){queued=send;return;}send();}
        public void CancelRequest(ulong request){if(request!=PendingRequest)return;pending=false;RetryCanceledRequest=true;Redraw();}
        public void ResumeCanceledRequest(){if(!RetryCanceledRequest||descriptor==null)return;RetryCanceledRequest=false;var next=queued;queued=null;if(next!=null)next();else Request(sentAnchor,sentBefore,false);}
        public void PageBy(int direction){if(Page==null)return;if(direction<0&&Page.HasBefore)Request(Page.Previous,true);if(direction>0&&Page.HasAfter)Request(Page.Next,false);}
        public void ScrollColumns(int direction){if(Page==null)return;int next=Mathf.Clamp(columnOffset+direction*Columns,0,Mathf.Max(0,Page.ColumnCount-1));if(next==columnOffset)return;columnOffset=next;Request(Page.Rows.FirstOrDefault()?.Time is long time&&time!=long.MinValue?time-1:(long?)null,false);}
        public void SetTimeline(string value){if(descriptor?.NavigationOnly==true||controls==null||string.IsNullOrEmpty(value)||System.Text.Encoding.UTF8.GetByteCount(value)>256)return;controls["timeline"]=value;controls["range"]=JValue.CreateNull();UpdateRangeFields();columnOffset=0;Request(null,false);}
        public void SetRange(long? start,long? end){if(descriptor?.NavigationOnly==true||controls==null||start.HasValue!=end.HasValue||start>end)return;controls["range"]=start.HasValue?new JArray(start.Value,end.Value):JValue.CreateNull();UpdateRangeFields();Request(null,false);}
        void ApplyRangeFields(){if(startInput.text.Length==0&&endInput.text.Length==0){SetRange(null,null);return;}if(long.TryParse(startInput.text,NumberStyles.Integer,CultureInfo.InvariantCulture,out var start)&&long.TryParse(endInput.text,NumberStyles.Integer,CultureInfo.InvariantCulture,out var end)&&start<=end)SetRange(start,end);else chrome.Metadata.text="Range needs ordered exact i64 clocks";}
        void UpdateRangeFields(){var range=controls?["range"]as JArray;startInput.SetTextWithoutNotify(range?[0]?.ToString()??"");endInput.SetTextWithoutNotify(range?[1]?.ToString()??"");}
        public void SetLatestAt(bool enabled){if(controls==null)return;controls["latest_at"]=enabled;Request(null,false);}
        public void SetAutoScroll(bool enabled){if(descriptor?.NavigationOnly==true||controls==null)return;controls["auto_scroll"]=enabled;lastCursor=long.MinValue;if(enabled)AutoCursor(descriptor.Cursor);Redraw();}
        public void SetNotNull(string path,string component){if(controls==null)return;controls["not_null"]=path==null?JValue.CreateNull():new JObject{{"entity_path",path},{"component",component}};Request(null,false);}
        public void AutoCursor(long cursor){if(descriptor?.NavigationOnly==true||controls==null||(bool?)controls["auto_scroll"]!=true||cursor==lastCursor||Time.unscaledTimeAsDouble<nextAuto||!Interactive)return;nextAuto=Time.unscaledTimeAsDouble+.2;lastCursor=cursor;Request(cursor==long.MaxValue?(long?)null:cursor+1,true,false);}
        public void RefreshSourceVisibility(Func<uint,bool> visible){sourceVisible=visible;Redraw();}Func<uint,bool> sourceVisible=_=>true;
        void Redraw(){if(chrome==null)return;for(int col=0;col<Columns;col++){bool active=Page!=null&&col<Page.Columns.Length;headers[col].text=active?ShortColumn(Page.Columns[col]):"";}
            for(int row=0;row<Rows;row++){bool active=Page!=null&&row<Page.Rows.Length;clocks[row].text=active?(Page.Rows[row].Time?.ToString(CultureInfo.InvariantCulture)??"static"):"";for(int col=0;col<Columns;col++){bool present=active&&col<Page.Columns.Length;var cell=present?Page.Rows[row].Cells[col]:null;bool show=present&&(!Page.Columns[col].EntityIndex.HasValue||sourceVisible(Page.Columns[col].EntityIndex.Value));cells[row,col].text=!show?"":cell.Null?"—":cell.Text+(cell.Truncated?"…":"");cells[row,col].color=cell!=null&&cell.Null?theme.textSubdued:theme.text;}}
            fillLabel.text="Latest-at "+((bool?)controls?["latest_at"]==true?"on":"off");autoLabel.text=descriptor?.NavigationOnly==true?"Static source":"Auto "+((bool?)controls?["auto_scroll"]==true?"on":"off");if(!pending)chrome.Metadata.text=LastError??(Page==null?"Awaiting bounded source window":Page.Timeline+" · "+Page.Rows.Length+" rows · columns "+(Page.ColumnOffset+1)+"–"+(Page.ColumnOffset+Page.Columns.Length)+" / "+Page.ColumnCount+(Page.Diagnostic==null?"":" · "+Page.Diagnostic));}
        static string ShortColumn(TablePage.Column column)=>column.EntityPath==null?column.Timeline:column.EntityPath+" · "+column.Component;
        public TMP_Text CellGraphic(int row,int column)=>cells[row,column];
        public bool RaycastDistance(Ray ray,out float distance){distance=0;return Interactive&&new Plane(transform.forward,transform.position).Raycast(ray,out distance)&&distance>=0&&distance<=5&&PanelRect.Contains((Vector2)transform.InverseTransformPoint(ray.GetPoint(distance)));}
        public bool TryNearSurface(Vector3 tip,out Ray ray,out float distance){distance=Mathf.Abs(Vector3.Dot(tip-transform.position,transform.forward));ray=new Ray(tip-transform.forward*.1f,transform.forward);return Interactive&&distance<=.012f&&PanelRect.Contains((Vector2)transform.InverseTransformPoint(tip));}
        public bool NearSurface(Vector3 tip)=>TryNearSurface(tip,out _,out _);
        public void Pointer(Ray ray,bool pressed,bool held){bool hit=RaycastDistance(ray,out var distance);hover=hit;chrome.SetState(hit,false);if(!held){Captured=false;return;}if(!pressed||!hit)return;Captured=true;var p=(Vector2)transform.InverseTransformPoint(ray.GetPoint(distance));int button=-1;for(int i=0;i<7;i++)if(FooterButtonRect(i).Contains(p)){button=i;break;}if(button>=0){switch(button){case 0:PageBy(-1);break;case 1:PageBy(1);break;case 2:ScrollColumns(-1);break;case 3:ScrollColumns(1);break;case 4:SetLatestAt((bool?)controls?["latest_at"]!=true);break;case 5:SetAutoScroll((bool?)controls?["auto_scroll"]!=true);break;case 6:if(controls?["not_null"]?.Type!=JTokenType.Null)SetNotNull(null,null);else if(selectedPath!=null)SetNotNull(selectedPath,selectedComponent);break;}}
            else if(descriptor?.NavigationOnly!=true&&TimelineInputRect.Contains(p))timelineInput.ActivateInputField();else if(descriptor?.NavigationOnly!=true&&StartInputRect.Contains(p))startInput.ActivateInputField();else if(descriptor?.NavigationOnly!=true&&EndInputRect.Contains(p))endInput.ActivateInputField();else if(descriptor?.NavigationOnly!=true&&RangeButtonRect.Contains(p))ApplyRangeFields();
            else if(Page!=null&&DataRect.Contains(p)){int col=(int)((p.x-Left-ClockWidth)/ColumnWidth),row=p.y>=154?-1:Mathf.FloorToInt((154-p.y)/24);if(p.x>=Left+ClockWidth&&col>=0&&col<Page.Columns.Length){var column=Page.Columns[col];if(column.EntityIndex.HasValue&&sourceVisible(column.EntityIndex.Value)){selectedSource=column.EntityIndex;selectedPath=column.EntityPath;selectedComponent=column.Component;SelectionRequested?.Invoke(new PresentationKey(ViewId,column.EntityIndex.Value));if(row>=0&&row<Page.Rows.Length){var cell=Page.Rows[row].Cells[col];detail.text=column.EntityPath+" · "+column.Datatype+" · "+cell.Instances+" instances · "+(cell.DerivedClear?"SDK-derived clear · no original component row":"source ")+(cell.SourceTime?.ToString()??"static")+" · "+cell.SourceRowId+" · "+cell.Text;}else detail.text=column.EntityPath+" · "+column.Component+" · "+column.Datatype;}}}
        }
        void Update(){if(!hover||!Interactive)return;var mouse=Mouse.current;if(mouse==null)return;float scroll=mouse.scroll.ReadValue().y;if(Mathf.Abs(scroll)>.01f)PageBy(scroll>0?-1:1);}
        public void Release(){Captured=false;hover=false;chrome?.SetState(false,false);}void OnDisable(){Release();queued=null;}
    }
}
