using System;
using System.Collections.Generic;
using System.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    public static class TimelineInteractionVerification
    {
        static int phase, cycles;
        static long revision;
        static string expectedTimeline;
        static IReadOnlyDictionary<PresentationKey, SceneEntity> retained;
        static ulong blob;
        static byte[] bytes;
        static object arena;
        static Texture imageTexture;
        static ulong imageBlob;
        public static bool Advance(WorkspacePresenter presenter)
        {
            var session = presenter.Session; var panel = presenter.Timeline;
            if (session == null || panel == null || !presenter.Ready) return false;
            switch (phase)
            {
                case 0:
                    if (presenter.Loading || !panel.Interactive || presenter.motion.Opacity < .999f) return false;
                    Cycle(presenter); phase = 1; return false;
                case 1:
                    if (session.SceneRevision <= revision || session.ActiveTimeline?.name != expectedTimeline) return false;
                    Require(session.Timeline.Current.t == session.ActiveTimeline.Bounds.Start, "Timeline switch did not use its own range");
                    if (expectedTimeline != "frame") { Cycle(presenter); return false; }
                    Click(panel, new Vector2(TimelinePanel.RailRect.xMax, TimelinePanel.RailRect.center.y));
                    revision = session.SceneRevision; phase = 2; return false;
                case 2:
                    if (session.SceneRevision <= revision || session.Timeline.Current.t != 20 || presenter.Loading) return false;
                    Require(session.Scene.Entities.Values.Where(e => e.kind == "points").Sum(e => e.density.source) == 18, "Rail scrub did not reach frame 20");
                    retained = session.Scene.Entities; revision = session.SceneRevision;
                    blob = retained.Values.First(e => e.kind == "points").blob_ids[0]; bytes = session.Blobs.Get(blob);
                    arena = presenter.points.Residency.Arena;
                    var image = retained.Values.FirstOrDefault(e => e.kind == "image");
                    if (image != null) { imageBlob = image.blob_ids[0]; imageTexture = presenter.images.Get(imageBlob)?.Texture; Require(imageTexture != null,"Image texture is missing before hide"); }
                    Require(bytes != null, "Visible point blob is missing");
                    Click(panel, TimelinePanel.HideRect.center); phase = 3; return false;
                case 3:
                    if (presenter.motion.Visibility != WorkspaceVisibility.Hidden || session.SubscribedViews.Count != 0 || panel.Rendering) return false;
                    if (imageTexture != null) Require(presenter.images.Get(imageBlob)?.Texture == imageTexture,"Hide discarded the image texture");
                    Require(ReferenceEquals(retained, session.Scene.Entities) && revision == session.SceneRevision, "Hide replaced the scene");
                    Require(ReferenceEquals(bytes, session.Blobs.Get(blob)) && presenter.points.Residency.Count == 3, "Hide cleared cached geometry");
                    presenter.Toggle(); phase = 4; return false;
                case 4:
                    if (session.SubscribedViews.Count != 1 || session.SceneRevision <= revision || presenter.Loading || presenter.motion.Opacity < .999f) return false;
                    Require(session.Timeline.Current.t == 20, "Reopening changed the cursor");
                    if (imageTexture != null) Require(presenter.images.Get(imageBlob)?.Texture == imageTexture,"Reopening recreated the image texture");
                    Require(ReferenceEquals(bytes, session.Blobs.Get(blob)) && ReferenceEquals(arena, presenter.points.Residency.Arena), "Reopening rebuilt the cache or arena");
                    Require(presenter.points.Residency.Count == 3, "Reopening lost resident points");
                    phase = 5;
                    Debug.Log("RERUN_XR_TIMELINE_PASS: cycle timelines → ray scrub → hide → retained scene/cache/GPU arena → show");
                    return true;
                default: return true;
            }
        }
        static void Cycle(WorkspacePresenter presenter)
        {
            var session = presenter.Session;
            Require(++cycles <= session.Timelines.Count, "Timeline cycling did not return to frame");
            var index = session.Timelines.ToList().FindIndex(t => t.name == session.Timeline.Current.timeline);
            expectedTimeline = session.Timelines[(index + 1) % session.Timelines.Count].name;
            revision = session.SceneRevision;
            Click(presenter.Timeline, TimelinePanel.TimelineRect.center);
        }
        static void Click(TimelinePanel panel, Vector2 point)
        {
            var ray = panel.RayAt(point); panel.Pointer(ray, true, true);
            Require(panel.Captured, "World-space panel did not capture the pointer");
            panel.Pointer(ray, false, false); Require(!panel.Captured, "Panel did not release the pointer");
        }
        static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    }
}
