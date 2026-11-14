using System;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
 public sealed class WorkspaceOverview:MonoBehaviour
 {
  WorkspacePresenter owner;GameObject panel;object recording;IllustratedDocument document;
  public bool Captured=>document!=null&&document.Captured;
  public Transform Surface=>panel?.transform;
  public bool RaycastDistance(Ray ray,out float distance){distance=0;return panel!=null&&panel.activeInHierarchy&&panel.GetComponent<MotionSystem>()?.Interactive==true&&panel.GetComponent<CanvasGroup>().alpha>.99f&&OnboardingController.Hit(panel.transform,RerunPanelChrome.Bounds(panel.GetComponent<RerunPanelChrome>().PanelSize),ray,out distance);}
  public void Release(){document?.Release();}
  public void Pointer(Ray ray,bool pressed,bool held){document?.Pointer(ray,pressed,held);}
  public bool ScrollAt(Ray ray,int direction){if(!RaycastDistance(ray,out _))return false;document.ScrollBy(direction*72);return true;}
  void Start(){owner=GetComponent<WorkspacePresenter>();}
  void LateUpdate(){if(owner==null)return;if(!owner.Ready||owner.Session==null){if(panel!=null)Destroy(panel);panel=null;recording=null;return;}var key=owner.Session.Recording;if(!ReferenceEquals(recording,key)){if(panel!=null)Destroy(panel);panel=null;recording=key;}
   bool source=owner.TextPanels.Any(p=>p.OverviewCandidate);if(source){if(panel!=null)panel.SetActive(false);return;}
   if(panel==null&&owner.Loading)return;
   if(panel==null){panel=new GameObject("Replay overview",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));panel.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;var chrome=panel.AddComponent<RerunPanelChrome>();chrome.Initialize(owner.theme,PanelIcon.Entities,"README",new Vector2(720,820));var root=new GameObject("Illustrated README",typeof(RectTransform));root.transform.SetParent(panel.transform,false);document=root.AddComponent<IllustratedDocument>();document.Initialize(owner.theme,chrome.ContentRect);var anchor=panel.GetComponent<PanelGrabAnchor>();if(anchor==null)anchor=panel.AddComponent<PanelGrabAnchor>();anchor.Seat=PanelSeat.Overview;anchor.SetPersistenceIdentity(PanelMotion.PersistenceScope,"overview");}
   panel.SetActive(true);var title=owner.ActiveExampleTitle??(string)owner.Session.Recording?["name"]??UiLocalization.Text("Recording");var description=owner.ActiveExampleDescription??(UiLocalization.Text("Explore ")+owner.Session.Scene.Entities.Count+UiLocalization.Text(" recorded entities."));document.SetContent("# "+title+"\n\n"+description,title,IllustratedDocument.Illustration(owner));var documentChrome=panel.GetComponent<RerunPanelChrome>();documentChrome.Resize(new Vector2(720,Mathf.Clamp(document.ContentHeight+120,240,820)));document.Resize(documentChrome.ContentRect);PanelMotion.Apply(panel.transform,owner.motion,owner.motion.PanelOrigin+Vector3.up*.8f,Quaternion.identity,.001f,true);panel.GetComponent<CanvasGroup>().alpha=panel.GetComponent<MotionSystem>().Opacity;
  }
  void OnDestroy(){if(panel!=null)Destroy(panel);}
 }
}
