using UnityEngine;
namespace RerunXR.Presentation
{
    public sealed class MriLayerGuidance:MonoBehaviour
    {
        WorkspacePresenter owner;object source;FeatureAnnotation annotation;bool shown;float retire;
        public void Initialize(WorkspacePresenter presenter){owner=presenter;}
        void LateUpdate(){if(owner==null)return;if(!ReferenceEquals(source,owner.Session?.Recording)){source=owner.Session?.Recording;shown=false;retire=0;if(annotation!=null)Destroy(annotation.gameObject);annotation=null;}
            if(!shown&&owner.ActiveExampleId=="dicom-mri"&&owner.OpeningComplete&&owner.VolumeLayers!=null){shown=true;var node=new GameObject("MRI layer slider guidance");node.transform.SetParent(transform,false);annotation=node.AddComponent<FeatureAnnotation>();annotation.Initialize(owner.view,owner.theme,UiLocalization.Text("Explore the layers"),UiLocalization.Text("Drag this slider to reveal the scan."),()=>owner.Timeline.transform.TransformPoint(TimelinePanel.RailRect.center),.025f,()=>Vector3.up*.12f);annotation.OutlineRectangle(owner.Timeline.transform,TimelinePanel.RailRect);annotation.Show();}
            if(annotation!=null&&retire==0&&((owner.Timeline?.Captured??false)||(owner.VolumeLayers?.Captured??false))){annotation.Hide();retire=.55f;}
            if(retire>0){retire-=PresentationTime.DeltaTime;if(retire<=0&&annotation!=null){Destroy(annotation.gameObject);annotation=null;}}
        }
    }
}
