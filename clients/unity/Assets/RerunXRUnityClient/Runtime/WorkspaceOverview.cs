using System;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
 public sealed class WorkspaceOverview:MonoBehaviour
 {
  WorkspacePresenter owner;GameObject panel;object recording;Text heading,body;
  void Start(){owner=GetComponent<WorkspacePresenter>();}
  void LateUpdate(){if(owner==null)return;if(!owner.Ready||owner.Session==null){if(panel!=null)Destroy(panel);panel=null;recording=null;return;}var key=owner.Session.Recording;if(!ReferenceEquals(recording,key)){if(panel!=null)Destroy(panel);panel=null;recording=key;}
   bool source=owner.TextPanels.Any(p=>p.OverviewCandidate);if(source){if(panel!=null)panel.SetActive(false);return;}
   if(panel==null&&owner.Loading)return;
   if(panel==null){panel=new GameObject("Replay overview",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));panel.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;var chrome=panel.AddComponent<RerunPanelChrome>();chrome.Initialize(owner.theme,PanelIcon.Entities,"README",new Vector2(720,280));heading=RerunPanelChrome.Label(panel.transform,"",new Rect(-336,26,672,92),owner.theme,32);body=RerunPanelChrome.Label(panel.transform,"",new Rect(-336,-108,672,126),owner.theme,22);body.alignment=TextAnchor.UpperLeft;var anchor=panel.GetComponent<PanelGrabAnchor>();if(anchor==null)anchor=panel.AddComponent<PanelGrabAnchor>();anchor.ReservedSlot=true;anchor.SetPersistenceIdentity(PanelMotion.PersistenceScope,"overview");}
   panel.SetActive(true);heading.text=owner.ActiveExampleTitle??(string)owner.Session.Recording?["name"]??(string)owner.Session.Recording?["application_id"]??"Recording";body.text=owner.ActiveExampleDescription??("Explore "+owner.Session.Scene.Entities.Count+" recorded entities. Use the timeline to play, seek, or inspect individual samples.");PanelMotion.Apply(panel.transform,owner.motion,owner.motion.PanelOrigin+Vector3.up*.8f,Quaternion.identity,.001f,true);panel.GetComponent<CanvasGroup>().alpha=panel.GetComponent<MotionSystem>().Opacity;
  }
  void OnDestroy(){if(panel!=null)Destroy(panel);}
 }
}
