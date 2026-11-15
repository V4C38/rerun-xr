using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation {
 public sealed partial class TimelinePanel {
  public static readonly Rect SubjectPinRect=new Rect(116,20,344,60);
  Graphic subjectPinButton;PinGraphic subjectPinIcon;Text subjectPinCaption;
  public bool SubjectPinButtonVisible=>subjectPinButton!=null&&subjectPinButton.gameObject.activeInHierarchy;
  public Rect SubjectPinButtonRect=>CompactWrist?WristSubjectPinRect:SubjectPinRect;
  void InitializeSubjectPin(Rect bounds,float fontSize,float iconScale,float iconWidth){
   subjectPinButton=Surface("Follow Object",bounds,theme.title);
   var icon=new GameObject("Pin icon",typeof(RectTransform),typeof(CanvasRenderer),typeof(PinGraphic));icon.transform.SetParent(subjectPinButton.transform,false);subjectPinIcon=icon.GetComponent<PinGraphic>();subjectPinIcon.color=theme.textStrong;subjectPinIcon.raycastTarget=false;
   var iconRect=icon.GetComponent<RectTransform>();iconRect.sizeDelta=Vector2.one*30;iconRect.anchoredPosition=new Vector2(-bounds.width*.5f+iconWidth*.5f,0);icon.transform.localScale=Vector3.one*iconScale;
   subjectPinCaption=Label("Follow Object label",UiLocalization.Text("Follow Object"),new Rect(),Mathf.RoundToInt(fontSize),TextAnchor.MiddleCenter);subjectPinCaption.transform.SetParent(subjectPinButton.transform,false);
   SetRect(subjectPinCaption.rectTransform,new Rect(-bounds.width*.5f+iconWidth,-bounds.height*.5f,bounds.width-iconWidth-12,bounds.height));subjectPinCaption.horizontalOverflow=HorizontalWrapMode.Wrap;
   RefreshSubjectPin(false);
  }
  void RefreshSubjectPin(bool available){
   subjectPinButton.gameObject.SetActive(available);subjectPinCaption.text=UiLocalization.Text("Follow Object");subjectPinCaption.font=UiLocalization.FontFor(theme.EnglishBodyFont,subjectPinCaption.text);subjectPinButton.color=owner.SubjectPinEnabled?theme.selection:Tint(Control.SubjectPin);subjectPinIcon.color=theme.textStrong;
  }
 }
}
