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
        /// <summary>Known seeks clear immediately. The old authoritative scene
        /// cannot refill the presentation while its replacement is preparing.</summary>
        void CancelPointPresentation(string timeline = null, long? target = null)
        {
            if(Session?.IsLocal==true)return;
            points.ClearPresentationEpochs();
            pointSceneRevision = -1;
            pointSeekPending = Session != null;
            pointAwaitRevision = Session?.SceneRevision ?? -1;
            pointTarget = target; pointTimeline = timeline;
            Session?.ReleasePresentationResources("points");
        }
        bool PreparePointPresentation(IEnumerable<SceneEntity> representations)
        {
            if (pointSeekPending)
            {
                var newer = Session.SceneRevision != pointAwaitRevision;
                var targetMatches = !pointTarget.HasValue || Session.Scene.MatchesCursor(pointTimeline, pointTarget.Value);
                if (!newer || !targetMatches) return false;
                pointSeekPending = false; pointTarget = null; pointTimeline = null;
            }
            var mode = Session.Timeline.Current.mode;
            points.SetPresentationContinuity(!Session.IsLocal && (mode == "playing" || mode == "follow_live"));
            if (pointSceneRevision != Session.SceneRevision || meshMembershipDirty)
            {
                points.SetScene(representations);
                pointSceneRevision = Session.SceneRevision;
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
