#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using RerunXR.Presentation;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    sealed class StoreArmPortrait : IDisposable
    {
        readonly WorkspacePresenter owner;
        readonly ExampleHero hero;
        readonly NarrativeScreen narration;
        readonly MotionSystem narrationMotion;
        bool replayRevealed;
        readonly Vector3 armAnchor;
        readonly Vector3 portraitPosition;
        readonly Vector3 workcellCenter;
        readonly Bounds replayBounds;
        readonly float circleRadius;
        readonly float contentScale;
        readonly float timelineSpeed;
        readonly MotionSystem[] panelDrivers;
        readonly Dictionary<Canvas, bool> readmeCanvases = new Dictionary<Canvas, bool>();
        readonly Quaternion portraitFacing;
        const float PortraitDrop = .34f;
        const int PortraitFrames = 50;
        const int ReplayFrames = 85;
        const float LastFrame = PortraitFrames + ReplayFrames - 1;

        public bool Ready => hero.EditorCaptureReady && narration.RevealStarted && narration.ContentSeconds >= 1f;

        public StoreArmPortrait(WorkspacePresenter owner)
        {
            this.owner = owner;
            workcellCenter = owner.MapBase.Center;
            if (!owner.TryRecordedSubjectHighlight(out armAnchor))
                throw new InvalidOperationException("The recorded UR5e depth anchor is unavailable.");

            circleRadius = owner.motion.SpatialPresentation.RadiusMultiplier;
            contentScale = owner.motion.SpatialPresentation.ContentScale;
            timelineSpeed = owner.motion.TimelineDriver?.TransitionSpeed ?? 1;
            var replayPanels = owner.Session.Scene.Representations
                .Where(entity => entity.kind is "image" or "video" or "image_overlay_panel")
                .OrderByDescending(entity => (string)entity.Parameters["entity_path"] == "/world/cameras/side/rgb")
                .Select(entity => entity.view_id)
                .Distinct()
                .Where(viewId => PanelMotion.ViewTransform(viewId)?.GetComponent<RectTransform>() != null)
                .Take(2)
                .ToArray();

            panelDrivers = replayPanels.Select(viewId => PanelMotion.ViewTransform(viewId).GetComponent<MotionSystem>())
                .Where(driver => driver != null)
                .ToArray();
            var radius = owner.MapBase.WorldRadius;
            var bounds = new Bounds(workcellCenter, new Vector3(2 * radius, .12f, 2 * radius));
            bounds.Encapsulate(armAnchor);
            var corners = new Vector3[4];
            foreach (var viewId in replayPanels)
            {
                var rect = (RectTransform)PanelMotion.ViewTransform(viewId);
                rect.GetWorldCorners(corners);
                foreach (var corner in corners)
                    bounds.Encapsulate(corner);
            }
            replayBounds = bounds;
            owner.motion.OpeningHeld = true;

            var camera = owner.view;
            camera.fieldOfView = 39;
            portraitPosition = workcellCenter + new Vector3(.20f, .37f, -1.28f);
            portraitFacing = Quaternion.Euler(0, -14, 0);
            PlaceCamera(0, 0);

            var profile = ExampleIntroduction.For("ur5-hanoi");
            narration = new GameObject("Store reel UR5e introduction", typeof(RectTransform)).AddComponent<NarrativeScreen>();
            narration.Initialize(camera, owner.theme);
            narrationMotion = narration.GetComponent<MotionSystem>();
            PositionNarration();
            narration.Show("Bringing Physical AI to life", null, null, withHero: true);
            narration.ConfigureEditorHeadline(58f, 250f);
            narration.BeginNarrationReveal(narration.NarrationRevision);

            hero = new GameObject("Store reel UR5e model").AddComponent<ExampleHero>();
            hero.Initialize(narration, owner.theme);
            hero.EditorCapturePose = new Pose(armAnchor - Vector3.up * PortraitDrop, portraitFacing);
            hero.EditorCaptureScale = .98f;
            hero.EditorCaptureLabelOffset = (index, target) =>
            {
                float depth = camera.WorldToViewportPoint(target).z;
                return camera.ViewportToWorldPoint(
                    new Vector3(index == 0 ? .18f : .68f, index == 0 ? .50f : .34f, depth)) - target;
            };
            hero.EditorCaptureLabel = index => index == 0 ? "Universal Robots UR5e" : "Robotiq 2F-85 gripper";
            hero.Show(profile);
            narration.ApplyEditorTypewriter(0);
        }

        public void FramePortrait(int frame)
        {
            PlaceCamera(frame / LastFrame, 0);
            PositionNarration();
            narration.ApplyEditorTypewriter(Mathf.Max(0, (frame - 2) / 30f));
        }

        void PositionNarration()
        {
            var camera = owner.view;
            const float depth = 1.42f;
            narrationMotion.SnapPose(camera.ViewportToWorldPoint(new Vector3(.5f, .55f, depth)),
                camera.transform.rotation, .001f, true);
        }

        void PlaceCamera(float progress, float reveal)
        {
            var camera = owner.view;
            var offset = Quaternion.Euler(Mathf.Lerp(-.7f, 1.9f, progress), Mathf.Lerp(0, -11, progress), 0) *
                (portraitPosition - workcellCenter);
            var right = Vector3.Cross(Vector3.up, -offset.normalized).normalized;
            var portraitAim = armAnchor;
            portraitAim.y = Mathf.Lerp(workcellCenter.y, armAnchor.y, .46f);
            portraitAim += right * .055f;

            // The arm sets the horizontal framing. Fit the native panels around it
            // using their real depth, so they keep their perspective during the orbit.
            var direction = offset.normalized;
            var up = Vector3.Cross(-direction, right);
            var fitAim = replayBounds.center - Vector3.up * .09f;
            fitAim += right * Vector3.Dot(armAnchor - fitAim, right) * .92f;
            float verticalTangent = Mathf.Tan(24f * Mathf.Deg2Rad);
            float horizontalTangent = camera.aspect * verticalTangent;
            float distance = offset.magnitude * 1.28f;
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3(
                    (i & 1) == 0 ? replayBounds.min.x : replayBounds.max.x,
                    (i & 2) == 0 ? replayBounds.min.y : replayBounds.max.y,
                    (i & 4) == 0 ? replayBounds.min.z : replayBounds.max.z);
                var relative = corner - fitAim;
                float horizontal = Mathf.Abs(Vector3.Dot(relative, right)) / horizontalTangent;
                float vertical = Mathf.Abs(Vector3.Dot(relative, up)) / verticalTangent;
                float depth = Vector3.Dot(relative, direction);
                distance = Mathf.Max(distance, depth + Mathf.Max(horizontal, vertical) * 1.07f);
            }
            fitAim -= Vector3.up * .10f;
            var widePosition = fitAim + distance * direction;
            camera.transform.position = Vector3.Lerp(workcellCenter + offset, widePosition, reveal);
            camera.transform.LookAt(Vector3.Lerp(portraitAim, fitAim, reveal), Vector3.up);
            camera.fieldOfView = Mathf.Lerp(39, 41.5f, reveal);
        }

        public void RevealReplay(int frame)
        {
            PlaceCamera((frame + PortraitFrames) / LastFrame, Mathf.SmoothStep(0, 1, (frame - 5) / 28f));
            hero.EditorCapturePose = new Pose(
                Vector3.Lerp(armAnchor - Vector3.up * PortraitDrop, armAnchor, Mathf.SmoothStep(0, 1, frame / 20f)),
                portraitFacing);
            if (frame == 0) BeginReplayReveal();
            if (frame < 37)
            {
                PositionNarration();
                narration.SetEditorBackdropOpacity(1 - Mathf.SmoothStep(0, 1, (frame - 15) / 10f));
                narration.ApplyEditorTypewriter(2, 1 - Mathf.SmoothStep(0, 1, (frame - 25) / 12f));
            }
            else if (frame == 37) narration.HideImmediately();
            HideReadme();

            float growth = Mathf.SmoothStep(1, 1.24f, (frame - 17) / 48f);
            var spatial = owner.motion.SpatialPresentation;
            spatial.SetRadiusMultiplier(circleRadius * growth);
            spatial.SetContentScale(contentScale * growth);
            spatial.ApplyRequested(owner.motion);

            // Advance the native reveal using the shot clock. The world-space
            // layout keeps ownership of panel position, rotation and scale.
            if (frame < 20)
                owner.motion.EvaluateAt(PresentationTime.Seconds + .05);
            if (owner.motion.TimelineDriver != null)
                owner.motion.TimelineDriver.TransitionSpeed = 3;
            foreach (var driver in panelDrivers)
                driver.TransitionSpeed = 2.5f;
        }

        void HideReadme()
        {
            void Hide(Transform surface)
            {
                var canvas = surface != null ? surface.GetComponent<Canvas>() : null;
                if (canvas == null) return;
                if (!readmeCanvases.ContainsKey(canvas))
                    readmeCanvases.Add(canvas, canvas.enabled);
                canvas.enabled = false;
            }

            Hide(owner.GetComponent<WorkspaceOverview>()?.Surface);
            foreach (var panel in owner.TextPanels)
                if (panel.OverviewCandidate) Hide(panel.transform);
        }

        void BeginReplayReveal()
        {
            if (replayRevealed) return;
            replayRevealed = true;
            hero.Hide();
            owner.motion.OpeningHeld = false;
            owner.motion.PrepareContentReveal();
        }

        public void Dispose()
        {
            foreach (var entry in readmeCanvases)
                if (entry.Key != null) entry.Key.enabled = entry.Value;
            hero.HideImmediately();
            UnityEngine.Object.Destroy(hero.gameObject);
            narration.HideImmediately();
            UnityEngine.Object.Destroy(narration.gameObject);
            if (owner.motion.TimelineDriver != null)
                owner.motion.TimelineDriver.TransitionSpeed = timelineSpeed;
            foreach (var driver in panelDrivers)
                if (driver != null) driver.TransitionSpeed = 1;
            owner.motion.OpeningHeld = false;
        }
    }
}
#endif
