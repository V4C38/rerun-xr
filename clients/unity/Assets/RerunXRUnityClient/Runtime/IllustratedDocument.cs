using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
namespace RerunXR.Presentation
{
    /// <summary>Bounded paper-like document flow: headings, paragraphs, local images and scrolling.</summary>
    public sealed class IllustratedDocument:MonoBehaviour
    {
        RerunTheme theme;RectTransform viewport,content;readonly List<GameObject> blocks=new List<GameObject>();
        float height,scroll,pressY,pressScroll;bool dragging;string identity;
        public bool Captured{get;private set;}
        public float ScrollOffset=>scroll;
        public float ContentHeight=>height;
        public void Resize(Rect area){
            var root=GetComponent<RectTransform>();root.anchoredPosition=area.center;root.sizeDelta=area.size;
            var paper=transform.Find("Document paper").GetComponent<RectTransform>();paper.sizeDelta=area.size;
            bool scrollable=height>area.height-24;viewport.sizeDelta=new Vector2(area.width-24,area.height-(scrollable?60:24));viewport.anchoredPosition=new Vector2(0,scrollable?18:0);
            foreach(var label in transform.GetComponentsInChildren<Text>(true)){label.rectTransform.anchoredPosition=new Vector2(0,-area.height/2+21);label.rectTransform.sizeDelta=new Vector2(area.width-48,30);label.gameObject.SetActive(scrollable);}Layout();
        }

