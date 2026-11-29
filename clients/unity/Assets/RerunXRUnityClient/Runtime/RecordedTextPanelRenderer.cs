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
        public static readonly Vector2 PanelSize=RerunPanelChrome.SizeForContent(new Vector2(720,540),250);
        public static readonly Rect PanelRect=RerunPanelChrome.Bounds(PanelSize);
        public static readonly Rect SearchRect=new Rect(-344,190,688,60);
        public static Rect FooterButtonRect(int index)=>new Rect(-344+index*174,-252,166,60);
        public uint ViewId{get;private set;}public bool Captured{get;private set;}
        public bool Interactive=>isActiveAndEnabled&&gameObject.activeInHierarchy&&GetComponent<Canvas>().enabled&&GetComponent<CanvasGroup>().alpha>.8f;
        public bool IsReadme {get;private set;}
        public bool OverviewCandidate=>IsReadme||(!logs&&((chrome?.Title?.text??" ")+" "+(chrome?.Metadata?.text??" ")).ToLowerInvariant().Contains("description"));
        public void PresentOverview(){if(IsReadme||documentText==null)return;SetDocumentMode(true);Redraw();}

        public bool LogMode=>logs;public RecordedLogPage Page=>page;public int RowOffset=>rows.First;public string SourceDocument=>documentText;public TMP_Text GraphicAt(int slot)=>texts[slot];
        public int PoolCount=>texts.Count;public int VisibleRows{get;private set;}
        public string Search{get;private set;}="";public string Severity{get;private set;}="ALL";
        public bool RequestInFlight{get;private set;}public bool RetryCanceledRequest{get;private set;}
        public ulong PendingRequest{get;private set;}public event Action<ulong,string,string,RecordedLogRow,bool> PageRequested;
        public event Action<PresentationKey> SelectionRequested;
        RecycledRows rows=new RecycledRows(14);readonly List<TMP_Text> texts=new List<TMP_Text>();
        readonly List<RoundedPanelGraphic> controls=new List<RoundedPanelGraphic>();
        readonly string[] severities={"ALL","CRITICAL","ERROR","WARN","INFO","DEBUG","TRACE"};
        IllustratedDocument illustrated;readonly List<Text> footerCaptions=new List<Text>();
        RerunPanelChrome chrome;RerunTheme theme;TMP_FontAsset font;RecordedLogPage page;string[] document=Array.Empty<string>();bool logs;
        TMP_InputField searchField;DocumentCollection documents;string documentText,documentType;bool detailMode;RecordedLogRow detailRow;Text thirdControl;
        public void Initialize(uint viewId,string title,bool logMode,RerunTheme colors,TMP_FontAsset textFont,ulong requestSequence=0)
        {
            rows=new RecycledRows(logMode?14:10);PendingRequest=requestSequence;ViewId=viewId;theme=colors;font=textFont;logs=logMode;
            GetComponent<RectTransform>().sizeDelta=PanelSize;
            chrome=gameObject.AddComponent<RerunPanelChrome>();chrome.Initialize(theme,logMode?PanelIcon.Filter:PanelIcon.Entities,title,PanelSize);
            for(int i=0;i<rows.Capacity;i++){
                var go=new GameObject("Recycled recorded text row",typeof(RectTransform),typeof(CanvasRenderer),typeof(TextMeshProUGUI));go.transform.SetParent(transform,false);
                var text=go.GetComponent<TextMeshProUGUI>();text.font=font;text.fontSize=logMode?theme.Size(theme.smallSize):22;text.color=theme.text;text.raycastTarget=false;text.textWrappingMode=TextWrappingModes.NoWrap;text.overflowMode=TextOverflowModes.Ellipsis;
                text.rectTransform.anchoredPosition=new Vector2(0,145-i*(logMode?24:32));text.rectTransform.sizeDelta=new Vector2(688,logMode?24:32);texts.Add(text);
            }
            for(int i=0;i<4;i++)controls.Add(UiButton.Surface(transform,"Recorded text control",FooterButtonRect(i),theme));
            footerCaptions.Add(RerunPanelChrome.Label(transform,UiLocalization.Text("Previous"),FooterButtonRect(0),theme,18));
            footerCaptions.Add(RerunPanelChrome.Label(transform,UiLocalization.Text("Next"),FooterButtonRect(1),theme,18));
            thirdControl=RerunPanelChrome.Label(transform,logMode?UiLocalization.Text("Severity"):UiLocalization.Text("Page up"),FooterButtonRect(2),theme,18);
            footerCaptions.Add(RerunPanelChrome.Label(transform,logMode?UiLocalization.Text("Search"):UiLocalization.Text("Page down"),FooterButtonRect(3),theme,18));
            if(logMode){
                var go=new GameObject("Recorded log search",typeof(RectTransform),typeof(CanvasRenderer),typeof(Image),typeof(TMP_InputField));go.transform.SetParent(transform,false);go.GetComponent<Image>().color=theme.dataWell;
                var rt=go.GetComponent<RectTransform>();rt.anchoredPosition=SearchRect.center;rt.sizeDelta=SearchRect.size;searchField=go.GetComponent<TMP_InputField>();
                var input=new GameObject("Search text",typeof(RectTransform),typeof(CanvasRenderer),typeof(TextMeshProUGUI));input.transform.SetParent(go.transform,false);var text=input.GetComponent<TextMeshProUGUI>();text.font=font;text.fontSize=18;text.color=theme.text;text.rectTransform.sizeDelta=new Vector2(676,60);text.textWrappingMode=TextWrappingModes.NoWrap;
                searchField.textViewport=rt;searchField.textComponent=text;searchField.characterLimit=256;searchField.onEndEdit.AddListener(SetSearch);
            }
            Redraw();
        }
        public void SetSearch(string value){value=RecordedPanelText.Bounded(value,256);if(Search==value)return;Search=value;if(searchField!=null)searchField.SetTextWithoutNotify(value);Request(null,false);}
        public void Request(RecordedLogRow token,bool before){if(!logs)return;PendingRequest=checked(PendingRequest+1);RequestInFlight=true;RetryCanceledRequest=false;PageRequested?.Invoke(PendingRequest,Severity,Search,token,before);}
        public bool Apply(RecordedLogPage value){if(!logs||value.ViewId!=ViewId||value.RequestId!=PendingRequest)return false;RequestInFlight=false;RetryCanceledRequest=false;page=value;if(!detailMode){rows.SetCount(page.Rows.Length);rows.Scroll(-int.MaxValue);}Redraw();return true;}
        public void FinishRequest(ulong request,bool retry)
        {if(request!=PendingRequest)return;RequestInFlight=false;RetryCanceledRequest=retry;}
        void SetDocumentMode(bool readme){IsReadme=readme;rows=new RecycledRows(readme?7:10);if(!readme)GetComponent<ReadmeMediaPreview>()?.SetDocument("");}
        public void ShowDiagnostic(string text){SetDocumentMode(false);documents=null;documentText=text;document=DocumentLines.Build(text,false);rows.SetCount(document.Length);Redraw();chrome.Metadata.text=UiLocalization.Text("Source diagnostic");}
        public void ClearDocument(){SetDocumentMode(false);documents=null;documentText=null;document=Array.Empty<string>();rows.SetCount(0);Redraw();chrome.Metadata.text=UiLocalization.Text("No document at cursor");}
        string WrapDocument(string value)
        {
            var result=new System.Text.StringBuilder();
            foreach(var line in value.Split('\n')){int column=0;foreach(var word in line.Split(' ')){if(column+word.Length>(IsReadme?40:54)&&column>0){result.Append('\n');column=0;}if(column>0){result.Append(' ');column++;}result.Append(word);column+=word.Length;}result.Append('\n');}return result.ToString();
        }
        public void Apply(RecordedDocument value){if(logs)return;bool readme=(value.EntityPath??"").IndexOf("readme",StringComparison.OrdinalIgnoreCase)>=0;if(documentText==value.Text&&documentType==value.MediaType&&IsReadme==readme)return;SetDocumentMode(readme);documents=null;documentText=value.Text;documentType=value.MediaType;GetComponent<ReadmeMediaPreview>()?.SetDocument("");
            document=DocumentLines.Build(WrapDocument(IsReadme?value.Text:value.Text),value.MediaType=="text/markdown");rows.SetCount(document.Length);Redraw();chrome.Metadata.text=value.EntityPath+(value.Truncated?UiLocalization.Text(" · truncated"):"");}
        public void ApplyDocuments(IEnumerable<DocumentSource> sources){if(logs)return;var value=new DocumentCollection(sources);if(documents!=null&&documentText==value.Text&&documents.SourceIds.Length==value.SourceIds.Length){bool same=true;for(int i=0;i<value.SourceIds.Length;i++)same&=documents.SourceIds[i]==value.SourceIds[i]&&documents.Rows[i]==value.Rows[i];if(same)return;}if(IsReadme)SetDocumentMode(false);documents=value;documentText=value.Text;documentType="recorded multi-source documents";document=value.Rows;rows.SetCount(document.Length);Redraw();chrome.Metadata.text=value.SourceCount+UiLocalization.Text(" source documents")+(value.TruncatedSources>0?" · "+value.TruncatedSources+UiLocalization.Text(" truncated"):"");}
        void BackToLogs(){detailMode=false;rows.SetCount(page?.Rows.Length??0);rows.Scroll(-int.MaxValue);thirdControl.text=UiLocalization.Text("Severity");Redraw();}
        void Redraw(){
            chrome.GetComponent<PanelWindowController>().SetBackAction(detailMode?(Action)BackToLogs:null);
            foreach(var control in controls)control.gameObject.SetActive(!IsReadme);foreach(var label in footerCaptions)label.gameObject.SetActive(!IsReadme);thirdControl.gameObject.SetActive(!IsReadme);
            if(IsReadme){foreach(var row in texts)row.gameObject.SetActive(false);chrome.Resize(new Vector2(720,820));if(illustrated==null){var go=new GameObject("Illustrated README",typeof(RectTransform));go.transform.SetParent(transform,false);illustrated=go.AddComponent<IllustratedDocument>();illustrated.Initialize(theme,chrome.ContentRect);}illustrated.gameObject.SetActive(true);var owner=FindFirstObjectByType<WorkspacePresenter>();illustrated.SetContent(owner?.ActiveExampleId!=null?"# "+owner.ActiveExampleTitle+"\n\n"+ExampleIntroduction.For(owner.ActiveExampleId).Description:documentText,owner?.ActiveExampleTitle??chrome.Title.text,IllustratedDocument.Illustration(owner));chrome.Resize(new Vector2(720,Mathf.Clamp(illustrated.ContentHeight+120,240,820)));illustrated.Resize(chrome.ContentRect);return;}if(illustrated!=null){illustrated.gameObject.SetActive(false);chrome.Resize(PanelSize);}
            VisibleRows=0;for(int slot=0;slot<texts.Count;slot++){
                int index=slot<rows.Capacity?rows.SourceIndex(slot):-1;var text=texts[slot];bool active=index>=0;text.gameObject.SetActive(active);if(!active)continue;VisibleRows++;
                if(logs&&!detailMode){var row=page.Rows[index];text.richText=false;text.text=row.Level+"  "+row.EntityPath+"  "+row.Text.Replace('\n',' ');text.color=row.Rgba==null?LevelColor(row.Level):new Color32(row.Rgba[0],row.Rgba[1],row.Rgba[2],row.Rgba[3]);}
                else{text.richText=true;text.text=document[index];text.color=theme.text;text.fontSize=logs?theme.Size(theme.smallSize):22;text.rectTransform.anchoredPosition=new Vector2(0,145-slot*(logs?24:32));text.rectTransform.sizeDelta=new Vector2(688,logs?24:32);if(IsReadme){bool heading=document[index].Contains("<b>");text.fontSize=heading?33:27.5f;text.rectTransform.anchoredPosition=new Vector2(0,145-slot*46);text.rectTransform.sizeDelta=new Vector2(688,46);}}
            }
            if(detailMode)chrome.Metadata.text=detailRow.Level+" · "+detailRow.EntityPath+" · "+detailRow.Time;
            else if(logs)chrome.Metadata.text=Severity+" · "+(page==null?UiLocalization.Text("waiting"):page.Rows.Length+UiLocalization.Text(" recorded rows"))+(Search.Length==0?"":" · "+Search);
        }
        Color LevelColor(string value)=>value=="ERROR"||value=="CRITICAL"?new Color(1,.35f,.3f):value=="WARN"?new Color(1,.75f,.3f):value=="DEBUG"||value=="TRACE"?theme.textSubdued:theme.text;
        public bool RaycastDistance(Ray ray,out float distance){distance=0;return Interactive&&new Plane(transform.forward,transform.position).Raycast(ray,out distance)&&distance>=0&&distance<=5&&RerunPanelChrome.Bounds(chrome.PanelSize).Contains((Vector2)transform.InverseTransformPoint(ray.GetPoint(distance)));}
        public bool TryNearSurface(Vector3 tip,out Ray ray,out float distance){distance=Mathf.Abs(Vector3.Dot(tip-transform.position,transform.forward));ray=new Ray(tip-transform.forward*.1f,transform.forward);return Interactive&&distance<=.012f&&PanelRect.Contains((Vector2)transform.InverseTransformPoint(tip));}
        public bool NearSurface(Vector3 tip)=>TryNearSurface(tip,out _,out _);
        public bool ScrollAt(Ray ray,int direction){if(!IsReadme||illustrated==null||!RaycastDistance(ray,out _))return false;illustrated.ScrollBy(direction*72);return true;}
        public void UpdateHover(IReadOnlyList<ControlHover.Pointer> pointers)
        {
            if (IsReadme) return;
            bool panelHovered = false, panelHeld = false;
            var hoveredControls = new float[controls.Count];
            var pressedControls = new bool[controls.Count];
            foreach (var pointer in pointers)
            {
                if (!RaycastDistance(pointer.Ray, out var distance) || distance > pointer.Nearest + .002f) continue;
                panelHovered = true;
                panelHeld |= pointer.Held;
                var point = (Vector2)transform.InverseTransformPoint(pointer.Ray.GetPoint(distance));
                for (int index = 0; index < controls.Count; index++)
                {
                    if (!FooterButtonRect(index).Contains(point)) continue;
                    hoveredControls[index] = Mathf.Max(hoveredControls[index], pointer.Strength);
                    pressedControls[index] |= pointer.Held;
                }
            }
            for (int index = 0; index < controls.Count; index++)
                ControlHover.Apply(controls[index], theme, theme.title, hoveredControls[index], pressedControls[index]);
            chrome.SetState(panelHovered, panelHeld);
        }
        public void Pointer(Ray ray,bool pressed,bool held){
            if(IsReadme&&illustrated!=null){if(Captured||RaycastDistance(ray,out _)){illustrated.Pointer(ray,pressed,held);Captured=illustrated.Captured;}return;}
            bool hit=RaycastDistance(ray,out var distance);var hoverPoint=hit?(Vector2)transform.InverseTransformPoint(ray.GetPoint(distance)):new Vector2(float.PositiveInfinity,float.PositiveInfinity);for(int i=0;i<controls.Count;i++)controls[i].color=FooterButtonRect(i).Contains(hoverPoint)?held?theme.selection:theme.hover:theme.title;chrome.SetState(hit,held);if(!held){Captured=false;return;}if(!pressed||!hit)return;Captured=true;
            var local=(Vector2)transform.InverseTransformPoint(ray.GetPoint(distance));
            int control=-1;for(int i=0;i<4;i++)if(FooterButtonRect(i).Contains(local)){control=i;break;}
            if(control>=0){
                if(control==0){if(rows.First>0){rows.Scroll(-rows.Capacity);Redraw();}else if(logs&&!detailMode&&page!=null&&page.HasBefore&&page.Rows.Length>0)Request(page.Rows[0],true);}
                else if(control==1){if(rows.First+rows.Capacity<rows.Count){rows.Scroll(rows.Capacity);Redraw();}else if(logs&&!detailMode&&page!=null&&page.HasAfter&&page.Rows.Length>0)Request(page.Rows[page.Rows.Length-1],false);}
                else if(control==2){if(detailMode){detailMode=false;rows.SetCount(page?.Rows.Length??0);rows.Scroll(-int.MaxValue);thirdControl.text=UiLocalization.Text("Severity");Redraw();}else if(logs){Severity=severities[(Array.IndexOf(severities,Severity)+1)%severities.Length];Request(null,false);}else{rows.Scroll(-rows.Capacity);Redraw();}}
                else if(logs)searchField.ActivateInputField();else{rows.Scroll(rows.Capacity);Redraw();}
            }else if(logs&&SearchRect.Contains(local))searchField.ActivateInputField();else if(logs&&!detailMode&&page!=null){int slot=(int)((157-local.y)/(logs?24:32));if(slot>=0&&slot<rows.Capacity){int index=rows.SourceIndex(slot);if(index>=0){detailRow=page.Rows[index];SelectionRequested?.Invoke(new PresentationKey(ViewId,detailRow.EntityIndex));document=DocumentLines.Build(detailRow.Text,false);detailMode=true;rows.SetCount(document.Length);rows.Scroll(-int.MaxValue);thirdControl.text=UiLocalization.Text("Severity");Redraw();}}}
            else if(!logs&&documents!=null){int slot=(int)((157-local.y)/(logs?24:32));if(slot>=0&&slot<rows.Capacity){int index=rows.SourceIndex(slot);if(index>=0)SelectionRequested?.Invoke(new PresentationKey(ViewId,documents.SourceIds[index]));}}
        }
        public void Release(){illustrated?.Release();Captured=false;chrome?.SetState(false,false);}
        void OnDisable(){Release();}
    }
}
