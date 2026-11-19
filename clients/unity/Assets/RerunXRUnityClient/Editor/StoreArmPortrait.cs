#if UNITY_EDITOR
using System;
using System.Linq;
using RerunXR.Presentation;
using TMPro;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    sealed class StoreArmPortrait : IDisposable
    {
        readonly WorkspacePresenter owner;
        readonly ExampleHero hero;
        readonly TextMeshPro title;
        readonly Vector3 armAnchor;
        readonly Vector3 portraitPosition;
        readonly Vector3 workcellCenter;
        readonly uint[] replayPanels;
        readonly Quaternion portraitFacing;

        public bool Ready => hero.EditorCaptureReady;

        public StoreArmPortrait(WorkspacePresenter owner)
        {
            this.owner = owner;
            workcellCenter = owner.MapBase.Center;
            if (!owner.TryRecordedSubjectHighlight(out armAnchor))
                throw new InvalidOperationException("The recorded UR5e depth anchor is unavailable.");

            replayPanels = owner.Session.Scene.Representations
                .Where(entity => entity.kind is "image" or "video" or "image_overlay_panel")
                .OrderByDescending(entity => (string)entity.Parameters["entity_path"] == "/world/cameras/side/rgb")
                .Select(entity => entity.view_id)
                .Distinct()
                .Where(viewId => PanelMotion.ViewTransform(viewId)?.GetComponent<RectTransform>() != null)
                .Take(2)
                .ToArray();
            owner.motion.OpeningHeld = true;

            var camera = owner.view;
            camera.fieldOfView = 39;
            portraitPosition = workcellCenter + new Vector3(.20f, .37f, -1.28f);
            portraitFacing = Quaternion.Euler(0, -14, 0);
            PlaceCamera(0);

            hero = new GameObject("Store reel UR5e model").AddComponent<ExampleHero>();
            hero.Initialize(owner.Onboarding.Narration, owner.theme);
            hero.EditorCapturePose = new Pose(armAnchor - Vector3.up * .15f, portraitFacing);
            hero.EditorCaptureScale = .98f;
            hero.EditorCaptureLabelOffset = (index, target) =>
            {
                float depth = camera.WorldToViewportPoint(target).z;
                return camera.ViewportToWorldPoint(
                    new Vector3(index == 0 ? .09f : .55f, index == 0 ? .59f : .43f, depth)) - target;
            };
            hero.Show(ExampleIntroduction.For("ur5-hanoi"));

            title = new GameObject("Store reel UR5e title").AddComponent<TextMeshPro>();
            title.font = Resources.Load<TMP_FontAsset>("RerunXR/Fonts/Inter-Medium-SDF");
            title.alignment = TextAlignmentOptions.Center;
            title.text = "UR5e";
            title.fontSize = 12;
            title.color = new Color(.9f, .94f, 1);
            title.ForceMeshUpdate();
            PositionTitle();
        }

        public void FramePortrait(int frame)
        {
            PlaceCamera(frame / 94f);
            PositionTitle();
        }

        void PositionTitle()
        {
            var camera = owner.view;
            const float titleDepth = 1;
            float frameWidth = 2 * titleDepth * Mathf.Tan(camera.fieldOfView * .5f * Mathf.Deg2Rad) * camera.aspect;
            title.transform.SetPositionAndRotation(
                camera.ViewportToWorldPoint(new Vector3(.31f, .88f, titleDepth)), camera.transform.rotation);
            title.transform.localScale = Vector3.one * (frameWidth * .13f / Mathf.Max(title.textBounds.size.x, .001f));
        }

        void PlaceCamera(float progress)
        {
            var camera = owner.view;
            var offset = Quaternion.Euler(Mathf.Lerp(-.7f, 1.9f, progress), Mathf.Lerp(0, -11, progress), 0) *
                (portraitPosition - workcellCenter);
            camera.transform.position = workcellCenter + offset;
            var right = Vector3.Cross(Vector3.up, -offset.normalized).normalized;
            var aim = armAnchor;
            aim.y = Mathf.Lerp(workcellCenter.y, armAnchor.y, .46f);
            camera.transform.LookAt(aim + right * .25f, Vector3.up);
            camera.fieldOfView = Mathf.Lerp(39, 37, progress);
        }

        public void RevealReplay(int frame)
        {
            PlaceCamera((frame + 30) / 94f);
            hero.EditorCapturePose = new Pose(
                Vector3.Lerp(armAnchor - Vector3.up * .15f, armAnchor, Mathf.SmoothStep(0, 1, frame / 20f)),
                portraitFacing);
            if (frame == 0)
            {
                hero.Hide();
                title.gameObject.SetActive(false);
                owner.motion.OpeningHeld = false;
                owner.motion.PrepareContentReveal();
            }

            var camera = owner.view;
            const float panelDepth = 1.12f;
            float frameWidth = 2 * panelDepth * Mathf.Tan(camera.fieldOfView * .5f * Mathf.Deg2Rad) * camera.aspect;
            for (int i = 0; i < replayPanels.Length; i++)
            {
                var view = PanelMotion.ViewTransform(replayPanels[i]);
                if (view is not RectTransform rect ||
                    view.GetComponent<MotionSystem>() is not MotionSystem motion ||
                    view.parent.lossyScale.x < .00001f || rect.rect.width <= 0)
                    continue;
                float scale = frameWidth * .29f / rect.rect.width;
                var position = camera.ViewportToWorldPoint(new Vector3(.79f,
                    replayPanels.Length == 1 ? .59f : i == 0 ? .69f : .35f, panelDepth));
                position -= (camera.transform.right * rect.rect.center.x +
                    camera.transform.up * rect.rect.center.y) * scale;
                motion.SnapPose(position, camera.transform.rotation, scale / view.parent.lossyScale.x, true);
                // Bring the live camera feed in on the cut while the spatial reveal
                // is running. The regular panel admission also waits for the timeline.
                float alpha = Mathf.SmoothStep(0, 1, (frame - 6 - i * 3) / 11f);
                var canvas = rect.GetComponent<Canvas>();
                var group = rect.GetComponent<CanvasGroup>();
                if (canvas != null && group != null)
                {
                    canvas.enabled = alpha > 0;
                    group.alpha = alpha;
                    rect.GetComponent<RerunPanelChrome>()?.ApplyHeaderReveal(1);
                }
            }
        }

        public void Dispose()
        {
            hero.HideImmediately();
            UnityEngine.Object.Destroy(hero.gameObject);
            UnityEngine.Object.Destroy(title.gameObject);
            owner.motion.OpeningHeld = false;
        }
    }
}
#endif
