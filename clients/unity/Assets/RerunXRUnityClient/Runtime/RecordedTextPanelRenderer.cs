using System;
using System.Collections.Generic;
using RerunXR.Client;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// <summary>Shared bounded TMP row pool for documents and recorded log pages.
    /// The owner wires requests through the existing single-reader session and
    /// routes pointer input alongside the plot/browser panels.</summary>
    public sealed class RecordedTextPanelRenderer:MonoBehaviour
    {
        public uint ViewId{get;private set;}public bool Captured{get;private set;}
        public bool Interactive=>isActiveAndEnabled&&gameObject.activeInHierarchy&&GetComponent<Canvas>().enabled&&GetComponent<CanvasGroup>().alpha>.8f;
        public bool LogMode=>logs;public RecordedLogPage Page=>page;public int RowOffset=>rows.First;public string SourceDocument=>documentText;public TMP_Text GraphicAt(int slot)=>texts[slot];
        public int PoolCount=>texts.Count;public int VisibleRows{get;private set;}
        public string Search{get;private set;}="";public string Severity{get;private set;}="ALL";
        public bool RequestInFlight{get;private set;}public bool RetryCanceledRequest{get;private set;}
        public ulong PendingRequest{get;private set;}public event Action<ulong,string,string,RecordedLogRow,bool> PageRequested;
        public event Action<PresentationKey> SelectionRequested;
        readonly RecycledRows rows=new RecycledRows(14);readonly List<TMP_Text> texts=new List<TMP_Text>();
        readonly List<RoundedPanelGraphic> controls=new List<RoundedPanelGraphic>();
        readonly string[] severities={"ALL","CRITICAL","ERROR","WARN","INFO","DEBUG","TRACE"};
        RerunPanelChrome chrome;RerunTheme theme;TMP_FontAsset font;RecordedLogPage page;string[] document=Array.Empty<string>();bool logs;
        TMP_InputField searchField;DocumentCollection documents;string documentText,documentType;bool detailMode;RecordedLogRow detailRow;Text thirdControl;
        public void Initialize(uint viewId,string title,bool logMode,RerunTheme colors,TMP_FontAsset textFont,ulong requestSequence=0)
        {
            PendingRequest=requestSequence;ViewId=viewId;theme=colors;font=textFont;logs=logMode;
            GetComponent<RectTransform>().sizeDelta=new Vector2(720,420);
            chrome=gameObject.AddComponent<RerunPanelChrome>();chrome.Initialize(theme,logMode?PanelIcon.Filter:PanelIcon.Entities,title,new Vector2(720,420));
            for(int i=0;i<rows.Capacity;i++){
                var go=new GameObject("Recycled recorded text row",typeof(RectTransform),typeof(CanvasRenderer),typeof(TextMeshProUGUI));go.transform.SetParent(transform,false);
                var text=go.GetComponent<TextMeshProUGUI>();text.font=font;text.fontSize=theme.Size(theme.smallSize);text.color=theme.text;text.raycastTarget=false;text.textWrappingMode=TextWrappingModes.NoWrap;text.overflowMode=TextOverflowModes.Ellipsis;
                text.rectTransform.anchoredPosition=new Vector2(0,145-i*24);text.rectTransform.sizeDelta=new Vector2(688,24);texts.Add(text);
            }
            for(int i=0;i<4;i++)controls.Add(RerunPanelChrome.Surface(transform,"Recorded text control",new Rect(-344+i*172,-204,164,24),theme.title,theme.radiusChip));
            RerunPanelChrome.Label(transform,"Previous",new Rect(-338,-202,150,20),theme,theme.Size(theme.smallSize));
            RerunPanelChrome.Label(transform,"Next",new Rect(-166,-202,150,20),theme,theme.Size(theme.smallSize));
            thirdControl=RerunPanelChrome.Label(transform,logMode?"Severity":"Page up",new Rect(6,-202,150,20),theme,theme.Size(theme.smallSize));
            RerunPanelChrome.Label(transform,logMode?"Search":"Page down",new Rect(178,-202,150,20),theme,theme.Size(theme.smallSize));
            if(logMode){
                var go=new GameObject("Recorded log search",typeof(RectTransform),typeof(CanvasRenderer),typeof(Image),typeof(TMP_InputField));go.transform.SetParent(transform,false);go.GetComponent<Image>().color=theme.dataWell;
                var rt=go.GetComponent<RectTransform>();rt.anchoredPosition=new Vector2(0,174);rt.sizeDelta=new Vector2(688,24);searchField=go.GetComponent<TMP_InputField>();
                var input=new GameObject("Search text",typeof(RectTransform),typeof(CanvasRenderer),typeof(TextMeshProUGUI));input.transform.SetParent(go.transform,false);var text=input.GetComponent<TextMeshProUGUI>();text.font=font;text.fontSize=theme.Size(theme.smallSize);text.color=theme.text;text.rectTransform.sizeDelta=new Vector2(676,24);text.textWrappingMode=TextWrappingModes.NoWrap;
                searchField.textViewport=rt;searchField.textComponent=text;searchField.characterLimit=256;searchField.onEndEdit.AddListener(SetSearch);
            }
            Redraw();
        }
        public void SetSearch(string value){value=RecordedPanelText.Bounded(value,256);if(Search==value)return;Search=value;if(searchField!=null)searchField.SetTextWithoutNotify(value);Request(null,false);}
        public void Request(RecordedLogRow token,bool before){if(!logs)return;PendingRequest=checked(PendingRequest+1);RequestInFlight=true;RetryCanceledRequest=false;PageRequested?.Invoke(PendingRequest,Severity,Search,token,before);}
        public bool Apply(RecordedLogPage value){if(!logs||value.ViewId!=ViewId||value.RequestId!=PendingRequest)return false;RequestInFlight=false;RetryCanceledRequest=false;page=value;if(!detailMode){rows.SetCount(page.Rows.Length);rows.Scroll(-int.MaxValue);}Redraw();return true;}
        public void FinishRequest(ulong request,bool retry)
        {if(request!=PendingRequest)return;RequestInFlight=false;RetryCanceledRequest=retry;}
        public void ShowDiagnostic(string text){documents=null;documentText=text;document=DocumentLines.Build(text,false);rows.SetCount(document.Length);Redraw();chrome.Metadata.text="Source diagnostic";}
        public void ClearDocument(){documents=null;documentText=null;document=Array.Empty<string>();rows.SetCount(0);Redraw();chrome.Metadata.text="No document at cursor";}
        public void Apply(RecordedDocument value){if(logs)return;documents=null;if(documentText==value.Text&&documentType==value.MediaType)return;documentText=value.Text;documentType=value.MediaType;document=DocumentLines.Build(value.Text,value.MediaType=="text/markdown");rows.SetCount(document.Length);Redraw();chrome.Metadata.text=value.EntityPath+(value.Truncated?" · truncated":"");}
        public void ApplyDocuments(IEnumerable<DocumentSource> sources){if(logs)return;var value=new DocumentCollection(sources);if(documents!=null&&documentText==value.Text&&documents.SourceIds.Length==value.SourceIds.Length){bool same=true;for(int i=0;i<value.SourceIds.Length;i++)same&=documents.SourceIds[i]==value.SourceIds[i]&&documents.Rows[i]==value.Rows[i];if(same)return;}documents=value;documentText=value.Text;documentType="recorded multi-source documents";document=value.Rows;rows.SetCount(document.Length);Redraw();chrome.Metadata.text=value.SourceCount+" source documents"+(value.TruncatedSources>0?" · "+value.TruncatedSources+" truncated":"");}
        void Redraw(){
            VisibleRows=0;for(int slot=0;slot<texts.Count;slot++){
                int index=rows.SourceIndex(slot);var text=texts[slot];bool active=index>=0;text.gameObject.SetActive(active);if(!active)continue;VisibleRows++;
                if(logs&&!detailMode){var row=page.Rows[index];text.richText=false;text.text=row.Level+"  "+row.EntityPath+"  "+row.Text.Replace('\n',' ');text.color=row.Rgba==null?LevelColor(row.Level):new Color32(row.Rgba[0],row.Rgba[1],row.Rgba[2],row.Rgba[3]);}
                else{text.richText=true;text.text=document[index];text.color=theme.text;}
            }
            if(detailMode)chrome.Metadata.text=detailRow.Level+" · "+detailRow.EntityPath+" · "+detailRow.Time;
            else if(logs)chrome.Metadata.text=Severity+" · "+(page==null?"waiting":page.Rows.Length+" recorded rows")+(Search.Length==0?"":" · "+Search);
        }
        Color LevelColor(string value)=>value=="ERROR"||value=="CRITICAL"?new Color(1,.35f,.3f):value=="WARN"?new Color(1,.75f,.3f):value=="DEBUG"||value=="TRACE"?theme.textSubdued:theme.text;
        public bool RaycastDistance(Ray ray,out float distance){distance=0;return Interactive&&new Plane(transform.forward,transform.position).Raycast(ray,out distance)&&distance>=0&&distance<=5&&new Rect(-360,-210,720,420).Contains((Vector2)transform.InverseTransformPoint(ray.GetPoint(distance)));}
        public bool TryNearSurface(Vector3 tip,out Ray ray,out float distance){distance=Mathf.Abs(Vector3.Dot(tip-transform.position,transform.forward));ray=new Ray(tip-transform.forward*.1f,transform.forward);return Interactive&&distance<=.012f&&new Rect(-360,-210,720,420).Contains((Vector2)transform.InverseTransformPoint(tip));}
        public bool NearSurface(Vector3 tip)=>TryNearSurface(tip,out _,out _);
        public void Pointer(Ray ray,bool pressed,bool held){
            bool hit=RaycastDistance(ray,out var distance);chrome.SetState(hit,false);if(!held){Captured=false;return;}if(!pressed||!hit)return;Captured=true;
            var local=(Vector2)transform.InverseTransformPoint(ray.GetPoint(distance));
            if(local.y<-178){int control=Mathf.Clamp((int)((local.x+344)/172),0,3);
                if(control==0){if(rows.First>0){rows.Scroll(-rows.Capacity);Redraw();}else if(logs&&!detailMode&&page!=null&&page.HasBefore&&page.Rows.Length>0)Request(page.Rows[0],true);}
                else if(control==1){if(rows.First+rows.Capacity<rows.Count){rows.Scroll(rows.Capacity);Redraw();}else if(logs&&!detailMode&&page!=null&&page.HasAfter&&page.Rows.Length>0)Request(page.Rows[page.Rows.Length-1],false);}
                else if(control==2){if(detailMode){detailMode=false;rows.SetCount(page?.Rows.Length??0);rows.Scroll(-int.MaxValue);thirdControl.text="Severity";Redraw();}else if(logs){Severity=severities[(Array.IndexOf(severities,Severity)+1)%severities.Length];Request(null,false);}else{rows.Scroll(-rows.Capacity);Redraw();}}
                else if(logs)searchField.ActivateInputField();else{rows.Scroll(rows.Capacity);Redraw();}
            }else if(logs&&!detailMode&&page!=null){int slot=(int)((157-local.y)/24);if(slot>=0&&slot<rows.Capacity){int index=rows.SourceIndex(slot);if(index>=0){detailRow=page.Rows[index];SelectionRequested?.Invoke(new PresentationKey(ViewId,detailRow.EntityIndex));document=DocumentLines.Build(detailRow.Text,false);detailMode=true;rows.SetCount(document.Length);rows.Scroll(-int.MaxValue);thirdControl.text="Back to logs";Redraw();}}}
            else if(!logs&&documents!=null){int slot=(int)((157-local.y)/24);if(slot>=0&&slot<rows.Capacity){int index=rows.SourceIndex(slot);if(index>=0)SelectionRequested?.Invoke(new PresentationKey(ViewId,documents.SourceIds[index]));}}
        }
        public void Release(){Captured=false;chrome?.SetState(false,false);}
        void OnDisable(){Release();}
    }
}
