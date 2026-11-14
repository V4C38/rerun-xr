using System.Collections.Generic;
using System.Linq;
using UnityEngine;
namespace RerunXR.Presentation
{
    /// <summary>Guidance for an actual visible MRI slice control, scoped to one opening/source.</summary>
    public sealed class MriLayerGuidance:MonoBehaviour
    {
        WorkspacePresenter owner;object sourceSession,sourceRecording;long sourceGeneration=-1,sourceRequest=-1;
        FeatureAnnotation annotation;TensorPanelRenderer target;bool consumed;float retire;
        readonly Dictionary<uint,long> initialLayers=new Dictionary<uint,long>();
        public void Initialize(WorkspacePresenter presenter){DropAnnotation();owner=presenter;sourceSession=sourceRecording=null;sourceGeneration=sourceRequest=-1;consumed=false;initialLayers.Clear();}
        bool SameSource(object session,object recording,long generation,long request)=>owner!=null&&ReferenceEquals(session,owner.Session)&&ReferenceEquals(recording,owner.Session?.Recording)&&generation==(owner.Session?.SourceGeneration??-1)&&request==owner.SourcePresentationRequest;
        static bool IsMriSlice(TensorPanelRenderer panel)=>panel!=null&&panel.Entity!=null&&panel.HasLayers&&panel.LayerCount>1&&(string)panel.Entity.Parameters["source_component"]=="Volume3D:values";
        bool VisibleTarget(TensorPanelRenderer panel)=>owner!=null&&owner.ActiveExampleId=="openneuro-mri"&&owner.Ready&&owner.OpeningComplete&&owner.motion!=null&&owner.motion.requested&&owner.motion.ContentReady&&!owner.motion.OpeningHeld&&!owner.motion.MenuSuspended&&owner.motion.MenuVisibility>=.999f&&owner.ConnectionWizard?.PresentationOpen!=true&&IsMriSlice(panel)&&panel.Interactive&&(owner.WorkspacePanels==null||owner.WorkspacePanels.VisibleViews.Contains(panel.ViewId));
        void DropAnnotation(){if(annotation!=null){annotation.Hide();annotation.gameObject.SetActive(false);Destroy(annotation.gameObject);}annotation=null;target=null;retire=0;}
        void LateUpdate()
        {
            if(owner==null){DropAnnotation();return;}
            if(!SameSource(sourceSession,sourceRecording,sourceGeneration,sourceRequest)){
                DropAnnotation();sourceSession=owner.Session;sourceRecording=owner.Session?.Recording;sourceGeneration=owner.Session?.SourceGeneration??-1;sourceRequest=owner.SourcePresentationRequest;consumed=false;initialLayers.Clear();
            }
            if(owner.ActiveExampleId!="openneuro-mri"||sourceRecording==null){DropAnnotation();return;}
            if(retire>0){retire-=PresentationTime.DeltaTime;if(retire<=0)DropAnnotation();return;}
            // A changed slice is exploration. Timeline capture and palette-only clicks are not.
            if(annotation!=null&&owner.TensorPanels.Any(panel=>VisibleTarget(panel)&&initialLayers.TryGetValue(panel.ViewId,out var initial)&&panel.LayerIndex!=initial)){
                consumed=true;annotation.Hide();retire=.55f;return;
            }
            if(annotation!=null&&!VisibleTarget(target))DropAnnotation();
            if(annotation!=null||consumed)return;
            var selected=owner.TensorPanels.Where(VisibleTarget).OrderBy(panel=>panel.ViewId).FirstOrDefault();if(selected==null)return;
            if(initialLayers.Count==0)foreach(var panel in owner.TensorPanels.Where(IsMriSlice))initialLayers[panel.ViewId]=panel.LayerIndex;
            target=selected;var session=sourceSession;var recording=sourceRecording;long generation=sourceGeneration,request=sourceRequest;
            var node=new GameObject("MRI slice slider guidance");node.transform.SetParent(transform,false);annotation=node.AddComponent<FeatureAnnotation>();
            annotation.Initialize(owner.view,owner.theme,UiLocalization.Text("Explore the layers"),UiLocalization.Text("Drag this slider to reveal the scan."),()=>selected.transform.TransformPoint(TensorPanelRenderer.SliceRect.center),.025f,()=>selected.transform.up*.12f);
            annotation.OutlineRectangle(selected.transform,TensorPanelRenderer.SliceRect);
            annotation.VisibilityConstraint=()=>SameSource(session,recording,generation,request)&&ReferenceEquals(target,selected)&&VisibleTarget(selected);
            annotation.Show();
        }
        void OnDisable()=>DropAnnotation();
        void OnDestroy()=>DropAnnotation();
    }
}
