#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using RerunXR.Presentation;
using RerunXR.Presentation.Connectivity;
using UnityEngine;
using UnityEngine.UI;

namespace RerunXR.Spikes.Editor
{
    // Inject hardware-shaped samples before arbitration so the checks exercise the
    // real hit resolution, receiver dispatch and input ownership.
    public static class TrackedPointerVerification
    {
        const BindingFlags InstancePrivate = BindingFlags.Instance | BindingFlags.NonPublic;
        static readonly Type InputType = typeof(TimelinePointerInput);
        static readonly Type HandSample = InputType.GetNestedType("HandDeviceSample", BindingFlags.NonPublic);
        static readonly Type ControllerSample = InputType.GetNestedType("ControllerDeviceSample", BindingFlags.NonPublic);
        static readonly MethodInfo RunTracked = InputType.GetMethod("RunTrackedInput", InstancePrivate);
        static readonly MethodInfo ObserveGuard = typeof(ButtonActivationGuard).GetMethod("Observe", InstancePrivate);

        static void Need(bool condition, string details)
        {
            if (!condition) throw new InvalidOperationException("Tracked pointer samples: " + details);
        }

        static object Sample(Type type, params (string name, object value)[] fields)
        {
            var sample = Activator.CreateInstance(type);
            foreach (var field in fields)
                type.GetField(field.name, InstancePrivate).SetValue(sample, field.value);
            return sample;
        }

        static object Hand(bool pressed = false) => Sample(HandSample,
            ("Tracked", true), ("HasPinch", true), ("Pinching", pressed), ("PinchDeviceId", -1),
            ("PinchOrigin", new Vector3(0, -.25f, .20f)));

        static object AimingHand(Ray ray, bool pressed = false) => Sample(HandSample,
            ("Tracked", true), ("HasPinch", true), ("Pinching", pressed), ("PinchDeviceId", -1),
            ("HasWrist", true), ("Wrist", new Pose(ray.origin, Quaternion.identity)),
            ("HasReach", true), ("ForwardReach", .40f), ("HasJointAim", true),
            ("IndexExtended", true), ("IndexExtensionHeld", true), ("JointAim", ray));

        static object Fingertip(Vector3 point) => Sample(HandSample,
            ("Tracked", true), ("HasTip", true), ("Tip", new Pose(point, Quaternion.identity)));

        static object Controller(Ray ray, ulong id, bool pressed = false) => Sample(ControllerSample,
            ("Tracked", true), ("HasTrigger", true), ("TriggerHeld", pressed), ("DeviceId", id), ("Aim", ray));

