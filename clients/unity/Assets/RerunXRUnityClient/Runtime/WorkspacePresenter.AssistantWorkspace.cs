using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Assistant;
using UnityEngine;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        static JArray WorkspaceVector(Vector3 v)=>new JArray(v.x,v.y,v.z);
        bool AssistantPinAnchorAvailable(){
            var profile=ActivePresentationProfile;if(!profile.PinAvailable||string.IsNullOrEmpty(profile.SubjectAnchorPath))return false;
            var target=RecordedLabels.FirstOrDefault(label=>label.Path==profile.SubjectAnchorPath)??new RecordedLabelTarget(profile.SubjectAnchorPath,"Recording subject","录制主体",true);
            return TryRecordedLabelAnchor(target,out _,out _);
        }
        internal JObject AssistantWorkspaceState(){
            var spatial=SpatialPresentation;bool ready=Ready&&Session!=null&&spatial?.Initialized==true;
            return new JObject{
                ["ready"]=ready,["can_control"]=ready&&OpeningComplete&&Onboarding?.Restricted!=true&&motion.Visibility==WorkspaceVisibility.Shown&&motion.requested&&!motion.MenuSuspended&&motion.MenuVisibility>=.999f&&!motion.manipulating&&!motion.OpeningHeld&&motion.ContentReady,
                ["recording_id"]=ActiveExampleId,["data_scale"]=ready?(JToken)spatial.ContentScale:JValue.CreateNull(),["presented_data_scale"]=ready?(JToken)motion.PresentedScale:JValue.CreateNull(),
                ["fitted_data_scale"]=ready&&motion.PanelAnchorReferenceScale>0?(JToken)motion.PanelAnchorReferenceScale:JValue.CreateNull(),["data_fitted_multiplier"]=ready&&motion.PanelAnchorReferenceScale>0?(JToken)((double)spatial.ContentScale/motion.PanelAnchorReferenceScale):JValue.CreateNull(),
                ["content_offset_metres"]=ready?WorkspaceVector(spatial.ContentOffset):null,["content_yaw_degrees"]=ready?(JToken)spatial.ContentYaw:JValue.CreateNull(),
                ["circle_center_world_metres"]=ready?WorkspaceVector(spatial.PlatformCenter):null,["circle_radius_multiplier"]=ready?(JToken)spatial.RadiusMultiplier:JValue.CreateNull(),
                ["circle_radius_metres"]=ready?(JToken)(spatial.DefaultRadius*spatial.RadiusMultiplier):JValue.CreateNull(),["presented_circle_radius_metres"]=ready?(JToken)spatial.PresentedClip.Radius:JValue.CreateNull(),
                ["circle_maximum_multiplier"]=2.5,["data_scale_domain"]="positive finite representable values; transform overflow rejected; no application minimum or maximum",
                ["pin_available"]=ready&&ActivePresentationProfile.PinAvailable,["pin_anchor_available"]=ready&&AssistantPinAnchorAvailable(),["pinned"]=ready&&spatial.SubjectPinned,["subject_anchor_path"]=ready?ActivePresentationProfile.SubjectAnchorPath:null,
                ["position_axes"]="moves use viewer horizontal right/forward and gravity up in metres; data up is fixed to zero",
                ["source_units_unchanged"]=true,["user_head_pose_unchanged"]=true
            };
        }
        internal async Task<JToken> AssistantControlWorkspace(AssistantToolContext context,AssistantWorkspaceRequest request,CancellationToken cancellation){
            cancellation.ThrowIfCancellationRequested();if(!context.IsCurrent)throw new OperationCanceledException(cancellation);
            if((bool?)AssistantWorkspaceState()["can_control"]!=true||view==null)throw new NotSupportedException("Close the menu and wait for recording presentation; hand manipulation must finish first");
            if(request.Operation==AssistantWorkspaceOperation.Pin&&request.Pinned&&!AssistantPinAnchorAvailable())throw new NotSupportedException("The source-bound subject anchor is unavailable at this cursor");
            UpdateRecordedSubjectPin();
            var session=Session;long generation=session.SourceGeneration;var spatial=SpatialPresentation;
            var forward=Vector3.ProjectOnPlane(view.transform.forward,Vector3.up).normalized;if(forward.sqrMagnitude<.01f)forward=Vector3.forward;
            // All validation occurs before the request mutates the shared owner.
            string id="workspace-action-"+Guid.NewGuid().ToString("N");
            if(!context.TryFocus(new AssistantFocus(id,"Recording presentation",AssistantTargetKind.Ui))||!context.TryRegisterAction(id))throw new OperationCanceledException(cancellation);
            context.TryReceipt(id,PresentationStatus.Preparing);
            try{
                cancellation.ThrowIfCancellationRequested();if(!context.IsCurrent)throw new OperationCanceledException(cancellation);
                WorkspaceAssistantControl.Apply(spatial,request,Quaternion.LookRotation(forward,Vector3.up),ActivePresentationProfile.PinAvailable);
                spatial.ApplyRequested(motion);
                var expectedScale=spatial.ContentScale;var expectedMultiplier=spatial.RadiusMultiplier;var expectedRadius=spatial.DefaultRadius*expectedMultiplier;var expectedCenter=spatial.PlatformCenter;var expectedOffset=spatial.ContentOffset;var expectedYaw=spatial.ContentYaw;var expectedPlatformYaw=spatial.PlatformYaw;bool expectedPin=spatial.SubjectPinned;
                bool Current()=>context.IsCurrent&&Session==session&&session.SourceGeneration==generation&&SpatialPresentation==spatial;
                bool StateUnchanged()=>spatial.ContentScale==expectedScale&&spatial.RadiusMultiplier==expectedMultiplier&&spatial.PlatformCenter==expectedCenter&&spatial.SubjectPinned==expectedPin&&spatial.ContentYaw==expectedYaw&&spatial.PlatformYaw==expectedPlatformYaw&&(expectedPin||spatial.ContentOffset==expectedOffset);
                bool SettledContent(){
                    var wantedRotation=Quaternion.Euler(0,spatial.PlatformYaw+spatial.ContentYaw,0);
                    var wantedOrigin=spatial.PresentedClip.Center+Quaternion.Euler(0,spatial.PlatformYaw,0)*spatial.ContentOffset-wantedRotation*(spatial.BottomPivot*motion.PresentedScale);
                    return Quaternion.Angle(motion.PresentedRotation,wantedRotation)<.01f&&Vector3.Distance(motion.PresentedPosition,wantedOrigin)<.0001f;
                }
                bool shown=await AssistantWaitForFrame(()=>StateUnchanged()&&SettledContent()&&!motion.manipulating&&!motion.MenuSuspended&&motion.MenuVisibility>=.999f&&motion.PoseAtRest&&motion.PresentedScale>0&&Math.Abs((double)motion.PresentedScale-expectedScale)<=Math.Abs((double)expectedScale)*.001&&Mathf.Abs(spatial.PresentedClip.Radius-expectedRadius)<=.0001f&&Vector3.Distance(spatial.PresentedClip.Center,expectedCenter)<=.0001f,()=>Current()&&StateUnchanged(),cancellation);
                if(!Current())throw new OperationCanceledException(cancellation);
                var evidence=AssistantWorkspaceState();evidence["source_generation"]=generation;evidence["operation"]=request.Operation.ToString();evidence["target"]=request.Target;
                context.TryReceipt(id,shown?PresentationStatus.Presented:PresentationStatus.Failed,shown?null:"Presentation changed or did not settle",evidence);
                return new JObject{["action_id"]=id,["presented"]=shown,["evidence"]=evidence};
            }catch(OperationCanceledException){if(context.IsCurrent)context.TryReceipt(id,PresentationStatus.Canceled);throw;}
            catch{if(context.IsCurrent)context.TryReceipt(id,PresentationStatus.Failed,"Workspace request rejected or presentation failed");throw;}
        }
    }
}
