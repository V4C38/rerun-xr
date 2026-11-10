using System;
using UnityEngine;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        bool replayPreparationShown;
        string ReplayStatusText
        {
            get {
                var replay=Session?.ReplayState;
                if(replay==null||replay.Ready)return Status;
                if(replay.Failed)return "Replay failed: "+replay.Reason;
                return "Preparing replay · "+replay.Phase.Replace('_',' ')+(replay.TotalChunks>0?" · "+replay.IndexedChunks+"/"+replay.TotalChunks+" chunks":"");
            }
        }
        // Source preparation precedes recording/scene metadata. Its progress
        // must be visible in the world-space panel before geometry is fitted.
        void UpdateReplayPreparation()
        {
            var replay=Session?.ReplayState;
            if(replay==null){replayPreparationShown=false;return;}
            if(replay.Ready){if(replayPreparationShown&&!Ready)Status=UiLocalization.Text("Replay ready · loading visible data…");replayPreparationShown=false;return;}
            if(panelMotion==null||view==null)return;
            if(!replayPreparationShown) {
                var forward=Vector3.ProjectOnPlane(view.transform.forward,Vector3.up).normalized;
                if(forward.sqrMagnitude<.1f)forward=Vector3.forward;
                panelMotion.Place(view.transform.position+forward*1.15f-Vector3.up*.6f,Quaternion.LookRotation(forward).eulerAngles.y);
                replayPreparationShown=true;
            }
            panelMotion.requested=motion.requested;
        }
    }
}
