#if UNITY_EDITOR
using System;
using RerunXR.Client.Assistant;
using RerunXR.Presentation;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    public static class AssistantWorkspaceVerification
    {
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException("Assistant workspace: "+message);}
        static void Reject(Action action){try{action();}catch(ArgumentException){return;}catch(NotSupportedException){return;}throw new InvalidOperationException("Invalid workspace command admitted");}
        public static void Check(){
            var spatial=new WorkspaceSpatialPresentation();spatial.Initialize(new Vector3(0,1,1),0,.3f,new Vector3(.2f,-.1f,.3f),1);
            spatial.SetSubjectAnchor(new Vector3(.3f,.1f,.4f),true);
            WorkspaceAssistantControl.Apply(spatial,new AssistantWorkspaceRequest(AssistantWorkspaceOperation.Scale,value:8),Quaternion.identity,true);
            Need(spatial.ContentScale==8&&spatial.RadiusMultiplier==1&&spatial.SubjectPinned,"Data scale changed circle or released PIN");
            WorkspaceAssistantControl.Apply(spatial,new AssistantWorkspaceRequest(AssistantWorkspaceOperation.Move,"circle",right:.1,up:.2,forward:.3),Quaternion.Euler(0,90,0),true);
            Need(Vector3.Distance(spatial.PlatformCenter,new Vector3(.3f,1.2f,.9f))<.00001f&&spatial.SubjectPinned,"Circle translation axes or pin preservation failed");
            var prior=spatial.ContentOffset;
            WorkspaceAssistantControl.Apply(spatial,new AssistantWorkspaceRequest(AssistantWorkspaceOperation.Move,right:.1),Quaternion.identity,true);
            Need(!spatial.SubjectPinned&&Vector3.Distance(spatial.ContentOffset,prior+Vector3.right*.1f)<.00001f,"Data translation failed to release PIN");
            WorkspaceAssistantControl.Apply(spatial,new AssistantWorkspaceRequest(AssistantWorkspaceOperation.Scale,"circle",false,2.5),Quaternion.identity,true);
            Need(spatial.RadiusMultiplier==2.5f&&spatial.ContentScale==8,"Circle size changed data size");
            var offset=spatial.ContentOffset;float oldScale=spatial.ContentScale;
            Reject(()=>WorkspaceAssistantControl.Apply(spatial,new AssistantWorkspaceRequest(AssistantWorkspaceOperation.Scale,value:double.MaxValue),Quaternion.identity,true));
            Reject(()=>WorkspaceAssistantControl.Apply(spatial,new AssistantWorkspaceRequest(AssistantWorkspaceOperation.Move,right:double.Epsilon),Quaternion.identity,true));
            Reject(()=>WorkspaceAssistantControl.Apply(spatial,new AssistantWorkspaceRequest(AssistantWorkspaceOperation.Scale,"circle",false,2.5001),Quaternion.identity,true));
            Reject(()=>WorkspaceAssistantControl.Apply(spatial,new AssistantWorkspaceRequest(AssistantWorkspaceOperation.Pin,pinned:true),Quaternion.identity,false));
            Need(spatial.ContentOffset==offset&&spatial.ContentScale==oldScale&&spatial.RadiusMultiplier==2.5f&&!spatial.SubjectPinned,"Rejected command corrupted current state");
            WorkspaceAssistantControl.Apply(spatial,new AssistantWorkspaceRequest(AssistantWorkspaceOperation.Scale,relative:false,value:float.Epsilon),Quaternion.identity,true);
            Need(spatial.ContentScale==float.Epsilon,"Tiny positive data scale was clamped");
            var extreme=new WorkspaceSpatialPresentation();extreme.Initialize(new Vector3(float.MaxValue*.8f,0,0),0,.3f,Vector3.zero,1);extreme.SetSubjectAnchor(Vector3.one,true);var before=extreme.ContentOffset;
            Reject(()=>WorkspaceAssistantControl.Apply(extreme,new AssistantWorkspaceRequest(AssistantWorkspaceOperation.Move,right:(double)(float.MaxValue*.6f)),Quaternion.identity,true));
            Need(extreme.SubjectPinned&&extreme.ContentOffset.Equals(before),"Overflowing data move released PIN or changed offset");
            Reject(()=>WorkspaceAssistantControl.Apply(extreme,new AssistantWorkspaceRequest(AssistantWorkspaceOperation.Move,"circle",right:(double)(float.MaxValue*.6f)),Quaternion.identity,true));
            Debug.Log("RERUN_XR_ASSISTANT_WORKSPACE_PASS");
        }
    }
}
#endif
