#if UNITY_EDITOR
using System;
using System.Linq;
using System.Reflection;
using RerunXR.Presentation;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Drives the production pointer and hand renderer with simulated device samples.</summary>
    internal sealed class ReviewTrackedPointerDemonstration : IDisposable
    {
        enum Phase
        {
            RightControllerAim, RightControllerResult, LeftControllerAim, LeftControllerResult,
            GazeAim, GazeResult, LaserAim, LaserResult, PokeApproach, PokeResult, PokeRetreat,
            RailApproach, RailDrag, RailRelease
        }

        const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
        static readonly Type InputType = typeof(TimelinePointerInput);
        static readonly Type HandSample = InputType.GetNestedType("HandDeviceSample", BindingFlags.NonPublic);
        static readonly Type ControllerSample = InputType.GetNestedType("ControllerDeviceSample", BindingFlags.NonPublic);
        static readonly MethodInfo RunTracked = InputType.GetMethod("RunTrackedInput", Instance);
        static readonly MethodInfo ReadHand = InputType.GetMethod("ReadHandDevice", Instance);
        static readonly MethodInfo HideFeedback = InputType.GetMethod("HidePointerFeedback", Instance);
        static readonly MethodInfo VisibleReticle = typeof(UiPointerReticle).GetMethod("ForCamera", BindingFlags.Static | BindingFlags.NonPublic);
        static readonly FieldInfo HoverMode = InputType.GetField("hoverMode", Instance);
        static readonly FieldInfo HoverSide = InputType.GetField("hoverSide", Instance);
        static readonly FieldInfo Pinching = HandSample.GetField("Pinching", Instance);
        static readonly FieldInfo RailFraction = typeof(TimelinePanel).GetField("lastRailFraction", Instance);
        static readonly object NoHand = Activator.CreateInstance(HandSample);
        static readonly object NoController = Activator.CreateInstance(ControllerSample);
        const double VisibleResultSeconds = .9;

        readonly WorkspacePresenter owner;
        readonly TimelinePointerInput input;
        readonly Action<string> chapter;
        readonly object sourceSession;
        readonly long sourceGeneration;
        readonly string manifest;
        ReviewTrackedHandPose hand;
        Phase phase;
        double entered = -1;
        double resultSince = -1;
        bool handChapter, wasPinching, loopBefore;
        float railStart;

        internal string Demo { get; private set; }
        internal string ActionKey { get; private set; }
        internal string Side { get; private set; }
        internal string Result { get; private set; }
        internal bool ReticleVisible { get; private set; }
        internal float? LastRailFraction { get; private set; }

        internal ReviewTrackedPointerDemonstration(WorkspacePresenter owner, Action<string> chapter)
        {
            this.owner = owner;
            this.chapter = chapter;
            input = owner.GetComponent<TimelinePointerInput>();
            sourceSession = owner.Session;
            sourceGeneration = owner.Session?.SourceGeneration ?? -1;
            manifest = owner.LocalPackageIdentity;
            Need(owner.Ready && owner.OpeningComplete && sourceSession != null && !string.IsNullOrEmpty(manifest),
                "current recording was not qualified for the input demonstration");
            input.CancelCapturedInput();
        }

        internal bool Tick(double now)
        {
            if (entered < 0)
            {
                entered = now;
                chapter("Controller input");
            }
            bool controller = (int)phase < (int)Phase.GazeAim;
            if (!controller && !handChapter)
            {
                handChapter = true;
                chapter("Hand tracking input");
                hand = new ReviewTrackedHandPose(owner);
            }
            Demo = controller ? "controller" : "hand_tracking";
            ActionKey = Side = Result = null;
            ReticleVisible = false;
            LastRailFraction = null;
            Need(ReferenceEquals(sourceSession, owner.Session) && sourceGeneration == owner.Session.SourceGeneration &&
                manifest == owner.LocalPackageIdentity, "recording source changed during input demonstration");
            double elapsed = now - entered;
            Need(elapsed < 20, "timed out in " + phase);

            switch (phase)
            {
                case Phase.RightControllerAim:
                    if (!owner.Timeline.Interactive) break;
                    Frame(owner.Timeline.transform, .74f);
                    var menuRay = ControllerRay(At(owner.Timeline.transform, TimelinePanel.MainMenuRect), false, elapsed);
                    StepController(menuRay, false, false, now);
                    if (elapsed < .65 || !HasReticle("Controller", 1)) break;
                    Mark("controller_aim", "right");
                    if (elapsed >= 1.65 && Admitted(menuRay))
                    {
                        StepController(menuRay, false, true, now);
                        Need(owner.ConnectionWizard.PresentationOpen && owner.ConnectionWizard.Page == "home" &&
                            input.LastSource == 1, "right trigger did not open Main menu from the recording");
                        Next(Phase.RightControllerResult, now);
                    }
                    break;

                case Phase.RightControllerResult:
                    Frame(owner.ConnectionWizard.transform);
                    ReleaseController(false, now);
                    if (owner.ConnectionWizard.Interactive &&
                        VisibleResult(now, "controller_trigger", "right", "main_menu"))
                        Next(Phase.LeftControllerAim, now);
                    break;

                case Phase.LeftControllerAim:
                    if (!owner.ConnectionWizard.Interactive ||
                        !owner.ConnectionWizard.TryControlRect("preferences", out var preferences)) break;
                    Frame(owner.ConnectionWizard.transform);
                    var settingsRay = ControllerRay(At(owner.ConnectionWizard.transform, preferences), true, elapsed);
                    StepController(settingsRay, true, false, now);
                    if (elapsed < .65 || !HasReticle("Controller", 0)) break;
                    Mark("controller_aim", "left");
                    if (elapsed >= 1.65 && Admitted(settingsRay))
                    {
                        StepController(settingsRay, true, true, now);
                        Need(owner.ConnectionWizard.Page == "settings" && input.LastSource == 1,
                            "left trigger did not open Settings");
                        Next(Phase.LeftControllerResult, now);
                    }
                    break;

                case Phase.LeftControllerResult:
                    Frame(owner.ConnectionWizard.transform);
                    ReleaseController(true, now);
                    if (owner.ConnectionWizard.Interactive &&
                        VisibleResult(now, "controller_trigger", "left", "settings"))
                        Next(Phase.GazeAim, now);
                    break;

                case Phase.GazeAim:
                    if (!owner.ConnectionWizard.Interactive) break;
                    Frame(owner.ConnectionWizard.transform);
                    var back = MenuWindow();
                    var gaze = RayFrom(owner.view.transform.position, At(back.ControlFrame, back.BackRect));
                    RelaxedHand(gaze, false, now);
                    if (elapsed >= 1 && HoverMode.GetValue(input).ToString() == "Gaze" && Admitted(gaze))
                    {
                        RelaxedHand(gaze, true, now);
                        Need(owner.ConnectionWizard.Page == "home" && input.LastSource == 3 &&
                            HoverMode.GetValue(input).ToString() == "Gaze", "relaxed gaze pinch did not navigate Back");
                        Next(Phase.GazeResult, now);
                    }
                    break;

                case Phase.GazeResult:
                    Frame(owner.ConnectionWizard.transform);
                    RelaxedHand(null, elapsed < .22, now);
                    if (owner.ConnectionWizard.Interactive && VisibleResult(now, "gaze_pinch", "right", "home"))
                        Next(Phase.LaserAim, now);
                    break;

                case Phase.LaserAim:
                    if (!owner.ConnectionWizard.Interactive) break;
                    Frame(owner.ConnectionWizard.transform);
                    var close = MenuWindow();
                    var button = At(close.ControlFrame, close.CloseRect);
                    var head = owner.view.transform;
                    var yaw = Quaternion.Euler(0, head.eulerAngles.y, 0);
                    var fingertip = head.position + yaw * (Vector3.forward * .52f + Vector3.right * .13f) - Vector3.up * .10f;
                    var direction = (button - fingertip).normalized;
                    Need(owner.ConnectionWizard.TryControlRect("preferences", out var gazeControl),
                        "normal Home is missing its Settings control");
                    var backgroundGaze = RayFrom(head.position, At(owner.ConnectionWizard.transform, gazeControl));
                    StepHand(fingertip, direction, false, backgroundGaze, now);
                    if (elapsed < .35 || !HasReticle("HandRay", 1)) break;
                    Mark("hand_ray", "right");
                    if (elapsed >= 1.4 && Admitted(RayFrom(fingertip, button)))
                    {
                        StepHand(fingertip, direction, true, backgroundGaze, now);
                        Need(!owner.ConnectionWizard.PresentationOpen && input.LastSource == 3,
                            "deliberate hand ray pinch did not close the menu");
                        Next(Phase.LaserResult, now);
                    }
                    break;

                case Phase.LaserResult:
                    RelaxedHand(null, elapsed < .2, now);
                    if (!owner.Timeline.Interactive) break;
                    Frame(owner.Timeline.transform, .55f);
                    if (VisibleResult(now, "hand_ray", "right", "recording_resumed"))
                    {
                        loopBefore = owner.TimelineLoopEnabled;
                        Next(Phase.PokeApproach, now);
                    }
                    break;

                case Phase.PokeApproach:
                    Frame(owner.Timeline.transform, .55f);
                    var loop = At(owner.Timeline.transform, TimelinePanel.LoopRect);
                    var forward = owner.Timeline.transform.forward;
                    bool buttonReady = elapsed >= .60 && Admitted(new Ray(loop - forward * .10f, forward));
                    float loopDepth = buttonReady ? -.002f : Mathf.Lerp(.058f, .012f, Ease(elapsed, .55));
                    StepHand(loop - forward * loopDepth, forward, false, null, now);
                    if (buttonReady)
                    {
                        Need(owner.TimelineLoopEnabled != loopBefore && input.LastSource == 2,
                            "front-side fingertip poke did not toggle Loop");
                        Next(Phase.PokeResult, now);
                    }
                    break;

                case Phase.PokeResult:
                    Frame(owner.Timeline.transform, .55f);
                    PlaceTimelineHand(TimelinePanel.LoopRect.center.x, TimelinePanel.LoopRect.center.y, -.002f, now);
                    if (VisibleResult(now, "direct_poke", "right", "loop_toggled"))
                        Next(Phase.PokeRetreat, now);
                    break;

                case Phase.PokeRetreat:
                    Frame(owner.Timeline.transform, .55f);
                    PlaceTimelineHand(TimelinePanel.LoopRect.center.x, TimelinePanel.LoopRect.center.y,
                        Mathf.Lerp(-.002f, .065f, Ease(elapsed, .35)), now);
                    if (elapsed >= .5) Next(Phase.RailApproach, now);
                    break;

                case Phase.RailApproach:
                    Frame(owner.Timeline.transform, .55f);
                    bool railContact = elapsed >= .60;
                    PlaceTimelineHand(RailX(.26f), TimelinePanel.RailRect.center.y,
                        railContact ? -.002f : Mathf.Lerp(.060f, .012f, Ease(elapsed, .55)), now);
                    if (railContact)
                    {
                        Need(owner.Timeline.Captured && input.LastSource == 2, "direct rail contact did not capture scrubbing");
                        railStart = ReadRail();
                        Next(Phase.RailDrag, now);
                    }
                    break;

                case Phase.RailDrag:
                    Frame(owner.Timeline.transform, .55f);
                    PlaceTimelineHand(RailX(Mathf.Lerp(.26f, .76f, Ease(elapsed, 1.7))),
                        TimelinePanel.RailRect.center.y, -.002f, now);
                    Need(owner.Timeline.Captured && input.LastSource == 2, "direct rail drag lost capture");
                    float current = ReadRail();
                    if (current >= railStart + .12f)
                    {
                        Mark("slider_drag", "right", "rail_moved");
                        LastRailFraction = current;
                    }
                    if (elapsed >= 1.8)
                    {
                        Need(current >= railStart + .35f, "direct rail drag did not change the recording cursor");
                        Next(Phase.RailRelease, now);
                    }
                    break;

                case Phase.RailRelease:
                    Frame(owner.Timeline.transform, .55f);
                    PlaceTimelineHand(RailX(.76f), TimelinePanel.RailRect.center.y,
                        Mathf.Lerp(-.002f, .065f, Ease(elapsed, .40)), now);
                    if (elapsed >= .40)
                    {
                        Need(!owner.Timeline.Captured, "withdrawn fingertip did not release the rail");
                        Mark("slider_drag", "right", "rail_moved");
                        LastRailFraction = ReadRail();
                    }
                    if (elapsed >= 1.15) return true;
                    break;
            }

            ReticleVisible = VisibleReticle.Invoke(null, new object[] { owner.view }) != null;
            return false;
        }

        internal void Draw() => hand?.Draw();

        void Mark(string action, string side, string result = null)
        {
            ActionKey = action;
            Side = side;
            Result = result;
        }

        bool VisibleResult(double now, string action, string side, string result)
        {
            if (resultSince < 0) resultSince = now;
            Mark(action, side, result);
            return now - resultSince >= VisibleResultSeconds;
        }

        void Next(Phase next, double now)
        {
            entered = now;
            resultSince = -1;
            phase = next;
        }

        PanelWindowController MenuWindow() => PanelWindowController.Windows.First(window =>
            window != null && window.Standalone && window.Target == owner.ConnectionWizard.transform);

        void Frame(Transform surface, float distance = 0)
        {
            var head = owner.view.transform;
            var center = surface.position;
            if (distance > 0)
                head.position = Vector3.Lerp(head.position, center - surface.forward * distance, .12f);
            var direction = center - head.position;
            if (direction.sqrMagnitude > .0001f)
                head.rotation = Quaternion.Slerp(head.rotation, Quaternion.LookRotation(direction, Vector3.up), .12f);
            owner.view.fieldOfView = Mathf.Lerp(owner.view.fieldOfView, distance > 0 ? 44 : 54, .10f);
        }

        Ray ControllerRay(Vector3 target, bool left, double elapsed)
        {
            var head = owner.view.transform;
            var yaw = Quaternion.Euler(0, head.eulerAngles.y, 0);
            var from = head.position + yaw * (Vector3.forward * .39f + Vector3.right * (left ? -.17f : .17f))
                - Vector3.up * .12f;
            var lead = 1 - Ease(elapsed, .65);
            return RayFrom(from, target + (head.right * .06f + head.up * .035f) * lead);
        }

        void ReleaseController(bool left, double now)
        {
            var head = owner.view.transform;
            StepController(new Ray(head.position, -head.forward), left, false, now);
        }

        void StepController(Ray ray, bool left, bool held, double now)
        {
            var device = Activator.CreateInstance(ControllerSample);
            ControllerSample.GetField("Tracked", Instance).SetValue(device, true);
            ControllerSample.GetField("HasTrigger", Instance).SetValue(device, true);
            ControllerSample.GetField("TriggerHeld", Instance).SetValue(device, held);
            ControllerSample.GetField("DeviceId", Instance).SetValue(device, left ? 101UL : 102UL);
            ControllerSample.GetField("Aim", Instance).SetValue(device, ray);
            Step(NoHand, left ? device : NoController, left ? NoController : device, null, now);
        }

        void RelaxedHand(Ray? gaze, bool held, double now)
        {
            var head = owner.view.transform;
            var tip = head.position + head.forward * .36f + head.right * .11f - head.up * .115f;
            StepHand(tip, head.forward, held, gaze, now);
        }

        void PlaceTimelineHand(float x, float y, float depth, double now)
        {
            var frame = owner.Timeline.transform;
            var direction = frame.forward;
            StepHand(frame.TransformPoint(new Vector3(x, y)) - direction * depth,
                direction, false, null, now);
        }

        void StepHand(Vector3 tip, Vector3 direction, bool held, Ray? gaze, double now)
        {
            hand.Update(tip, direction, held);
            var sample = ReadHand.Invoke(input, new object[] { hand.Hand, wasPinching });
            wasPinching = (bool)Pinching.GetValue(sample);
            Step(sample, NoController, NoController, gaze, now);
        }

        void Step(object rightHand, object leftController, object rightController, Ray? gaze, double now)
        {
            HideFeedback.Invoke(input, null);
            RunTracked.Invoke(input, new[] { NoHand, rightHand, leftController, rightController,
                (object)gaze.HasValue, gaze.GetValueOrDefault(), now });
        }

        bool Admitted(Ray ray) => !ButtonActivationGuard.Blocks(ray, input.NearestUiDistance(ray));

        bool HasReticle(string mode, int side) => HoverMode.GetValue(input).ToString() == mode &&
            (int)HoverSide.GetValue(input) == side && VisibleReticle.Invoke(null, new object[] { owner.view }) != null;

        float ReadRail() => (float)RailFraction.GetValue(owner.Timeline);
        static float RailX(float fraction) => Mathf.Lerp(TimelinePanel.RailRect.xMin, TimelinePanel.RailRect.xMax, fraction);
        static float Ease(double elapsed, double duration) => Mathf.SmoothStep(0, 1, Mathf.Clamp01((float)(elapsed / duration)));
        static Vector3 At(Transform frame, Rect bounds) => frame.TransformPoint(bounds.center);
        static Ray RayFrom(Vector3 from, Vector3 to) => new Ray(from, (to - from).normalized);

        internal void Dispose()
        {
            hand?.Dispose();
            hand = null;
            input.CancelCapturedInput();
            HideFeedback.Invoke(input, null);
        }

        void IDisposable.Dispose() => Dispose();

        static void Need(bool condition, string details)
        {
            if (!condition) throw new InvalidOperationException("Review tracked input: " + details);
        }
    }
}
#endif
