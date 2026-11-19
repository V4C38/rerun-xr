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
        Vector3 mriCameraPosition, mriPanelPosition;
        float mriPanelScale;
        Quaternion mriCameraRotation;
        bool mriFramed;
        readonly Canvas[] hiddenMriCanvases;
        readonly PanelWindowController hiddenWindow;
        readonly Transform panelBrowser;
        readonly Rect panelButton;
        bool wasPinching, capturedSlice, carouselPressed;
        readonly int firstCarouselIndex;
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
                var cameraViews = owner.Session.Scene.Representations
                    .Where(entity => entity.kind is "image" or "image_overlay_panel" or "video")
                    .Select(entity => entity.view_id).Distinct().OrderBy(id => id);
                hiddenWindow = cameraViews.Select(PanelMotion.ViewTransform)
                    .Select(view => view?.GetComponent<PanelWindowController>())
                    .Where(window => window != null && !window.Closed && !window.Minimized && window.CanMinimize)
                    .OrderByDescending(window => Vector3.Dot(window.Target.position - owner.MapBase.Center,
                        owner.view.transform.right)).FirstOrDefault();
                Require(hiddenWindow != null, "could not stage a recorded camera panel");
                hiddenWindow.ToggleMinimized();
                Require(hiddenWindow.Minimized, "recorded camera panel did not minimize");
                panelBrowser = hiddenWindow.ControlFrame;
                panelButton = hiddenWindow.RestoreRect;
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
                hiddenMriCanvases = PanelWindowController.Windows.Where(window => !window.Standalone &&
                    window.Target != null && window.Target != slice.transform)
                    .Select(window => window.Target.GetComponent<Canvas>())
                    .Where(canvas => canvas != null && canvas.enabled).ToArray();
                const float start = .86f;
                initialLayer = (long)Math.Round(start * (slice.LayerCount - 1));
                slice.SelectLayer(start);
            }
            if (shot == 7)
            {
                owner.ShowMainMenu();
                firstCarouselIndex = (int)CarouselIndex.GetValue(owner.ConnectionWizard);
            }
            hand = new ReviewTrackedHandPose(owner);
        }

        internal void Frame(Camera camera)
        {
            if (shot is 4 or 5)
            {
                var map = owner.MapBase.Center;
                var control = panelBrowser.TransformPoint(panelButton.center);
                var center = Vector3.Lerp(map, control, .42f);
                var pose = camera.transform;
                pose.position -= pose.forward * .18f;
                pose.LookAt(center);
                camera.fieldOfView = 46;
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
                    float distance = height * 2.02f;
                    pose.position = center + viewpoint * distance;
                    pose.LookAt(center);
                    mriCameraPosition = pose.position;
                    mriCameraRotation = pose.rotation;

                    float panelDepth = distance * .92f;
                    float frameWidth = 2 * panelDepth * Mathf.Tan(camera.fieldOfView * .5f * Mathf.Deg2Rad) * camera.aspect;
                    mriPanelPosition = pose.position + pose.forward * panelDepth +
                        pose.right * (frameWidth * .335f) - pose.up * (frameWidth * .045f);
                    float rectWidth = slice.GetComponent<RectTransform>().rect.width;
                    mriPanelScale = frameWidth * .25f / (rectWidth * slice.transform.parent.lossyScale.x);
                    mriFramed = true;
                }
                pose.SetPositionAndRotation(mriCameraPosition, mriCameraRotation);
                mriPanelMotion.SnapPose(mriPanelPosition, mriCameraRotation, mriPanelScale, true);
                return;
            }
            if (shot != 7) return;
            var menu = owner.ConnectionWizard.transform;
            var menuRect = menu.GetComponent<RectTransform>();
            float menuWidth = menuRect.rect.width * menu.lossyScale.x;
            if (menuWidth < .02f) return;
            camera.fieldOfView = 39;
            float menuDistance = Mathf.Max(.62f, menuWidth / .75f);
            camera.transform.SetPositionAndRotation(menu.position - menu.forward * menuDistance,
                Quaternion.LookRotation(menu.forward, menu.up));
        }

        Matrix4x4 VolumeMatrix() => owner.points.SceneMatrixFor(volume.view_id) *
            VolumeRenderer.Matrix(VolumeParameters.Read(volume.Parameters).world_from_volume);

        internal void Step(int frame)
        {
            switch (shot)
            {
                case 4:
                case 5:
                    if (hiddenWindow.Minimized || frame <= 85)
                        Aim(panelBrowser, panelButton.center, frame, 39, 73, 82);
                    else
                        hand.Hide();
                    break;
                case 6:
                    var fraction = (float)initialLayer / (slice.LayerCount - 1);
                    const float intermediate = .64f;
                    bool second = frame >= 63;
                    float current = second
                        ? Mathf.Lerp(intermediate, .41f, Mathf.SmoothStep(0, 1, Mathf.InverseLerp(82, 94, frame)))
                        : Mathf.Lerp(fraction, intermediate, Mathf.SmoothStep(0, 1, Mathf.InverseLerp(36, 48, frame)));
                    var bounds = TensorPanelRenderer.SliceRect;
                    float x = bounds.x + 10 + (bounds.width - 20) * current;
                    Aim(slice.transform, new Vector2(x, bounds.center.y), frame,
                        second ? 63 : 4, second ? 78 : 29, second ? 104 : 51);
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

        void ScrollExamples(int frame)
        {
            // The final menu shot records the real carousel animation with its pointer offscreen.
            if (frame < 44 || !owner.ConnectionWizard.Interactive ||
                !owner.ConnectionWizard.TryControlRect("carousel-right", out var button))
                return;
            var surface = owner.ConnectionWizard.transform;
            var ray = new Ray(surface.TransformPoint(button.center) - surface.forward * .14f, surface.forward);
            if (!carouselPressed && owner.ConnectionWizard.TryDistance(ray, out var distance) &&
                !ButtonActivationGuard.Blocks(ray, distance))
            {
                input.SubmitRay(ray, false);
                input.SubmitRay(ray, true);
                carouselPressed = true;
            }
            else if (carouselPressed) input.SubmitRay(ray, false);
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

        internal void Draw() => hand.Draw();

        internal void Verify()
        {
            if (shot is 4 or 5)
                Require(!hiddenWindow.Minimized, "tracked pinch did not open the recorded camera panel");
            if (shot == 6)
            {
                Require(capturedSlice && !slice.Captured && initialLayer - slice.LayerIndex >= 12,
                    "tracked drag did not move and release the downward MRI slice");
                Require(owner.VolumeSourceCuts(slice.Entity.Key).Length > 0,
                    "MRI drag did not activate a 3D volume cut");
            }
            if (shot == 7)
                Require(owner.ConnectionWizard.Page == "home" && owner.ConnectionWizard.Interactive &&
                    (int)CarouselIndex.GetValue(owner.ConnectionWizard) == firstCarouselIndex + 1,
                    "the main menu carousel did not advance exactly once");
        }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Store reel: " + message);
        }

        public void Dispose()
        {
            input.CancelCapturedInput();
            hand.Dispose();
            if (hiddenWindow != null && hiddenWindow.Minimized) hiddenWindow.Open();
            if (hiddenMriCanvases != null)
                foreach (var canvas in hiddenMriCanvases)
                    if (canvas != null) canvas.enabled = true;
        }
    }
}
#endif
