using System;
using System.Collections.Generic;
using System.Linq;
using RerunXR.Client;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        long? pointTarget;
        string pointTimeline;
        long pointAwaitRevision = -1, pointSceneRevision = -1;
        bool pointSeekPending;
        /// <summary>Keep a complete front epoch while waiting for an exact replacement.
        /// Source reset/hide use ReleasePointPresentation and still clear immediately.</summary>
        void CancelPointPresentation(string timeline = null, long? target = null)
        {
            if(Session?.IsLocal==true)return;
            pointSceneRevision = -1;
            pointSeekPending = Session != null;
            pointAwaitRevision = Session?.SceneRevision ?? -1;
            pointTarget = target; pointTimeline = timeline;
        }
        bool PreparePointPresentation(IEnumerable<SceneEntity> representations)
        {
            if (pointSeekPending)
            {
                var newer = Session.PresentationSceneRevision != pointAwaitRevision;
                var targetMatches = !pointTarget.HasValue || Session.Scene.MatchesCursor(pointTimeline, pointTarget.Value);
                if (!newer || !targetMatches) return false;
                pointSeekPending = false; pointTarget = null; pointTimeline = null;
            }
            var mode = Session.Timeline.Current.mode;
            points.SetPresentationContinuity(!Session.IsLocal);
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
            points.ClearPresentationEpochs();
            pointTarget = null; pointTimeline = null; pointSeekPending = false;
            pointAwaitRevision = pointSceneRevision = -1;
            Session?.ReleasePresentationResources("points");
        }
    }
}
