using System;
using System.Collections.Generic;
using System.Linq;
using RerunXR.Client;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        readonly SceneAcceptanceBarrier pointAcceptance=new SceneAcceptanceBarrier();
        long pointSceneRevision = -1;
        bool pointSeekPending;
        /// <summary>Keep a complete front epoch while waiting for an exact replacement.
        /// Source reset/hide use ReleasePointPresentation and still clear immediately.</summary>
        void CancelPointPresentation(string timeline = null, long? target = null)
        {
            if(Session?.IsLocal==true)return;
            points.CancelPendingPresentation();Session?.RetainPresentationResources("points",points.RetainedPointResources);
            pointSceneRevision = -1;
            pointSeekPending = Session != null;
            pointAcceptance.Begin(timeline,target,Session?.SceneRevision??-1);
        }
        bool PreparePointPresentation(IEnumerable<SceneEntity> representations)
        {
            if (pointSeekPending)
            {
                if (!pointAcceptance.Covers(Session.Scene.Timeline,Session.PresentationSceneRevision)) return false;
                pointSeekPending = false;
            }
            points.SetPresentationContinuity(!Session.IsLocal);
            points.SetLiveMode(Session.Timeline.Current.mode=="follow_live");
            if (pointSceneRevision != Session.PresentationSceneRevision || meshMembershipDirty)
            {
                points.SetScene(representations);
                pointSceneRevision = Session.PresentationSceneRevision;
            }
            Session.RetainPresentationResources("points", points.RetainedPointResources);
            return true;
        }
        void ReleasePointPresentation()
        {
            points.ClearPresentationEpochs();points.ResetQuality();
            pointSeekPending = false;
            pointSceneRevision = -1;
            Session?.ReleasePresentationResources("points");
        }
    }
}
