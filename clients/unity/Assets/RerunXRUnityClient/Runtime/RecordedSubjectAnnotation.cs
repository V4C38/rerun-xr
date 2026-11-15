using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
namespace RerunXR.Presentation
{
    /// <summary>Labels follow the exact local source, generation and currently presented payload.</summary>
    public sealed class RecordedSubjectAnnotation:MonoBehaviour
    {
        sealed class Label {public RecordedLabelTarget Target;public FeatureAnnotation Annotation;public Vector3 SourcePoint;public uint SourceView;}
        readonly List<Label> labels=new List<Label>();
        WorkspacePresenter owner;object source;long generation;string manifest;
        public bool IsFor(WorkspacePresenter presenter)=>owner==presenter&&ReferenceEquals(source,presenter.Session?.Recording)&&generation==presenter.Session?.SourceGeneration&&manifest==presenter.LocalPackageIdentity;
        public const float GazeDegrees=7,GazeDwellSeconds=.75f;
        public static bool LookingAt(Ray gaze,Vector3 subject)=>Vector3.Dot(gaze.direction,subject-gaze.origin)>0&&Vector3.Angle(gaze.direction,subject-gaze.origin)<GazeDegrees;
        public bool Visible=>labels.Exists(label=>label.Annotation!=null&&label.Annotation.gameObject.activeInHierarchy&&label.Annotation.IsPresented);
        public void Show(WorkspacePresenter presenter,bool alreadyLooked,Vector3? labelOrigin=null){
            owner=presenter;source=owner.Session?.Recording;generation=owner.Session?.SourceGeneration??-1;manifest=owner.LocalPackageIdentity;Build();UiLocalization.Changed+=LanguageChanged;
        }
        void LanguageChanged(){if(owner!=null)Build();}
        void Build(){
            foreach(var label in labels)if(label.Annotation!=null){label.Annotation.gameObject.SetActive(false);Destroy(label.Annotation.gameObject);}labels.Clear();
            foreach(var target in owner.RecordedLabels){if(labels.Count==3)break;Add(target);}
        }
        void Add(RecordedLabelTarget target){
            int index=labels.Count;var label=new Label{Target=target};var node=new GameObject("Recorded label "+target.Path);node.transform.SetParent(transform,false);label.Annotation=node.AddComponent<FeatureAnnotation>();label.Annotation.NarrateOnPresentation=false;
            label.Annotation.Initialize(owner.view,owner.theme,target.Text,null,()=>owner.points.SceneMatrixFor(label.SourceView).MultiplyPoint3x4(label.SourcePoint),.009f,()=>owner.view.transform.right*(index%2==0?.10f:-.12f)+owner.view.transform.up*(.09f+index*.045f));
            label.Annotation.VisualScale=target.Compact?.7f:1f;label.Annotation.MaximumLeaderWorldLength=target.Compact?.03f:float.PositiveInfinity;
            if(owner.ActivePresentationProfile?.PinAvailable==true&&index==0)label.Annotation.ConfigurePin(()=>owner.motion.SpatialPresentation?.SubjectPinned==true,()=>{var spatial=owner.motion.SpatialPresentation;if(spatial!=null)spatial.SetSubjectPin(!spatial.SubjectPinned);});
            label.Annotation.Show();node.SetActive(false);labels.Add(label);
        }
        void RefreshSelectedObject(){
            var desired=owner.RecordedLabels;if(desired.Select(target=>target.Path).SequenceEqual(labels.Select(label=>label.Target.Path)))return;
            // Switching the selected object must not restart either hand label's reveal animation.
            while(labels.Count>2){var last=labels[labels.Count-1];last.Annotation.gameObject.SetActive(false);Destroy(last.Annotation.gameObject);labels.RemoveAt(labels.Count-1);}
            if(desired.Count>2)Add(desired[2]);
        }
        void LateUpdate(){
            if(owner==null||!IsFor(owner)){gameObject.SetActive(false);Destroy(gameObject);return;}
            if(owner.ActiveExampleId=="hocap")RefreshSelectedObject();
            bool visible=owner.Ready&&owner.motion.requested&&owner.motion.ContentReady&&!owner.motion.OpeningHeld&&!owner.motion.MenuSuspended&&owner.motion.MenuVisibility>=.999f&&owner.ConnectionWizard?.PresentationOpen!=true;
            foreach(var label in labels){
                bool have=false;
                if(visible&&owner.TryRecordedLabelAnchor(label.Target,out var world,out var view)){
                    // Resolve source identity/cursor here; rendering only recomposes the accepted
                    // source point through the latest presented workspace/view transform.
                    label.SourceView=view;label.SourcePoint=owner.points.SceneMatrixFor(view).inverse.MultiplyPoint3x4(world);have=true;
                }
                label.Annotation.gameObject.SetActive(have);
            }
        }
        void OnDestroy(){UiLocalization.Changed-=LanguageChanged;}
    }
}
