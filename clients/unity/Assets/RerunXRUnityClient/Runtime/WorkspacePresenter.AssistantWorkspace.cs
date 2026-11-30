using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Client.Assistant;
using UnityEngine;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        static JArray WorkspaceVector(Vector3 v)=>new JArray(v.x,v.y,v.z);
        bool AssistantPinAnchorAvailable()=>ActivePresentationProfile.PinAvailable&&TryRecordedSubjectLocalAnchor(out _);
        bool AssistantWorkspacePresentationAdmitted=>localOpenCancellation==null&&ConnectionWizard?.OpeningRecording!=true&&Ready&&Session!=null&&SpatialPresentation?.Initialized==true&&Onboarding?.Restricted!=true&&motion.requested&&motion.ContentReady&&!motion.OpeningHeld&&motion.Visibility==WorkspaceVisibility.Shown&&motion.Opacity>=.999f&&!motion.MenuSuspended&&motion.MenuVisibility>=.999f&&!motion.manipulating&&SpatialPresentation.PresentedClip.Enabled;
        internal JObject AssistantWorkspaceState(){
            var spatial=SpatialPresentation;bool ready=Ready&&Session!=null&&spatial?.Initialized==true;
            bool visible=ready&&AssistantWorkspacePresentationAdmitted&&AssistantHasPresentedSpatialContent;
            return new JObject{
                ["ready"]=ready,["source_opening"]=localOpenCancellation!=null||ConnectionWizard?.OpeningRecording==true,["can_control"]=ready&&OpeningComplete&&AssistantWorkspacePresentationAdmitted,["source_content_presented"]=visible,
                ["recording_id"]=ActiveExampleId,["data_scale"]=ready?(JToken)spatial.ContentScale:JValue.CreateNull(),["presented_data_scale"]=ready?(JToken)motion.PresentedScale:JValue.CreateNull(),
                ["fitted_data_scale"]=ready&&motion.PanelAnchorReferenceScale>0?(JToken)motion.PanelAnchorReferenceScale:JValue.CreateNull(),["data_fitted_multiplier"]=ready&&motion.PanelAnchorReferenceScale>0?(JToken)((double)spatial.ContentScale/motion.PanelAnchorReferenceScale):JValue.CreateNull(),
                ["content_offset_metres"]=ready?WorkspaceVector(spatial.ContentOffset):null,["content_yaw_degrees"]=ready?(JToken)spatial.ContentYaw:JValue.CreateNull(),
                ["circle_center_world_metres"]=ready?WorkspaceVector(spatial.PlatformCenter):null,["circle_radius_multiplier"]=ready?(JToken)spatial.RadiusMultiplier:JValue.CreateNull(),
                ["circle_radius_metres"]=ready?(JToken)(spatial.DefaultRadius*spatial.RadiusMultiplier):JValue.CreateNull(),["presented_circle_radius_metres"]=ready?(JToken)spatial.PresentedClip.Radius:JValue.CreateNull(),
                ["circle_maximum_multiplier"]=2.5,["data_scale_domain"]="positive finite representable values; transform overflow rejected; no application minimum or maximum",
                ["pin_available"]=ready&&ActivePresentationProfile.PinAvailable,["pin_anchor_available"]=ready&&AssistantPinAnchorAvailable(),["pinned"]=ready&&spatial.SubjectPinned,["subject_anchor_path"]=ready?ActivePresentationProfile.SubjectAnchorPath:null,
                ["position_axes"]="moves use viewer horizontal right/forward and gravity up in metres; assistant data up_m must be zero; an existing manual data height is preserved",
                ["clipping"]=new JObject{["kind"]="world_up_infinite_height_cylinder",["center_world_metres"]=ready?WorkspaceVector(spatial.PresentedClip.Center):null,["radius_metres"]=ready?(JToken)spatial.PresentedClip.Radius:JValue.CreateNull(),["enabled"]=ready&&spatial.PresentedClip.Enabled,["effect"]="Data outside the horizontal radius is clipped, regardless of height. Moving data inside the circle can hide it; move the whole circle to reposition the workspace in the room."},
                ["visibility_evidence_scope"]="source_content_presented verifies at least one current recorded 3D source primitive; unrelated floating panels do not prove a data transform is visible; settled transforms alone do not prove content visibility or that every source is visible",
                ["source_units_unchanged"]=true,["user_head_pose_unchanged"]=true
            };
        }
        sealed class AssistantPreparedWorkspaceUpdate:IAssistantWorkspaceUpdate
        {
            readonly WorkspacePresenter owner;readonly WorkspaceSpatialPresentation spatial;readonly RerunXRSession session;readonly long generation,presentationRequest;
            readonly WorkspaceAssistantControl.Prepared prepared;readonly AssistantWorkspaceRequest request;
            bool applied;float scale,radiusMultiplier,yaw,platformYaw;Vector3 center,offset;bool pinned;
            internal AssistantPreparedWorkspaceUpdate(WorkspacePresenter owner,WorkspaceAssistantControl.Prepared prepared,AssistantWorkspaceRequest request){
                this.owner=owner;this.prepared=prepared;this.request=request;spatial=owner.SpatialPresentation;session=owner.Session;generation=session.SourceGeneration;presentationRequest=owner.SourcePresentationRequest;
            }
            bool SameRequestedState()=>spatial.ContentScale==scale&&spatial.RadiusMultiplier==radiusMultiplier&&spatial.PlatformCenter.Equals(center)&&spatial.ContentYaw==yaw&&spatial.PlatformYaw==platformYaw&&spatial.SubjectPinned==pinned&&(pinned||spatial.ContentOffset.Equals(offset));
            public bool IsCurrent=>owner!=null&&owner.Session==session&&session.SourceGeneration==generation&&owner.SourcePresentationRequest==presentationRequest&&owner.SpatialPresentation==spatial&&(applied?SameRequestedState():prepared.Unchanged);
            public bool PresentationAdmitted=>owner!=null&&owner.AssistantWorkspacePresentationAdmitted;
            public bool SourceContentPresented=>PresentationAdmitted&&owner.AssistantHasPresentedSpatialContent;
            public bool TransformSettled {
                get{
                    if(!applied||!PresentationAdmitted)return false;var motion=owner.motion;
                    var wantedRotation=Quaternion.Euler(0,spatial.PlatformYaw+spatial.ContentYaw,0);
                    var wantedOrigin=spatial.PresentedClip.Center+Quaternion.Euler(0,spatial.PlatformYaw,0)*spatial.ContentOffset-wantedRotation*(spatial.BottomPivot*motion.PresentedScale);
                    return motion.PoseAtRest&&motion.PresentedScale>0&&Math.Abs((double)motion.PresentedScale-scale)<=Math.Abs((double)scale)*.001&&Quaternion.Angle(motion.PresentedRotation,wantedRotation)<.01f&&Vector3.Distance(motion.PresentedPosition,wantedOrigin)<.0001f&&Mathf.Abs(spatial.PresentedClip.Radius-spatial.DefaultRadius*radiusMultiplier)<=.0001f&&Vector3.Distance(spatial.PresentedClip.Center,center)<=.0001f;
                }
            }
            public void Apply(){
                if(!IsCurrent||!PresentationAdmitted)throw new OperationCanceledException("Workspace presentation superseded");
                prepared.Apply();spatial.ApplyRequested(owner.motion);scale=spatial.ContentScale;radiusMultiplier=spatial.RadiusMultiplier;center=spatial.PlatformCenter;offset=spatial.ContentOffset;yaw=spatial.ContentYaw;platformYaw=spatial.PlatformYaw;pinned=spatial.SubjectPinned;applied=true;
            }
            public JObject Evidence(){var evidence=owner.AssistantWorkspaceState();evidence["source_generation"]=generation;evidence["source_presentation_request"]=presentationRequest;evidence["operation"]=request.Operation.ToString();evidence["target"]=request.Target;return evidence;}
        }
        internal Task<JToken> AssistantControlWorkspace(AssistantToolContext context,AssistantWorkspaceRequest request,CancellationToken cancellation)
            =>AssistantWorkspaceExecution.RunAsync(context,()=>{
                if((bool?)AssistantWorkspaceState()["can_control"]!=true||view==null)throw new NotSupportedException("Close the menu and wait for recording presentation; hand manipulation must finish first");
                if(request.Operation==AssistantWorkspaceOperation.Pin&&request.Pinned&&!AssistantPinAnchorAvailable())throw new NotSupportedException("The source-bound subject anchor is unavailable at this cursor");
                var forward=Vector3.ProjectOnPlane(view.transform.forward,Vector3.up).normalized;
                if(forward.sqrMagnitude<.01f)forward=Vector3.Cross(Vector3.ProjectOnPlane(view.transform.right,Vector3.up),Vector3.up).normalized;
                if(forward.sqrMagnitude<.01f)throw new NotSupportedException("Horizontal viewing direction is unavailable");
                var prepared=WorkspaceAssistantControl.Prepare(SpatialPresentation,request,Quaternion.LookRotation(forward,Vector3.up),ActivePresentationProfile.PinAvailable);
                return new AssistantPreparedWorkspaceUpdate(this,prepared,request);
            },AssistantWaitForFrame,cancellation);
    }
}
