using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Assistant;
using UnityEngine;
namespace RerunXR.Presentation
{
    /// <summary>Owner-thread application bridge; source and turn identities never come from model arguments.</summary>
    internal sealed class AssistantWorkspaceActions:IAssistantWorkspaceActions
    {
        readonly WorkspacePresenter owner;
        public AssistantWorkspaceActions(WorkspacePresenter owner){this.owner=owner;}
        public JObject State()=>owner.AssistantWorkspaceState();
        public Task<JToken> ExecuteAsync(AssistantToolContext context,AssistantWorkspaceRequest request,CancellationToken cancellation)=>owner.AssistantControlWorkspace(context,request,cancellation);
    }
    public static class WorkspaceAssistantControl
    {
        static bool Finite(float value)=>!float.IsNaN(value)&&!float.IsInfinity(value);
        static bool Finite(Vector3 value)=>Finite(value.x)&&Finite(value.y)&&Finite(value.z);
        static float Scalar(double value){float result=(float)value;if(!Finite(result)||value!=0&&result==0)throw new ArgumentException("Workspace update is not representable");return result;}
        public sealed class Prepared
        {
            readonly WorkspaceSpatialPresentation spatial;
            readonly Vector3 oldCenter,oldOffset,newCenter,newOffset;
            readonly float oldPlatformYaw,oldYaw,oldScale,oldRadius,newScale,newRadius;
            readonly bool oldPin,newPin;
            readonly bool platform;
            internal Prepared(WorkspaceSpatialPresentation spatial,Vector3 center,Vector3 offset,float scale,float radius,bool pin,bool platform){
                this.spatial=spatial;oldCenter=spatial.PlatformCenter;oldOffset=spatial.ContentOffset;oldPlatformYaw=spatial.PlatformYaw;oldYaw=spatial.ContentYaw;oldScale=spatial.ContentScale;oldRadius=spatial.RadiusMultiplier;oldPin=spatial.SubjectPinned;
                newCenter=center;newOffset=offset;newScale=scale;newRadius=radius;newPin=pin;this.platform=platform;
            }
            public bool Unchanged=>spatial.Initialized&&spatial.PlatformCenter.Equals(oldCenter)&&spatial.ContentOffset.Equals(oldOffset)&&spatial.PlatformYaw==oldPlatformYaw&&spatial.ContentYaw==oldYaw&&spatial.ContentScale==oldScale&&spatial.RadiusMultiplier==oldRadius&&spatial.SubjectPinned==oldPin;
            public void Apply(){
                if(!Unchanged)throw new OperationCanceledException("Workspace changed after validation");
                if(platform){spatial.SetPlatformPose(newCenter,oldPlatformYaw);if(!spatial.PlatformCenter.Equals(newCenter))throw new OperationCanceledException("Workspace placement changed after validation");}
                else if(!spatial.TrySetContentState(newOffset,oldYaw,newScale,newPin))throw new OperationCanceledException("Workspace content changed after validation");
                spatial.SetRadiusMultiplier(newRadius);spatial.AcceptInteraction();spatial.ClearPreview();
            }
        }
        /// <summary>Pure validation before action admission; the resulting owner update commits atomically.</summary>
        public static Prepared Prepare(WorkspaceSpatialPresentation spatial,AssistantWorkspaceRequest request,Quaternion viewerYaw,bool pinAvailable)
        {
            if(spatial==null||!spatial.Initialized)throw new NotSupportedException("No ready 3D workspace");
            var center=spatial.PlatformCenter;var offset=spatial.ContentOffset;float scale=spatial.ContentScale,radius=spatial.RadiusMultiplier;bool pin=spatial.SubjectPinned,platform=false;
            if(request.Operation==AssistantWorkspaceOperation.Pin){if(!pinAvailable)throw new NotSupportedException("This recording has no subject pin");pin=request.Pinned;}
            else if(request.Operation==AssistantWorkspaceOperation.Scale){
                float value=Scalar(request.Value*(request.Relative?(request.Target=="data"?scale:radius):1));
                if(value<=0)throw new ArgumentException("Scale must be positive and representable");
                if(request.Target=="circle"){
                    if(value<.01f/spatial.DefaultRadius||value>2.5f)throw new ArgumentException("Circle radius must be at least one centimetre and at most 250 percent of its fitted radius");
                    radius=value;
                }else scale=value;
            }else if(request.Operation==AssistantWorkspaceOperation.Move){
                var delta=viewerYaw*new Vector3(Scalar(request.Right),Scalar(request.Up),Scalar(request.Forward));
                if(!Finite(delta))throw new ArgumentException("Workspace displacement overflows");
                if(request.Target=="circle"){
                    center+=delta;platform=true;
                }else{
                    offset+=Quaternion.Inverse(Quaternion.Euler(0,spatial.PlatformYaw,0))*delta;
                    if(!delta.Equals(Vector3.zero))pin=false;
                }
            }else throw new ArgumentException("Unsupported workspace operation");
            if(platform?!spatial.CanSetPlatformPose(center,spatial.PlatformYaw):!spatial.CanSetContentState(offset,spatial.ContentYaw,scale,pin))throw new ArgumentException("Workspace transform would overflow");
            return new Prepared(spatial,center,offset,scale,radius,pin,platform);
        }
        public static void Apply(WorkspaceSpatialPresentation spatial,AssistantWorkspaceRequest request,Quaternion viewerYaw,bool pinAvailable)=>Prepare(spatial,request,viewerYaw,pinAvailable).Apply();
    }
}
