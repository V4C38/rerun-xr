using System;
using UnityEngine;
namespace RerunXR.Presentation
{
    public sealed class RecordedSubjectAnnotation:MonoBehaviour
    {
        WorkspacePresenter owner;object source;FeatureAnnotation annotation;Vector3 point,localPoint;uint sourceView;
        bool looked,closing,havePoint;float lookSeconds,exitSeconds,age;
        public bool IsFor(WorkspacePresenter presenter)=>!closing&&owner==presenter&&ReferenceEquals(source,presenter.Session?.Recording);
        public const float GazeDegrees=7,GazeDwellSeconds=.75f;
        public static bool LookingAt(Ray gaze,Vector3 subject)=>Vector3.Dot(gaze.direction,subject-gaze.origin)>0&&Vector3.Angle(gaze.direction,subject-gaze.origin)<GazeDegrees;
        public bool Visible=>annotation!=null&&annotation.gameObject.activeInHierarchy&&annotation.GetComponentInChildren<Canvas>()?.enabled==true;
        public void Show(WorkspacePresenter presenter,bool alreadyLooked,Vector3? labelOrigin=null){
            owner=presenter;source=owner.Session?.Recording;looked=alreadyLooked;
            var node=new GameObject("Recorded subject highlight");node.transform.SetParent(transform,false);annotation=node.AddComponent<FeatureAnnotation>();annotation.NarrateOnPresentation=false;
            annotation.Initialize(owner.view,owner.theme,AuthoredNarrationCatalogue.Current.Get(owner.ActiveExampleId=="arkit-scenes"?"label.ipad-subject":"label.go2-subject").Text,null,()=>point,owner.ActiveExampleId=="arkit-scenes"?.015f:.0075f,()=>owner.view.transform.right*.08f+Vector3.up*.08f);annotation.Show();annotation.gameObject.SetActive(false);
        }
        Matrix4x4 WorkspacePose=>Matrix4x4.TRS(owner.motion.PresentedPosition,owner.motion.PresentedRotation,Vector3.one*Mathf.Max(.000001f,owner.motion.PresentedScale));
        void LateUpdate(){
            if(owner==null)return;float dt=PresentationTime.DeltaTime;age+=dt;
            if(!ReferenceEquals(source,owner.Session?.Recording)||!owner.Ready){if(!closing){closing=true;annotation.gameObject.SetActive(false);annotation.Hide();}}
            if(!closing){
                // Buffering and pending presentation work do not hide already visible 3D content.
                if(owner.TryCameraHighlight(out var current,out var view)){localPoint=WorkspacePose.inverse.MultiplyPoint3x4(current);sourceView=view;havePoint=true;}
                bool visible=havePoint&&owner.motion.requested&&owner.motion.ContentReady&&!owner.motion.OpeningHeld&&!owner.motion.MenuSuspended&&owner.motion.MenuVisibility>=.999f&&owner.ConnectionWizard?.PresentationOpen!=true&&(owner.WorkspacePanels==null||Array.IndexOf(owner.WorkspacePanels.VisibleViews,sourceView)>=0);
                annotation.gameObject.SetActive(visible);if(!visible)return;point=WorkspacePose.MultiplyPoint3x4(localPoint);
                if(!looked&&age>=HighlightAnimation.EntranceSeconds){Ray gaze;var router=owner.GetComponent<TimelinePointerInput>();if(router==null||!router.EyeRay(out gaze))gaze=new Ray(owner.view.transform.position,owner.view.transform.forward);lookSeconds=LookingAt(gaze,point)?lookSeconds+dt:0;if(lookSeconds>=GazeDwellSeconds)looked=true;}
            }
            if(closing){exitSeconds+=dt;if(exitSeconds>=.55f)Destroy(gameObject);}
        }
    }
}
