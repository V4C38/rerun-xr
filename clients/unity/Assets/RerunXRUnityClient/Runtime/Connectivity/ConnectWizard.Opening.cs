using System.Linq;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation.Connectivity {
 public sealed partial class ConnectWizard {
  string openingTitle,openingStage;Texture openingThumbnail;float openingFraction;RectTransform openingFill;Text openingStatus;readonly object openingLock=new object();
  public float OpeningFraction {get{lock(openingLock)return openingFraction;}}
  public void ReportOpeningProgress(float fraction,string stage){lock(openingLock){openingFraction=Mathf.Max(openingFraction,Mathf.Clamp01(fraction));openingStage=UiLocalization.Original(stage);}}
  void DrawOpening(){SetMessage(UiLocalization.Text("Opening recording…"));message.rectTransform.anchoredPosition=new Vector2(0,264);message.rectTransform.sizeDelta=new Vector2(660,44);message.alignment=TextAnchor.MiddleLeft;message.fontSize=24;
   Preview("Opening recording preview",openingThumbnail??Resources.Load<Texture2D>("RerunXR/Brand/AppIcon"),new Rect(-440,-10,880,248),true);
   var title=Label(UiLocalization.Relocalize(openingTitle)??UiLocalization.Text("Recording"),new Rect(-440,-66,880,44));title.color=theme.textStrong;title.fontSize=24;
   openingStatus=Label(UiLocalization.Text("Preparing recording"),new Rect(-440,-114,880,36));openingStatus.fontSize=18;
   var track=RerunPanelChrome.Surface(content,"Opening progress",new Rect(-330,-148,660,12),theme.stroke,6);pageObjects.Add(track.gameObject);
   var fill=RerunPanelChrome.Surface(content,"Preparing recording",new Rect(-330,-148,0,12),theme.selection,6);pageObjects.Add(fill.gameObject);openingFill=fill.rectTransform;
   Button("local-cancel",UiLocalization.Text("Cancel opening"),new Rect(-330,-248,660,64),()=>{CancelOpening();Show("home");});UpdateOpening();
  }
  void UpdateOpening(){if(!openingLocal||openingFill==null)return;float fraction;string stage;lock(openingLock){fraction=openingFraction;stage=openingStage;}openingFill.sizeDelta=new Vector2(660*fraction,12);openingFill.anchoredPosition=new Vector2(-330+330*fraction,-142);if(openingStatus!=null)openingStatus.text=UiLocalization.Text(stage)+" · "+Mathf.FloorToInt(fraction*100)+"%";}
  float pageFadeStarted;
  readonly System.Collections.Generic.List<(GameObject Root,float Start)> outgoingPages=new System.Collections.Generic.List<(GameObject,float)>();
  void FadeOldPage(){if(!Application.isPlaying||!Interactive)return;var old=new GameObject("Outgoing menu page",typeof(RectTransform),typeof(CanvasGroup));old.transform.SetParent(content,false);var roots=pageObjects.Where(go=>go!=null&&!pageObjects.Any(other=>other!=null&&other!=go&&go.transform.IsChildOf(other.transform))).ToArray();foreach(var go in roots)go.transform.SetParent(old.transform,false);outgoingPages.Add((old,PresentationTime.Now));}

  void UpdatePageFade(){for(int i=outgoingPages.Count-1;i>=0;i--){var old=outgoingPages[i];float t=Mathf.Clamp01((PresentationTime.Now-old.Start)/.12f);if(old.Root!=null)old.Root.GetComponent<CanvasGroup>().alpha=1-t;if(t>=1){if(old.Root!=null)Destroy(old.Root);outgoingPages.RemoveAt(i);}}float alpha=Mathf.Clamp01((PresentationTime.Now-pageFadeStarted)/.12f);foreach(var go in pageObjects){if(go==null)continue;var group=go.GetComponent<CanvasGroup>();if(group==null)group=go.AddComponent<CanvasGroup>();group.alpha=alpha;}}
 }
}