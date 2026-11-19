#if UNITY_EDITOR
using System;
using System.Linq;
using System.Reflection;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Stages the film's single-hand gestures without bypassing production input.</summary>
    internal sealed class StoreReelInteraction : IDisposable
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        static readonly Type InputType = typeof(TimelinePointerInput);
        static readonly Type HandSample = InputType.GetNestedType("HandDeviceSample", BindingFlags.NonPublic);
        static readonly Type ControllerSample = InputType.GetNestedType("ControllerDeviceSample", BindingFlags.NonPublic);
        static readonly MethodInfo ReadHand = InputType.GetMethod("ReadHandDevice", Private);
        static readonly MethodInfo RunTracked = InputType.GetMethod("RunTrackedInput", Private);
        static readonly MethodInfo HideFeedback = InputType.GetMethod("HidePointerFeedback", Private);
        static readonly FieldInfo Pinching = HandSample.GetField("Pinching", Private);
        static readonly object NoHand = Activator.CreateInstance(HandSample);
        static readonly object NoController = Activator.CreateInstance(ControllerSample);

        readonly WorkspacePresenter owner;
        readonly TimelinePointerInput input;
        readonly ReviewTrackedHandPose hand;
        readonly int shot;
        readonly double started;
        readonly TensorPanelRenderer slice;
        readonly MotionSystem mriPanelMotion;
        readonly long initialLayer;
        readonly int mriDimension;
        readonly SceneEntity volume;
        Vector3 mriCameraPosition;
        float mriPanelDepth;
        Quaternion mriCameraRotation;
        bool mriFramed;
        readonly Canvas[] hiddenMriCanvases;
        readonly TensorPanelRenderer[] mriSidePanels;
        readonly Transform[] mriHiddenRailGraphics;
        readonly Vector3[] mriRailGraphicScales;
        readonly Vector3 tabletopCenter;
        readonly float tabletopScale;
        float tabletopPeak;
        bool wasPinching, capturedSlice;
        static readonly FieldInfo CarouselIndex = typeof(RerunXR.Presentation.Connectivity.ConnectWizard)
            .GetField("carouselIndex", Private);

        internal StoreReelInteraction(WorkspacePresenter owner, int shot)
        {
            this.owner = owner;
            this.shot = shot;
            input = owner.GetComponent<TimelinePointerInput>();
            input.CancelCapturedInput();
            started = Time.realtimeSinceStartupAsDouble;

            if (shot is 4 or 5)
            {
                tabletopCenter = owner.MapBase.Center;
                tabletopScale = tabletopPeak = owner.Manipulator.ContentScale;
                owner.Manipulator.enabled = false;
            }
            if (shot == 6)
            {
                volume = owner.Session.Scene.Representations.First(entity => entity.kind == "volume");
                var matrix = VolumeMatrix();
                var vertical = new[] { matrix.m12, matrix.m11, matrix.m10 };
                mriDimension = Enumerable.Range(0, 3).OrderByDescending(axis => Mathf.Abs(vertical[axis])).First();
                Require(vertical[mriDimension] > 0 &&
                    vertical.Where((_, axis) => axis != mriDimension).All(value =>
                        Mathf.Abs(value) < vertical[mriDimension] * .27f),
                    "MRI source has no upward anatomical slice axis");
                slice = owner.TensorPanels.FirstOrDefault(panel => panel.LayerCount > 1 &&
                    panel.Entity.entity_idx == volume.entity_idx &&
                    (int)panel.Parameters.Selection["sliders"][0] == mriDimension);
                Require(slice != null, "MRI has no axial slice control");
                mriPanelMotion = slice.GetComponent<MotionSystem>();
                Require(mriPanelMotion != null, "MRI slice is missing panel motion");
                mriSidePanels = owner.TensorPanels.Where(panel => panel != slice &&
                    panel.Entity?.entity_idx == volume.entity_idx && panel.GetComponent<MotionSystem>() != null)
                    .OrderBy(panel => panel.ViewId).Take(2).ToArray();
                Require(mriSidePanels.Length == 2, "MRI has no orthogonal side panels");
                hiddenMriCanvases = PanelWindowController.Windows.Where(window => !window.Standalone &&
                    window.Target != null && window.Target != slice.transform &&
                    !mriSidePanels.Any(panel => window.Target == panel.transform))
                    .Select(window => window.Target.GetComponent<Canvas>())
                    .Where(canvas => canvas != null && canvas.enabled).ToArray();
                mriHiddenRailGraphics = slice.GetComponentsInChildren<UnityEngine.UI.Graphic>(true)
                    .Select(graphic => graphic.transform).Distinct()
                    .Where(graphic => graphic != slice.transform &&
                        graphic.name is not ("Slice slider" or "Slice progress" or "Slice thumb"))
                    .ToArray();
                mriRailGraphicScales = mriHiddenRailGraphics.Select(graphic => graphic.localScale).ToArray();
                const float start = .86f;
                initialLayer = (long)Math.Round(start * (slice.LayerCount - 1));
                slice.SelectLayer(start);
            }
            if (shot == 7)
            {
                owner.ShowMainMenu();
            }
            hand = new ReviewTrackedHandPose(owner);
        }

        internal void Frame(Camera camera, float progress = 0)
        {
            if (shot is 4 or 5)
            {
                var center = tabletopCenter + Vector3.up * (owner.MapBase.WorldRadius * 1.06f);
                var pose = camera.transform;
                pose.position -= pose.forward * .40f;
                pose.LookAt(center);
                camera.fieldOfView = 61;
                return;
            }
            if (shot == 6)
            {
                foreach (var canvas in hiddenMriCanvases)
                    if (canvas != null) canvas.enabled = false;
                var pose = camera.transform;
                camera.fieldOfView = 43;
                if (!mriFramed)
                {
                    var matrix = VolumeMatrix();
                    var center = matrix.MultiplyPoint3x4(Vector3.one * .5f);
                    float height = Mathf.Abs(matrix.m10) + Mathf.Abs(matrix.m11) + Mathf.Abs(matrix.m12);
                    var azimuth = Vector3.ProjectOnPlane(pose.position - center, Vector3.up).normalized;
                    var viewpoint = (azimuth + Vector3.up * .33f).normalized;
                    float distance = height * 1.68f;
                    pose.position = center + viewpoint * distance;
                    pose.LookAt(center - Vector3.up * (height * .1f));
                    mriCameraPosition = pose.position;
                    mriCameraRotation = pose.rotation;

                    mriPanelDepth = distance * .92f;
                    mriFramed = true;
                }
                pose.SetPositionAndRotation(mriCameraPosition, mriCameraRotation);
                camera.fieldOfView = Mathf.Lerp(43, 41, Mathf.SmoothStep(0, 1, progress));
                foreach (var graphic in mriHiddenRailGraphics)
                    if (graphic != null) graphic.localScale = Vector3.zero;
                PlaceMriPanel(camera, mriPanelMotion, new Vector2(.5f, .145f), .36f,
                    TensorPanelRenderer.SliceRect);
                PlaceMriPanel(camera, mriSidePanels[0].GetComponent<MotionSystem>(),
                    new Vector2(.16f, .54f), .245f, TensorPanelRenderer.PanelRect);
                PlaceMriPanel(camera, mriSidePanels[1].GetComponent<MotionSystem>(),
                    new Vector2(.84f, .54f), .245f, TensorPanelRenderer.PanelRect);
                return;
            }
            if (shot != 7) return;
            var menu = owner.ConnectionWizard.transform;
            var menuRect = menu.GetComponent<RectTransform>();
            float menuWidth = menuRect.rect.width * menu.lossyScale.x;
            if (menuWidth < .02f) return;
            camera.fieldOfView = 35;
            float menuDistance = Mathf.Max(.62f, menuWidth / .75f);
            camera.transform.SetPositionAndRotation(menu.position - menu.forward * (menuDistance * .82f) - menu.up * .095f,
                Quaternion.LookRotation(menu.forward, menu.up));
        }

        void PlaceMriPanel(Camera camera, MotionSystem motion, Vector2 viewport, float width, Rect localBounds)
        {
            var transform = camera.transform;
            float frameWidth = 2 * mriPanelDepth *
                Mathf.Tan(camera.fieldOfView * .5f * Mathf.Deg2Rad) * camera.aspect;
            float worldScale = frameWidth * width / localBounds.width;
            var position = camera.ViewportToWorldPoint(new Vector3(viewport.x, viewport.y, mriPanelDepth)) -
                (transform.right * localBounds.center.x + transform.up * localBounds.center.y) * worldScale;
            motion.SnapPose(position, mriCameraRotation, worldScale / motion.transform.parent.lossyScale.x, true);
        }

        Matrix4x4 VolumeMatrix() => owner.points.SceneMatrixFor(volume.view_id) *
            VolumeRenderer.Matrix(VolumeParameters.Read(volume.Parameters).world_from_volume);

        internal void Step(int frame)
        {
            switch (shot)
            {
                case 4:
                case 5:
                    ScaleTabletop(frame);
                    break;
                case 6:
                    var fraction = (float)initialLayer / (slice.LayerCount - 1);
                    float current = Mathf.Lerp(fraction, .41f, Mathf.SmoothStep(0, 1, Mathf.InverseLerp(22, 78, frame)));
                    var bounds = TensorPanelRenderer.SliceRect;
                    float x = bounds.x + 10 + (bounds.width - 20) * current;
                    Aim(slice.transform, new Vector2(x, bounds.center.y), frame, 1, 17, 86);
                    capturedSlice |= slice.Captured;
                    if (frame is 33 or 59 or 93 or 128)
                        Debug.Log($"Store MRI action frame {frame}: axis={mriDimension} held={input.LastHeld} " +
                            $"captured={slice.Captured} layer={slice.LayerIndex} initial={initialLayer}");
                    break;
                case 7:
                    ScrollExamples(frame);
                    break;
            }
        }

        void ScaleTabletop(int frame)
        {
            if (frame < 4 || frame >= 63)
            {
                hand.Hide();
                return;
            }
            var view = owner.view.transform;
            var midpoint = view.position + view.forward * .61f - view.up * .13f;
            float spread = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(22, 43, frame));
            float width = Mathf.Lerp(.112f, .239f, spread);
            float approach = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(4, 18, frame));
            float withdraw = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(50, 63, frame));
            midpoint -= view.up * ((1 - approach) * .16f + withdraw * .18f);
            float pinch = Mathf.InverseLerp(14, 20, frame) * (1 - Mathf.InverseLerp(47, 54, frame));
            float otherPinch = Mathf.InverseLerp(17, 23, frame) * (1 - Mathf.InverseLerp(49, 57, frame));
            var left = midpoint - view.right * width;
            var right = midpoint + view.right * width + view.up * (.016f * spread);
            hand.UpdatePair(left, right, view.forward, pinch, otherPinch);
            owner.Manipulator.ApplyTrackedHands(left, frame is >= 20 and < 47,
                right, frame is >= 23 and < 49, false, tabletopCenter);
            tabletopPeak = Mathf.Max(tabletopPeak, owner.Manipulator.ContentScale);
        }

        void ScrollExamples(int frame)
        {
            if (frame is not (0 or 9 or 18 or 27 or 36)) return;
            var wizard = owner.ConnectionWizard;
            CarouselIndex.SetValue(wizard, frame / 9);
            wizard.GetType().GetMethod("UpdateCarousel", Private).Invoke(wizard, new object[] { true });
        }

        void Aim(Transform surface, Vector2 local, int frame, int enter, int press, int release)
        {
            var camera = owner.view.transform;
            if (frame < enter)
            {
                hand.Hide();
                return;
            }
            var target = surface.TransformPoint(local);
            float arrival = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(enter, press - 11, frame));
            var back = shot == 6 ? surface.forward : (target - camera.position).normalized;
            var fingertip = target - back * (shot == 6 ? .034f :
                Mathf.Clamp(Vector3.Distance(camera.position, target) - .63f, .25f, 1.5f));
            var direction = (target - fingertip).normalized;
            fingertip -= camera.up * ((1 - arrival) * .11f);
            if (frame >= release + 4)
                fingertip -= camera.up * (.09f * Mathf.InverseLerp(release + 4, release + 18, frame));
            var pinch = Mathf.InverseLerp(press - 3, press, frame) *
                (1 - Mathf.InverseLerp(release, release + 3, frame));
            hand.Update(fingertip, direction, pinch);
            var sample = ReadHand.Invoke(input, new object[] { hand.Hand, wasPinching });
            wasPinching = (bool)Pinching.GetValue(sample);
            HideFeedback.Invoke(input, null);
            // A simulated gaze sample fixes the selected surface across camera takes.
            // The real tracked pinch still owns activation and the MRI hand drives the drag.
            bool simulateGaze = shot is 4 or 5 or 6;
            var gaze = simulateGaze ? new Ray(target - surface.forward * .14f, surface.forward) : default;
            RunTracked.Invoke(input, new[] { NoHand, sample, NoController, NoController,
                (object)simulateGaze, gaze, started + frame / 30.0 });
        }

        internal void Draw()
        {
            if (shot is 4 or 5 && owner.GetComponent<WristTimeline>()?.Panel != null)
                owner.GetComponent<WristTimeline>().HideImmediately();
            hand.Draw();
        }

        internal void Verify()
        {
            if (shot is 4 or 5)
                Require(tabletopPeak > tabletopScale * 1.25f, "tracked pinch did not enlarge the tabletop");
            if (shot == 6)
            {
                Require(capturedSlice && !slice.Captured && initialLayer - slice.LayerIndex >= 12,
                    "tracked drag did not move and release the downward MRI slice");
                Require(owner.VolumeSourceCuts(slice.Entity.Key).Length > 0,
                    "MRI drag did not activate a 3D volume cut");
            }
            if (shot == 7)
                Require(owner.ConnectionWizard.Page == "home" && owner.ConnectionWizard.Interactive &&
                    (int)CarouselIndex.GetValue(owner.ConnectionWizard) == 4,
                    "the examples carousel did not show the last page");
        }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Store reel: " + message);
        }

        public void Dispose()
        {
            input.CancelCapturedInput();
            hand.Dispose();
            if (shot is 4 or 5) owner.Manipulator.enabled = true;
            if (mriHiddenRailGraphics != null)
                for (int i = 0; i < mriHiddenRailGraphics.Length; i++)
                    if (mriHiddenRailGraphics[i] != null)
                        mriHiddenRailGraphics[i].localScale = mriRailGraphicScales[i];
            if (hiddenMriCanvases != null)
                foreach (var canvas in hiddenMriCanvases)
                    if (canvas != null) canvas.enabled = true;
        }
    }
}
#endif
