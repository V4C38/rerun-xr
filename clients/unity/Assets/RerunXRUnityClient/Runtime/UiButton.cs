using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation {
 /// <summary>Shared button geometry. Content and interaction use the same bounds.</summary>
 public static class UiButton {
  public const float Padding=12,IconSize=24,IconGap=12;
  public static RoundedPanelGraphic Surface(Transform parent,string name,Rect bounds,RerunTheme theme){
   var surface=RerunPanelChrome.Surface(parent,name,bounds,theme.title,theme.radiusChip);
   ButtonActivationGuard.Bind(surface);
   surface.gameObject.AddComponent<RaisedButtonFeedback>().Theme=theme;
   surface.gameObject.AddComponent<RadialHoverFeedback>().Initialize(theme,theme.title);
   return surface;
  }
  public static RoundedPanelGraphic Decorate(Text label,RerunTheme theme){
   if(label.fontSize<=24)label.fontSize=RerunTheme.DefaultBodyTextSize;
   var rect=label.rectTransform;
   var surface=Surface(rect.parent,label.name+" feedback",new Rect(rect.anchoredPosition-rect.sizeDelta/2,rect.sizeDelta),theme);
   surface.transform.SetSiblingIndex(label.transform.GetSiblingIndex());
   float padding=rect.sizeDelta.x>=60?(rect.sizeDelta.x<120?8:Padding):0;
   rect.sizeDelta=new Vector2(Mathf.Max(0,rect.sizeDelta.x-2*padding),rect.sizeDelta.y);label.gameObject.AddComponent<UiButtonCaption>().Initialize(label);return surface;
  }
  public static RoundedPanelGraphic Create(Transform parent,string name,Rect bounds,string caption,RerunTheme theme,out Text label,bool reserveIcon=false,float fontSize=RerunTheme.DefaultBodyTextSize){
   var surface=Surface(parent,name,bounds,theme);
   float padding=bounds.width<120?8:Padding;
   float left=reserveIcon?padding+IconSize+IconGap:padding;
   label=RerunPanelChrome.Label(parent,caption,new Rect(bounds.x+left,bounds.y+2,Mathf.Max(0,bounds.width-left-padding),bounds.height-4),theme,fontSize);
   label.alignment=TextAnchor.MiddleCenter;label.gameObject.AddComponent<UiButtonCaption>().Initialize(label);
   return surface;
  }
 }
 /// <summary>Fit changing captions without allowing text to paint over an adjacent icon.</summary>
 public sealed class UiButtonCaption:MonoBehaviour {
  Text label;Font previousFont;int maximum;string previous;float width=-1,height=-1;
  public void Initialize(Text value){label=value;maximum=value.fontSize;Refresh();}
  void LateUpdate(){Refresh();}
  public void Refresh(){
   if(label==null||previous==label.text&&previousFont==label.font&&Mathf.Approximately(width,label.rectTransform.rect.width)&&Mathf.Approximately(height,label.rectTransform.rect.height))return;
   previous=label.text;width=label.rectTransform.rect.width;height=label.rectTransform.rect.height;label.resizeTextForBestFit=false;label.horizontalOverflow=HorizontalWrapMode.Wrap;
   for(int size=maximum;size>=Mathf.Min(maximum,RerunTheme.DefaultBodyTextSize);size--){label.fontSize=size;label.font=UiLocalization.FontFor(label.font,label.text);var settings=label.GetGenerationSettings(new Vector2(width,0));if(label.cachedTextGeneratorForLayout.GetPreferredHeight(label.text,settings)/label.pixelsPerUnit<=label.rectTransform.rect.height)break;}previousFont=label.font;
  }
 }
}