        public int ImageCount{get;private set;}
        public void Initialize(RerunTheme colors,Rect area){theme=colors;var root=GetComponent<RectTransform>();root.anchoredPosition=area.center;root.sizeDelta=area.size;
            RerunPanelChrome.Surface(transform,"Document paper",new Rect(-area.width/2,-area.height/2,area.width,area.height),theme.panel,3);
            var view=new GameObject("Document viewport",typeof(RectTransform),typeof(RectMask2D));view.transform.SetParent(transform,false);viewport=view.GetComponent<RectTransform>();viewport.sizeDelta=new Vector2(area.width-24,area.height-60);viewport.anchoredPosition=new Vector2(0,18);
            var body=new GameObject("Document flow",typeof(RectTransform));body.transform.SetParent(viewport,false);content=body.GetComponent<RectTransform>();content.pivot=new Vector2(.5f,1);
            var hint=RerunPanelChrome.Label(transform,UiLocalization.Text("Pinch and drag or scroll to read"),new Rect(-area.width/2+24,-area.height/2+6,area.width-48,30),theme,14);hint.color=theme.textSubdued;hint.alignment=TextAnchor.MiddleCenter;
        }
        static string Plain(string value)=>Regex.Replace(Regex.Replace(value??"",@"<[^>]*>",""),@"\[([^\]]+)\]\([^)]+\)","$1").Replace("**","").Replace("`","");
        void Top(RectTransform rect,Vector2 position,Vector2 size){rect.anchorMin=rect.anchorMax=new Vector2(.5f,1);rect.anchoredPosition=position;rect.sizeDelta=size;}
        public void SetContent(string markdown,string fallbackTitle,string illustration){
            var key=markdown+"\n"+fallbackTitle+"\n"+illustration;if(identity==key)return;identity=key;foreach(var go in blocks)if(go!=null){go.SetActive(false);Destroy(go);}blocks.Clear();scroll=0;ImageCount=0;float y=28,width=viewport.rect.width-40;
            void TextBlock(string value,int size,bool title=false){value=Plain(value);if(string.IsNullOrWhiteSpace(value))return;if(value.Length>1800){for(int start=0;start<value.Length;start+=1800)TextBlock(value.Substring(start,Math.Min(1800,value.Length-start)),size,title);return;}var node=new GameObject("Document text",typeof(RectTransform),typeof(CanvasRenderer),typeof(TextMeshProUGUI));node.transform.SetParent(content,false);var label=node.GetComponent<TextMeshProUGUI>();label.font=Resources.Load<TMP_FontAsset>("RerunXR/Fonts/Inter-Medium-SDF");label.text=value;label.fontSize=size;label.alignment=TextAlignmentOptions.TopLeft;label.richText=false;label.raycastTarget=false;label.textWrappingMode=TextWrappingModes.Normal;label.color=title?theme.textStrong:theme.text;float h=Mathf.Max(size*1.4f,label.GetPreferredValues(value,width,0).y+10);Top(label.rectTransform,new Vector2(0,-y-h/2),new Vector2(width,h));blocks.Add(label.gameObject);y+=h+(title?16:14);}
            void ImageBlock(string resource,string caption){var texture=Resources.Load<Texture2D>(resource);if(texture==null||ImageCount>=3)return;var go=new GameObject("Embedded document image",typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));go.transform.SetParent(content,false);var image=go.GetComponent<RawImage>();image.texture=texture;image.raycastTarget=false;float h=Mathf.Min(240,width*texture.height/(float)texture.width),w=h*texture.width/texture.height;Top(image.rectTransform,new Vector2(0,-y-h/2),new Vector2(w,h));blocks.Add(go);y+=h+10;ImageCount++;if(!string.IsNullOrWhiteSpace(caption))TextBlock(caption,14);y+=12;}
            var text=(markdown??"").Replace("\r","");if(text.Length>24000)text=text.Substring(0,24000);var lines=text.Split('\n');string heading=fallbackTitle??UiLocalization.Text("Recording");int first=0;while(first<lines.Length&&string.IsNullOrWhiteSpace(lines[first]))first++;if(first<lines.Length&&lines[first].TrimStart().StartsWith("#")){heading=lines[first].TrimStart().TrimStart('#').Trim();first++;}TextBlock(heading,32,true);if(!string.IsNullOrEmpty(illustration))ImageBlock(illustration,UiLocalization.Text("Illustration · ")+heading);
            var paragraph=new System.Text.StringBuilder();void Flush(){if(paragraph.Length>0){TextBlock(paragraph.ToString(),20);paragraph.Clear();}}
            int admitted=0;for(int i=first;i<lines.Length&&admitted<160;i++){var line=lines[i].Trim();if(line.Length==0){Flush();continue;}var image=Regex.Match(line,@"^!\[([^\]]*)\]\(([^)]+)\)");if(image.Success){Flush();var reference=image.Groups[2].Value;if(reference.StartsWith("resource:",StringComparison.Ordinal))ImageBlock(reference.Substring(9),image.Groups[1].Value);continue;}if(line.StartsWith("#")){Flush();TextBlock(line.TrimStart('#').Trim(),24,true);admitted++;}else if(line.StartsWith("- ")||line.StartsWith("* ")){Flush();TextBlock("• "+line.Substring(2),20);admitted++;}else{if(paragraph.Length>0)paragraph.Append(' ');paragraph.Append(line);admitted++;}}Flush();height=y+24;content.sizeDelta=new Vector2(viewport.rect.width,height);Layout();
        }
        public static string Illustration(WorkspacePresenter owner){switch(owner?.ActiveExampleId){case "go2-moving":return "RerunXR/Brand/Go2RobotIllustration";case "arkit-scenes":return "RerunXR/Brand/arkit-scenesIllustration";case "dicom-mri":return "RerunXR/Brand/dicom-mriIllustration";case "urdf":return "RerunXR/Brand/urdfIllustration";default:return null;}}
        void Layout(){scroll=Mathf.Clamp(scroll,0,Mathf.Max(0,height-viewport.rect.height));content.anchoredPosition=new Vector2(0,viewport.rect.height/2+scroll);}
        public void Release(){Captured=false;}
        public void ScrollBy(float amount){scroll+=amount;Layout();}
        public void Pointer(Ray ray,bool pressed,bool held){if(!held){Captured=false;return;}if(!new Plane(transform.forward,transform.position).Raycast(ray,out var d))return;float y=transform.InverseTransformPoint(ray.GetPoint(d)).y;if(pressed){Captured=true;pressY=y;pressScroll=scroll;dragging=false;}if(Captured&&held){dragging|=Mathf.Abs(y-pressY)>5;if(dragging){scroll=pressScroll+y-pressY;Layout();}}if(!held)Captured=false;}
    }
}