        public static void Check()
        {
            using var fixture = new Fixture();
            var parked = Controller(fixture.Aim("connect-rerun", .4f), 17);
            var library = fixture.Aim("local-library");
            fixture.Step(Hand(), Hand(), rightController: parked, gaze: library);
            fixture.Step(Hand(true), Hand(), rightController: parked, gaze: library);
            Need(fixture.Wizard.Page == "local-library" && fixture.Input.LastSource == 3,
                "a parked controller blocked a left-hand gaze pinch");
            fixture.Step(Hand(), Hand());

            fixture.Reset();
            library = fixture.Aim("local-library");
            var connect = fixture.Aim("connect-rerun");
            parked = Controller(fixture.Aim("local-library", .4f), 17);
            fixture.Step(Hand(), Hand(), rightController: parked, gaze: library);
            fixture.Step(Hand(), Hand(true), rightController: parked, gaze: connect);
            Need(fixture.Wizard.Page == "connect" && fixture.Input.LastSource == 3,
                "a right-hand gaze pinch used the prior gaze target");
            fixture.Step(Hand(), Hand());

            fixture.Reset();
            library = fixture.Aim("local-library");
            var handAim = fixture.Aim("connect-rerun", .4f);
            fixture.Step(Hand(), AimingHand(handAim), gaze: library);
            Need(fixture.HoverMode == "Gaze", "a hand ray claimed hover before its reach dwell");
            fixture.Step(Hand(), AimingHand(handAim), gaze: library, elapsed: .15);
            Need(fixture.HoverMode == "HandRay", "steady intentional hand aim did not claim hover");
            fixture.Step(Hand(true), AimingHand(handAim), gaze: library);
            Need(fixture.Wizard.Page == "home" && fixture.HoverMode == "HandRay",
                "an opposite-hand pinch selected a hidden gaze target");
            fixture.Step(Hand(), AimingHand(handAim, true), gaze: library);
            Need(fixture.Wizard.Page == "connect" && fixture.Input.LastSource == 3,
                "the pointing hand's pinch did not activate its displayed control");
            fixture.Step(Hand(), AimingHand(handAim));

            for (int side = 0; side < 2; side++)
            {
                fixture.Reset();
                var aim = fixture.Aim("local-library", .4f);
                ulong id = (ulong)(90 + side);
                void Trigger(bool pressed)
                {
                    var controller = Controller(aim, id, pressed);
                    fixture.Step(leftController: side == 0 ? controller : null,
                        rightController: side == 1 ? controller : null);
                }
                Trigger(false);
                Need(fixture.HoverMode == "Controller", "controller aim did not display a target");
                Trigger(true);
                Need(fixture.Wizard.Page == "local-library" && fixture.Input.LastSource == 1,
                    "the " + (side == 0 ? "left" : "right") + " controller trigger did not select");
                Trigger(false);
            }

            fixture.Reset();
            var point = fixture.Point("local-library");
            var front = fixture.Wizard.transform.forward;
            fixture.Step(left: Fingertip(point - front * .025f));
            Need(fixture.Wizard.Page == "home", "finger approach activated with no contact");
            fixture.Step(left: Fingertip(point - front * .001f));
            Need(fixture.Wizard.Page == "local-library" && fixture.Input.LastSource == 2,
                "a fingertip did not activate the visible button at contact");
            fixture.Step(left: Fingertip(point - front * .025f));

            fixture.Reset(admit: false);
            library = fixture.Aim("local-library");
            fixture.Step(Hand(), Hand(), gaze: library);
            fixture.Step(Hand(true), Hand(), gaze: library);
            Need(fixture.Input.WaitingForInputRelease && fixture.Wizard.Page == "home",
                "the first half-second accepted a gaze pinch");
            fixture.AdmitActions(true);
            fixture.Step(Hand(true), Hand(), gaze: library);
            Need(fixture.Wizard.Page == "home", "a held early pinch fired when the button became ready");
            fixture.Step(right: Hand(), gaze: library);
            fixture.Step(Hand(true), Hand(), gaze: library);
            Need(fixture.Wizard.Page == "home", "tracking loss or another hand's neutral state rearmed a held pinch");
            fixture.Step(Hand(), Hand(), gaze: library);
            fixture.Step(Hand(true), Hand(), gaze: library);
            Need(fixture.Wizard.Page == "local-library", "an observed release did not rearm a new pinch");
            fixture.Step(Hand(), Hand(), gaze: library);
            fixture.CheckWristRail();
            Debug.Log("RERUN_XR_TRACKED_POINTER_PASS gaze, hand ray, controllers, poke, captured rail and release fencing; software samples");
        }

        sealed class Fixture : IDisposable
        {
            readonly GameObject root;
            readonly Camera camera;
            readonly RerunTheme theme;
            readonly HashSet<ButtonActivationGuard> registered = new HashSet<ButtonActivationGuard>();
            double time;
            internal readonly ConnectWizard Wizard;
            internal readonly TimelinePointerInput Input;

            internal Fixture()
            {
                root = new GameObject("Tracked pointer verification");
                var head = new GameObject("Verification head", typeof(Camera));
                head.transform.SetParent(root.transform, false);
                camera = head.GetComponent<Camera>();
                camera.enabled = false;
                theme = ScriptableObject.CreateInstance<RerunTheme>();
                var owner = root.AddComponent<WorkspacePresenter>();
                owner.enabled = false;
                owner.theme = theme;
                owner.view = camera;
                var wizard = new GameObject("Tracked input menu", typeof(RectTransform));
                wizard.transform.SetParent(root.transform, false);
                Wizard = wizard.AddComponent<ConnectWizard>();
                Wizard.Initialize(theme, (_, __) => Task.CompletedTask);
                typeof(WorkspacePresenter).GetProperty("ConnectionWizard").GetSetMethod(true)
                    .Invoke(owner, new object[] { Wizard });
                Input = root.AddComponent<TimelinePointerInput>();
                Input.enabled = false;
                Input.presenter = owner;
                Reset();
            }

            internal string HoverMode => InputType.GetField("hoverMode", InstancePrivate).GetValue(Input).ToString();

            internal void Reset(bool admit = true)
            {
                var focus = InputType.GetMethod("OnApplicationFocus", InstancePrivate);
                focus.Invoke(Input, new object[] { false });
                focus.Invoke(Input, new object[] { true });
                Wizard.Reopen();
                Wizard.Place(camera.transform);
                AdmitActions(admit);
            }

