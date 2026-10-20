using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RerunXR.Presentation;

namespace RerunXR.Spikes.Editor
{
    // Runs after the existing timeline/hide/reopen checks, then captures reduced RGB-D.
    public static class DepthFormatVerification
    {
        static int phase;
        static long revision;
        static Task request;
        public static bool Advance(WorkspacePresenter presenter)
        {
            var session = presenter.Session;
            if (request != null && request.IsFaulted) request.GetAwaiter().GetResult();
            if (phase == 0)
            {
                revision = session.SceneRevision;
                request = session.SendAsync(new { type="budget_request", budgets=new {max_depth_px=768}},CancellationToken.None);
                phase=1; return false;
            }
            if (session.SceneRevision <= revision || presenter.Loading) return false;
            if (phase == 1)
            {
                var depth = session.Scene.Entities.Values.Single(e=>e.kind=="depth");
                Require((int)depth.Parameters["sample_stride"]==2 && depth.density.delivered==768,"Reduced depth budget was not applied");
                revision=session.SceneRevision; presenter.SeekFraction(.2); phase=2; return false;
            }
            if (phase == 2)
            {
                Require(session.Timeline.Current.t==4 && session.Scene.Entities.Values.All(e=>e.kind!="depth"),"Encoded depth clear was crossed");
                Require(session.Scene.Entities.Values.Any(e=>e.kind=="image"),"Depth clear removed color");
                revision=session.SceneRevision; presenter.SeekFraction(.15); phase=3; return false;
            }
            if (phase == 3)
            {
                var depth=session.Scene.Entities.Values.Single(e=>e.kind=="depth");
                var image=session.Scene.Entities.Values.Single(e=>e.kind=="image");
                Require(session.Timeline.Current.t==3 && (long)depth.Parameters["sample_time"]==0 && (long)image.Parameters["sample_time"]==3,"Reverse scrub lost independent rate grids");
                revision=session.SceneRevision; presenter.SeekFraction(1); phase=4; return false;
            }
            Require(session.Timeline.Current.t==20,"Final format replay cursor mismatch");
            var final=session.Scene.Entities.Values.Single(e=>e.kind=="depth");
            Require((string)final.Parameters["source_format"]=="rvl-u16" && (string)final.Parameters["reduction_method"]=="lower-median-valid-block","Depth format/reduction metadata mismatch");
            return true;
        }
        static void Require(bool value,string reason) {if(!value) throw new InvalidOperationException(reason);}
    }
}
