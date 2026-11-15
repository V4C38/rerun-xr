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
        /// <summary>Validate complete updates before mutation. UI transforms remain owned by the shared spatial owner.</summary>
        public static void Apply(WorkspaceSpatialPresentation spatial,AssistantWorkspaceRequest request,Quaternion viewerYaw,bool pinAvailable)
        {
            if(spatial==null||!spatial.Initialized)throw new NotSupportedException("No ready 3D workspace");
            if(request.Operation==AssistantWorkspaceOperation.Pin){if(!pinAvailable)throw new NotSupportedException("This recording has no subject pin");spatial.SetSubjectPin(request.Pinned);if(spatial.SubjectPinned!=request.Pinned)throw new ArgumentException("Subject pin transform would overflow");}
            else if(request.Operation==AssistantWorkspaceOperation.Scale){
                float value=Scalar(request.Value*(request.Relative?(request.Target=="data"?spatial.ContentScale:spatial.RadiusMultiplier):1));
                if(value<=0)throw new ArgumentException("Scale must be positive and representable");
                if(request.Target=="circle"){
                    if(value<.01f/spatial.DefaultRadius||value>2.5f)throw new ArgumentException("Circle radius must be at least one centimetre and at most 250 percent of its fitted radius");
                    spatial.SetRadiusMultiplier(value);
                }else{
                    float previous=spatial.ContentScale;spatial.SetContentScale(value);
                    if(spatial.ContentScale!=value){if(spatial.ContentScale!=previous)throw new InvalidOperationException("Rejected update changed scale");throw new ArgumentException("Data scale transform would overflow");}
                }
            }else if(request.Operation==AssistantWorkspaceOperation.Move){
                var delta=viewerYaw*new Vector3(Scalar(request.Right),Scalar(request.Up),Scalar(request.Forward));
                if(!Finite(delta))throw new ArgumentException("Workspace displacement overflows");
                if(request.Target=="circle"){
                    var center=spatial.PlatformCenter+delta;if(!Finite(center))throw new ArgumentException("Workspace position overflows");spatial.SetPlatformPose(center,spatial.PlatformYaw);if(!spatial.PlatformCenter.Equals(center))throw new ArgumentException("Workspace position transform would overflow");
                }else{
                    var offset=spatial.ContentOffset+Quaternion.Inverse(Quaternion.Euler(0,spatial.PlatformYaw,0))*delta;
                    if(!Finite(offset))throw new ArgumentException("Content offset overflows");
                    bool pinned=delta.Equals(Vector3.zero)&&spatial.SubjectPinned;
                    if(!spatial.TrySetContentPoseAndPin(offset,spatial.ContentYaw,pinned))throw new ArgumentException("Content movement transform would overflow");
                }
            }else throw new ArgumentException("Unsupported workspace operation");
            spatial.AcceptInteraction();spatial.ClearPreview();
        }
    }
}