            internal void AdmitActions(bool admitted)
            {
                // EditMode does not run the radial graphic's usual PlayMode OnEnable.
                foreach (var feedback in Wizard.GetComponentsInChildren<RadialHoverFeedback>(false))
                    ButtonActivationGuard.Bind(feedback.GetComponent<UnityEngine.UI.Graphic>());
                Canvas.ForceUpdateCanvases();
                double now = Time.realtimeSinceStartupAsDouble;
                foreach (var guard in Wizard.GetComponentsInChildren<ButtonActivationGuard>(false))
                {
                    if (registered.Add(guard)) EditModeLifecycle.Invoke(guard, "OnEnable");
                    ObserveGuard.Invoke(guard, new object[] { admitted ? now - 1 : now });
                    if (admitted)
                        typeof(ButtonActivationGuard).GetField("appeared", InstancePrivate).SetValue(guard, now - 1);
                }
            }

            internal Vector3 Point(string action)
            {
                Need(Wizard.TryControlRect(action, out var rect), "expected menu control " + action);
                return Wizard.transform.TransformPoint(rect.center);
            }

            internal Ray Aim(string action, float reach = 0)
            {
                var origin = camera.transform.position + camera.transform.forward * reach;
                return new Ray(origin, (Point(action) - origin).normalized);
            }

            internal void Step(object left = null, object right = null, object leftController = null,
                object rightController = null, Ray? gaze = null, double elapsed = .03)
            {
                time += elapsed;
                RunTracked.Invoke(Input, new[] { left ?? Activator.CreateInstance(HandSample),
                    right ?? Activator.CreateInstance(HandSample), leftController ?? Activator.CreateInstance(ControllerSample),
                    rightController ?? Activator.CreateInstance(ControllerSample), (object)gaze.HasValue,
                    gaze.GetValueOrDefault(), time });
            }

            internal void CheckWristRail()
            {
                Reset();
                Wizard.CloseMenu();
                var owner = Input.presenter;
                owner.motion = root.AddComponent<MotionSystem>();
                owner.motion.enabled = false;
                owner.motion.requested = true;
                typeof(WorkspacePresenter).GetProperty("Ready").GetSetMethod(true)
                    .Invoke(owner, new object[] { true });

                var wrist = root.AddComponent<WristTimeline>();
                wrist.enabled = false;
                typeof(WristTimeline).GetField("owner", InstancePrivate).SetValue(wrist, owner);
                var surface = new GameObject("Tracked sample wrist rail", typeof(RectTransform), typeof(Canvas), typeof(CanvasGroup));
                surface.transform.SetParent(root.transform, false);
                surface.transform.localPosition = Vector3.forward;
                surface.transform.localScale = Vector3.one * .00019f;
                surface.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
                var timeline = surface.AddComponent<TimelinePanel>();
                timeline.CompactWrist = true;
                timeline.Initialize(owner, surface.GetComponent<CanvasGroup>());
                typeof(WristTimeline).GetProperty("Panel").GetSetMethod(true)
                    .Invoke(wrist, new object[] { timeline });
                Need(timeline.Interactive, "the tracked sample wrist fixture was hidden");

                var startingPoint = surface.transform.TransformPoint(new Vector3(-300, -35, 0));
                var normal = surface.transform.forward;
                var approach = startingPoint - normal * .025f;
                var contact = startingPoint - normal * .001f;
                var offPanel = contact + Vector3.right * .20f;
                var fraction = typeof(TimelinePanel).GetField("lastRailFraction", InstancePrivate);
                Step(left: Fingertip(approach));
                Step(left: Fingertip(contact));
                Need(timeline.Captured && Input.LastSource == 2, "direct contact failed to capture the wrist rail");
                float initial = (float)fraction.GetValue(timeline);
                Step(left: Fingertip(offPanel));
                Need(timeline.Captured && (float)fraction.GetValue(timeline) > initial + .5f,
                    "the active direct-touch rail lost its drag off-panel");

                Step();
                Need(!timeline.Captured && Input.WaitingForInputRelease, "loss of fingertip tracking retained a wrist rail drag");
                Step(left: Fingertip(contact));
                Need(!timeline.Captured, "reacquiring a fingertip at contact started a new rail drag");
                Step(left: Fingertip(approach));
                Step(left: Fingertip(contact));
                Need(timeline.Captured, "a fresh approach after lost tracking did not reacquire the wrist rail");
                Step(left: Fingertip(approach));
                Need(!timeline.Captured, "withdrawing the fingertip retained wrist rail capture");
            }

            public void Dispose()
            {
                foreach (var guard in registered)
                    if (guard != null) EditModeLifecycle.Invoke(guard, "OnDisable");
                UnityEngine.Object.DestroyImmediate(root);
                UnityEngine.Object.DestroyImmediate(theme);
            }
        }
    }
}
#endif
