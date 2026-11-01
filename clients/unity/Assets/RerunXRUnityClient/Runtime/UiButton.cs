using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation {
 /// <summary>Shared button geometry. Content and interaction use the same bounds.</summary>
 public static class UiButton {
  public const float Padding=12,IconSize=24,IconGap=12;
  public static RoundedPanelGraphic Create(Transform parent,string name,Rect bounds,string caption,RerunTheme theme,out Text label,bool reserveIcon=false,float fontSize=18){
   var surface=RerunPanelChrome.Surface(parent,name,bounds,theme.title,theme.radiusChip);
   surface.gameObject.AddComponent<RaisedButtonFeedback>().Theme=theme;
   float padding=bounds.width<120?8:Padding;
   float left=reserveIcon?padding+IconSize+IconGap:padding;
   label=RerunPanelChrome.Label(parent,caption,new Rect(bounds.x+left,bounds.y+2,Mathf.Max(0,bounds.width-left-padding),bounds.height-4),theme,fontSize);
   label.alignment=TextAnchor.MiddleCenter;
   return surface;
  }
 }
}
