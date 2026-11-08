using UnityEngine;
namespace RerunXR.Presentation
{
    public sealed class RecordedSubjectAnnotation:MonoBehaviour
    {
        WorkspacePresenter owner;object source;FeatureAnnotation annotation;Vector3 point;bool looked,closing;float lookSeconds,remaining=3,exitSeconds,age;
        public void Show(WorkspacePresenter presenter,bool alreadyLooked,Vector3? labelOrigin=null){owner=presenter;source=owner.Session?.Recording;looked=alreadyLooked;owner.TryCameraHighlight(out point);var node=new GameObject("Recorded subject highlight");node.transform.SetParent(transform,false);annotation=node.AddComponent<FeatureAnnotation>();annotation.Initialize(owner.view,owner.theme,owner.ActiveExampleId=="arkit-scenes"?"Phone Camera":"Unitree Go2 robot",null,()=>point,.015f,()=>owner.view.transform.right*.08f+Vector3.up*.08f);annotation.Show();}
        void LateUpdate(){if(owner==null)return;float dt=PresentationTime.DeltaTime;age+=dt;if(ReferenceEquals(source,owner.Session?.Recording)&&owner.Ready&&owner.TryCameraHighlight(out var livePoint))point=livePoint;if(!ReferenceEquals(source,owner.Session?.Recording)||!owner.Ready){if(!closing){closing=true;annotation.Hide();}}
            if(!closing){bool visible=owner.TryCameraHighlight(out var current);annotation.gameObject.SetActive(visible);if(!visible)return;point=current;if(!looked&&age>=HighlightAnimation.EntranceSeconds){Ray gaze;var router=owner.GetComponent<TimelinePointerInput>();if(router==null||!router.EyeRay(out gaze))gaze=new Ray(owner.view.transform.position,owner.view.transform.forward);lookSeconds=Vector3.Angle(gaze.direction,point-gaze.origin)<7?lookSeconds+dt:0;if(lookSeconds>=.75f)looked=true;}if(looked){remaining-=dt;if(remaining<=0){closing=true;annotation.Hide();}}}
            if(closing){exitSeconds+=dt;if(exitSeconds>=.55f)Destroy(gameObject);}
        }
    }
}
