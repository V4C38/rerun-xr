using System.Globalization;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation {
 public sealed partial class TimelinePanel {
  static readonly Rect WristPlay=new Rect(-470,10,390,120),WristLoop=new Rect(-60,10,120,120),WristSpeed=new Rect(80,10,390,120),WristRail=new Rect(-470,-65,940,65);
  public static readonly Rect WristSubjectPinRect=new Rect(-110,10,340,120);
  Rect wristPlayBounds=WristPlay,wristLoopBounds=WristLoop,wristSpeedBounds=WristSpeed;
  Graphic wristLoopIcon;
  public bool WristSubjectPinVisible=>CompactWrist&&SubjectPinButtonVisible;
  void InitializeWrist(){
   GetComponent<RectTransform>().sizeDelta=EffectiveRect.size;RerunPanelChrome.Surface(transform,"Wrist background",EffectiveRect,theme.panel,theme.radiusPanel);
   play=Surface("Play",WristPlay,theme.title);playText=Label("Play label",UiLocalization.Text("Play"),WristPlay,50,TextAnchor.MiddleCenter);
   loop=Surface("Loop recording",WristLoop,theme.title);InfinityGraphic.Add(transform,RerunPanelChrome.Inset(WristLoop,32),theme.text);wristLoopIcon=transform.Find("Loop infinity icon").GetComponent<Graphic>();
   playIcon=RerunPanelChrome.Icon(transform,PanelIcon.Play,new Rect(-450,44,48,48),theme.text);
   speed=Surface("Speed",WristSpeed,theme.title);speedText=Label("Speed label","1×",WristSpeed,50,TextAnchor.MiddleCenter);
   InitializeSubjectPin(WristSubjectPinRect,36,2.7f,80);
   SetWristPinLayout(false);InitializeRail(WristRail);time=Label("Wrist time","",new Rect(-470,-140,940,55),36,TextAnchor.MiddleCenter);cursor=Surface("Wrist pointer",new Rect(0,0,0,0),Color.clear);
  }
  void SetWristPinLayout(bool showPin){
   wristPlayBounds=showPin?new Rect(-470,10,220,120):WristPlay;wristLoopBounds=showPin?new Rect(-230,10,100,120):WristLoop;wristSpeedBounds=showPin?new Rect(250,10,220,120):WristSpeed;
   SetRect(play.rectTransform,wristPlayBounds);SetRect(playText.rectTransform,new Rect(wristPlayBounds.x+80,wristPlayBounds.y,wristPlayBounds.width-80,wristPlayBounds.height));SetRect(playIcon.rectTransform,new Rect(wristPlayBounds.x+20,44,48,48));
   SetRect(loop.rectTransform,wristLoopBounds);SetRect(wristLoopIcon.rectTransform,RerunPanelChrome.Inset(wristLoopBounds,32));SetRect(speed.rectTransform,wristSpeedBounds);SetRect(speedText.rectTransform,wristSpeedBounds);RefreshSubjectPin(showPin);playText.fontSize=showPin?44:50;
  }
  void RefreshWrist(){
   if(Layers is TensorPanelRenderer layer){SetWristPinLayout(false);play.gameObject.SetActive(false);loop.gameObject.SetActive(false);speed.gameObject.SetActive(false);playText.text=UiLocalization.Text("Layers");speedText.text="";time.text=UiLocalization.Text("Layer ")+(layer.LayerIndex+1)+" / "+layer.LayerCount;float f=layer.LayerCount<=1?0:layer.LayerIndex/(float)(layer.LayerCount-1);SetRect(thumb.rectTransform,new Rect(railBounds.x+railBounds.width*f-1,railBounds.center.y-20,2,40));return;}
   SetWristPinLayout(owner.SubjectPinControlAvailable);play.gameObject.SetActive(true);loop.gameObject.SetActive(true);speed.gameObject.SetActive(true);
   playText.text=owner.TimelinePlayingIntent?UiLocalization.Text("Pause"):UiLocalization.Text("Play");speedText.text=(owner.Session?.Timeline.Current.speed??1).ToString("0.#",CultureInfo.InvariantCulture)+"×";playIcon.sprite=theme.Icon(owner.TimelinePlayingIntent?PanelIcon.Pause:PanelIcon.Play);
   loop.color=owner.TimelineLoopEnabled?theme.selection:Tint(Control.Loop);play.color=Tint(Control.Play);speed.color=Tint(Control.Speed);
   var d=owner.Session?.ActiveTimeline;RefreshRail();time.text=d==null?"":(((decimal)owner.Session.Timeline.Current.t-d.Bounds.Start)/1000000000m).ToString("0.0")+" / "+(((decimal)d.Bounds.End-d.Bounds.Start)/1000000000m).ToString("0.0")+" s";WristOverlay.Apply(transform);
  }
  Control HitWrist(Vector2 local)=>wristPlayBounds.Contains(local)?Control.Play:wristLoopBounds.Contains(local)?Control.Loop:wristSpeedBounds.Contains(local)?Control.Speed:WristSubjectPinVisible&&owner.SubjectPinControlAvailable&&WristSubjectPinRect.Contains(local)?Control.SubjectPin:WristRail.Contains(local)?Control.Rail:Control.None;
  Control PointerWrist(Ray ray,bool pressed,bool held){
   if(!Interactive){Release();return Control.None;}bool hit=new Plane(transform.forward,transform.position).Raycast(ray,out float distance)&&distance>=0;var local=hit?(Vector2)transform.InverseTransformPoint(ray.GetPoint(distance)):Vector2.zero;
   hover=hit?HitWrist(local):Control.None;
   if(PointerRail(ray,pressed,held,hover==Control.Rail))return pressed&&Captured?Control.Rail:Control.None;if(!held){Captured=false;active=Control.None;return Control.None;}
   if(pressed&&!Captured){active=hover;Captured=active!=Control.None;if(active==Control.Loop)owner.ToggleTimelineLoop();if(active==Control.Play)owner.TogglePlayback();if(active==Control.Speed)owner.ChangePlaybackSpeed();if(active==Control.SubjectPin)owner.ToggleSubjectPin();return active;}return Control.None;
  }
 }
}
