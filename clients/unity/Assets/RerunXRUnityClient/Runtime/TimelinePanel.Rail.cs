using UnityEngine;
namespace RerunXR.Presentation {
 public sealed partial class TimelinePanel {
  Rect railBounds;Matrix4x4 railWorldToLocal;Plane railPlane;
  void InitializeRail(Rect bounds){
   railBounds=bounds;float y=bounds.center.y;
   Surface("Rail",new Rect(bounds.x,y-3,bounds.width,6),theme.stroke);
   fill=Surface(UiLocalization.Text("Delivered position"),new Rect(bounds.x,y-3,0,6),theme.selection);
   thumb=Surface(UiLocalization.Text("Authoritative cursor"),new Rect(bounds.x-1,y-20,2,40),theme.cursor);
   requestedThumb=Surface(UiLocalization.Text("Requested cursor"),new Rect(0,y-22,3,44),theme.warning);requestedThumb.gameObject.SetActive(false);
   presentedThumb=Surface(UiLocalization.Text("Presented cursor"),new Rect(0,y-18,3,36),theme.selection);presentedThumb.gameObject.SetActive(false);
  }
  void RefreshRail(){
   var definition=owner.Session?.ActiveTimeline;float fraction=Captured&&active==Control.Rail?lastRailFraction:definition==null?0:Mathf.Clamp01((float)owner.NavigationBounds.Fraction(owner.Session.Timeline.Current.t));
   float y=railBounds.center.y;SetRect(fill.rectTransform,new Rect(railBounds.x,y-3,railBounds.width*fraction,6));SetRect(thumb.rectTransform,new Rect(railBounds.x+railBounds.width*fraction-1,y-20,2,40));
   var requested=owner.RequestedCursor;bool dragging=Captured&&active==Control.Rail;
   requestedThumb.gameObject.SetActive(!dragging&&requested.HasValue&&owner.RequestedTimeline==definition?.name);
   if(requested.HasValue)SetRect(requestedThumb.rectTransform,new Rect(railBounds.x+railBounds.width*Mathf.Clamp01((float)owner.NavigationBounds.Fraction(requested.Value))-1.5f,y-22,3,44));
   var presented=owner.TimelinePresentedCursor;presentedThumb.gameObject.SetActive(!dragging&&presented.HasValue&&owner.TimelinePresentedName==definition?.name);
   if(presented.HasValue)SetRect(presentedThumb.rectTransform,new Rect(railBounds.x+railBounds.width*Mathf.Clamp01((float)owner.NavigationBounds.Fraction(presented.Value))-1.5f,y-18,3,36));
  }
  bool PointerRail(Ray ray,bool pressed,bool held,bool inside){
   if(pressed&&inside&&owner.Session?.ActiveTimeline?.IsNavigation!=true){active=Control.Rail;Captured=true;railPlane=new Plane(transform.forward,transform.position);railWorldToLocal=transform.worldToLocalMatrix;}
   if(!Captured||active!=Control.Rail)return false;
   if(railPlane.Raycast(ray,out float distance)&&distance>=0&&distance<=5){var local=railWorldToLocal.MultiplyPoint3x4(ray.GetPoint(distance));lastRailFraction=Mathf.Clamp01((local.x-railBounds.x)/railBounds.width);owner.SeekFraction(lastRailFraction,pressed||!held);}
   if(!held){owner.FinishTimelineGesture();Captured=false;active=Control.None;}
   return true;
  }
 }
}
