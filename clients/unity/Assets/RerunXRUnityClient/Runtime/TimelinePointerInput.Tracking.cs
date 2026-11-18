using System;
using UnityEngine;

namespace RerunXR.Presentation
{
    public sealed partial class TimelinePointerInput
    {
        const float ReachStart = .32f;
        const float ReachEnd = .27f;
        const double HandAimDelay = .12;
        const double ControllerMotionWindow = .75;
        const float TouchArmDepth = .006f;
        const float TouchPressDepth = .003f;
        const float TouchRetreatDepth = .018f;

        enum TrackedMode { None, Poke, NearPinch, Gaze, HandRay, Controller }

        sealed class PhysicalButton
        {
            ulong identity;
            bool ready;
            internal bool Held { get; private set; }
            internal bool Pressed { get; private set; }
            internal bool EligibleHeld => ready && Held;

            internal void Sample(bool valid, bool held, ulong device = 0)
            {
                Pressed = false;
                if (!valid || identity != device) ready = false;
                identity = device;
                if (!valid) return;
                Pressed = ready && held && !Held;
                Held = held;
                if (!held) ready = true;
            }

            internal void Fence()
            {
                ready = false;
                Pressed = false;
            }
        }

        sealed class TouchApproach
        {
            UiHit target;
            bool armed;
            bool waitingForRetreat;
            Vector3 contact;
            Vector3 normal;
            Vector3 initialContact, initialNormal;
            Transform frame;
            internal bool WaitingForRetreat => waitingForRetreat;

            internal void Fence()
            {
                armed = false;
                // A point that was already in contact must retreat when tracking returns.
            }

            internal bool Observe(Vector3 tip, bool hasHit, Ray ray, UiHit hit)
            {
                if (waitingForRetreat)
                {
                    var point = frame != null ? frame.TransformPoint(contact) : initialContact;
                    var direction = frame != null ? frame.TransformDirection(normal) : initialNormal;
                    if (Vector3.Dot(point - tip, direction) < TouchRetreatDepth) return false;
                    waitingForRetreat = false;
                }
                if (!hasHit || hit.GrabHandle)
                {
                    armed = false;
                    return false;
                }

                var hitPoint = ray.GetPoint(hit.Distance);
                float front = Vector3.Dot(hitPoint - tip, ray.direction);
                if (front >= TouchArmDepth)
                {
                    target = hit;
                    armed = true;
                    return false;
                }
                if (!armed || !target.SameControl(hit) || front > TouchPressDepth || front < -.012f)
                {
                    if (!target.SameControl(hit) || front < -.012f) armed = false;
                    return false;
                }

                armed = false;
                waitingForRetreat = true;
                frame = hit.Frame;
                initialContact = hitPoint;
                initialNormal = ray.direction;
                if (frame != null)
                {
                    contact = frame.InverseTransformPoint(hitPoint);
                    normal = frame.InverseTransformDirection(ray.direction);
                }
                return true;
            }
        }

        sealed class HandAimIntent
        {
            internal bool Armed;
            internal bool Native;
            internal bool Reaching;
            internal UiHit Hit;
            internal Ray Ray;
            double firstTargetTime;
            readonly OneEuroVector3 directionFilter = new OneEuroVector3();

            internal void Reset(bool clearReach = false)
            {
                Armed = false;
                Hit = default;
                directionFilter.Reset();
                if (clearReach) Reaching = false;
            }

            internal void Update(TimelinePointerInput owner, HandDeviceSample sample, bool near, double now)
            {
                Reaching = sample.Tracked && sample.HasReach &&
                    sample.ForwardReach >= (Reaching ? ReachEnd : ReachStart);
                bool nativeReady = sample.HasNativeAim && sample.NativeAimReady;
                bool jointReady = sample.HasJointAim && (Armed && !Native ? sample.IndexExtensionHeld : sample.IndexExtended);
                if (near || !Reaching || (sample.PalmFacingHead || sample.SystemGesture) || !nativeReady && !jointReady)
                {
                    Reset();
                    return;
                }

                var aim = nativeReady ? sample.NativeAim : sample.JointAim;
                if (!nativeReady)
                    aim.direction = directionFilter.Filter(aim.direction, now, 3, .25f, 1).normalized;
                if (!owner.TryUiHit(aim, out var hit) || !hit.Actionable)
                {
                    Reset();
                    return;
                }

                if (!Hit.SameControl(hit) || Native != nativeReady)
                {
                    firstTargetTime = now;
                    Armed = false;
                }
                Native = nativeReady;
                Hit = hit;
                Ray = aim;
                if (now - firstTargetTime >= HandAimDelay) Armed = true;
            }
        }

        sealed class ControllerAimIntent
        {
            ulong device;
            bool previousPose;
            Vector3 movementOrigin, movementDirection;
            double lastMotion = double.NegativeInfinity;
            internal bool Reaching;
            internal bool Aiming;

            internal void Update(TimelinePointerInput owner, ControllerDeviceSample sample, bool handsAvailable, bool hit, double now)
            {
                if (!sample.Tracked || device != sample.DeviceId)
                {
                    previousPose = Reaching = Aiming = false;
                    lastMotion = double.NegativeInfinity;
                    device = sample.DeviceId;
                    if (!sample.Tracked) return;
                }

                var rig = owner.presenter.view.transform.parent;
                var position = rig != null ? rig.InverseTransformPoint(sample.Aim.origin) : sample.Aim.origin;
                var direction = rig != null ? rig.InverseTransformDirection(sample.Aim.direction) : sample.Aim.direction;
                if (!previousPose)
                {
                    movementOrigin = position;
                    movementDirection = direction;
                    previousPose = true;
                }
                if (Vector3.Distance(position, movementOrigin) >= .02f || Vector3.Angle(direction, movementDirection) >= 4)
                {
                    lastMotion = now;
                    movementOrigin = position;
                    movementDirection = direction;
                }

                Reaching = owner.ForwardReach(sample.Aim.origin) >= (Reaching ? ReachEnd : ReachStart);
                Aiming = hit && Reaching && (!handsAvailable || now - lastMotion <= ControllerMotionWindow);
            }
        }

        readonly PhysicalButton[] handButtons = { new PhysicalButton(), new PhysicalButton() };
        readonly PhysicalButton[] controllerButtons = { new PhysicalButton(), new PhysicalButton() };
        readonly TouchApproach[] touches = { new TouchApproach(), new TouchApproach() };
        readonly HandAimIntent[] handIntents = { new HandAimIntent(), new HandAimIntent() };
        readonly ControllerAimIntent[] controllerIntents = { new ControllerAimIntent(), new ControllerAimIntent() };
        readonly HandDeviceSample[] trackedHands = new HandDeviceSample[2];
        readonly ControllerDeviceSample[] trackedControllers = new ControllerDeviceSample[2];
        readonly bool[] handReserved = new bool[2];
        int sampledTrackedFrame = -1;

        TrackedMode trackedMode, hoverMode;
        int trackedSide = -1, hoverSide = -1, preferredHandSide = 1;
        UiHit trackedHit, hoverHit;
        Ray gestureStartRay, gestureLastRay;
        Vector3 gestureHandOrigin, gestureLocalHand, gestureLocalOrigin, gestureLocalDirection;
        Matrix4x4 gestureFrameAtPress;
        Vector3 gestureContact, gestureContactNormal;
        Transform gestureFrame;
        object gestureSession;
        long gestureSourceGeneration;
        ulong gestureController;
        bool gestureNativeAim, gestureHadCapture;
        bool gestureUsesWrist;
        Vector3 wristAimOrigin, wristAimDirection;
        GeoMapPanelRenderer mapGesture;
        UiPointerReticle pointerReticle;
        int dispatchGeneration;
        bool publishingTrackedInput;
        UiHit publishedHit;
        TrackedMode fencedMode;
        int fencedSide;

        int PreferredSide => presenter.DominantRight ? 1 : 0;

        internal bool WorkingController(out ControllerDeviceSample sample)
        {
            int side = trackedMode == TrackedMode.Controller ? trackedSide : hoverMode == TrackedMode.Controller ? hoverSide : -1;
            sample = side >= 0 ? trackedControllers[side] : default;
            return side >= 0 && sample.Tracked;
        }

        float ForwardReach(Vector3 position)
        {
            var head = presenter.view.transform;
            var forward = Vector3.ProjectOnPlane(head.forward, Vector3.up);
            if (forward.sqrMagnitude < .0001f) forward = head.forward;
            return Vector3.Dot(position - head.position, forward.normalized);
        }

        static Vector3 DragOrigin(HandDeviceSample hand) =>
            hand.HasPalm ? hand.Palm.position : hand.HasWrist ? hand.Wrist.position : hand.PinchOrigin;

        void FenceTrackedInput()
        {
            for (int side = 0; side < 2; side++)
            {
                handButtons[side].Fence();
                controllerButtons[side].Fence();
                touches[side].Fence();
                handIntents[side].Reset(true);
                handReserved[side] = false;
            }
            hoverMode = TrackedMode.None;
            hoverHit = default;
        }

        void FenceCurrentGesture()
        {
            if (requireInputRelease && trackedMode != TrackedMode.None)
            {
                fencedMode = trackedMode;
                fencedSide = trackedSide;
            }
            if (trackedMode == TrackedMode.Controller) controllerButtons[trackedSide].Fence();
            else if (trackedMode != TrackedMode.None && trackedMode != TrackedMode.Poke) handButtons[trackedSide].Fence();
            if (mapGesture == null) return;
            controllerButtons[0].Fence();
            controllerButtons[1].Fence();
            mapGesture.Gesture(default, default, false);
            mapGesture = null;
        }

        void ResetTrackedGesture()
        {
            trackedMode = TrackedMode.None;
            trackedSide = -1;
            trackedHit = default;
            gestureFrame = null;
            gestureHadCapture = false;
        }

        void HidePointerFeedback()
        {
            if (aimCursor != null) aimCursor.SetActive(false);
            pointerReticle?.Hide();
        }

        void ClearPointerHover()
        {
            ClearReceiverHover();
            UpdateRoutedHover(default, false, 0);
            presenter.AssistantNarrator?.SetSphereHover(false);
            presenter.NavigationMenu?.Release();
            presenter.ClearPointHover();
            LastTargetKind = 0;
        }

        void ShowPointerFeedback(TrackedMode mode, Ray ray, UiHit hit, bool pressed)
        {
            if (mode == TrackedMode.Gaze)
            {
                ShowAim(ray, true, pressed);
                return;
            }
            if ((mode != TrackedMode.HandRay && mode != TrackedMode.Controller) || hit.Target == null) return;
            if (pointerReticle == null) pointerReticle = GetComponent<UiPointerReticle>() ?? gameObject.AddComponent<UiPointerReticle>();
            pointerReticle.Show(presenter.view, ray, hit.Distance, pressed, mode == TrackedMode.HandRay);
        }

        void PublishTracked(Ray ray, bool held, TrackedMode mode, UiHit hit, double now)
        {
            publishingTrackedInput = true;
            publishedHit = hit;
            try
            {
                int source = mode == TrackedMode.Controller ? 1 : mode == TrackedMode.Poke ? 2 : 3;
                Submit(presenter.Timeline, ray, held, source, now);
            }
            finally { publishingTrackedInput = false; publishedHit = default; }
        }

        bool RunTrackedInput(HandDeviceSample left, HandDeviceSample right, ControllerDeviceSample leftController,
            ControllerDeviceSample rightController, bool gazeReady, Ray gaze, double now)
        {
            trackedHands[0] = left;
            trackedHands[1] = right;
            trackedControllers[0] = leftController;
            trackedControllers[1] = rightController;
            sampledTrackedFrame = Time.frameCount;
            var gazeHit = default(UiHit);
            bool gazeOwnsTarget = gazeReady && TryUiHit(gaze, out gazeHit) && gazeHit.Actionable;
            bool handsAvailable = left.Tracked || right.Tracked;
            var nearLeft = SampleHand(0, now);
            var nearRight = SampleHand(1, now);
            var aimLeft = SampleController(0, handsAvailable, now);
            var aimRight = SampleController(1, handsAvailable, now);

            ObserveTrackedRelease();
            if (mapGesture != null && RouteMapGesture(aimLeft.Hit, aimRight.Hit)) return true;
            if (trackedMode != TrackedMode.None)
            {
                if (RouteMapGesture(aimLeft.Hit, aimRight.Hit)) return true;
                return ContinueTrackedGesture(now);
            }

            int first = PreferredSide;
            int second = 1 - first;
            var firstNear = first == 0 ? nearLeft : nearRight;
            var secondNear = first == 0 ? nearRight : nearLeft;
            var firstAim = first == 0 ? aimLeft : aimRight;
            var secondAim = first == 0 ? aimRight : aimLeft;

            if (HasWorkspaceHandCapture)
            {
                // Keep the other hand's existing feature-pin action during a workspace hold.
                for (int side = 0; side < 2; side++)
                {
                    var hand = trackedHands[side];
                    if (handButtons[side].Pressed && hand.HasTip && !presenter.Manipulator.HandCaptured(side == 0) &&
                        TryPinInputRay(hand.Tip.position, out var pinRay) && TryUiHit(pinRay, out var pinHit))
                        return BeginTrackedGesture(TrackedMode.NearPinch, side, pinRay, pinHit, now);
                }
                ClearPointerHover();
                return true;
            }

            if (firstNear.Pressed || secondNear.Pressed)
            {
                int side = firstNear.Pressed ? first : second;
                var near = firstNear.Pressed ? firstNear : secondNear;
                return BeginTrackedGesture(TrackedMode.Poke, side, near.Ray, near.Hit, now);
            }

            if (RouteMapGesture(aimLeft.Hit, aimRight.Hit)) return true;
            if (controllerButtons[first].Pressed || controllerButtons[second].Pressed)
            {
                int side = controllerButtons[first].Pressed ? first : second;
                var aim = controllerButtons[first].Pressed ? firstAim : secondAim;
                if (aim.Hit.Target != null && hoverHit.Actionable && !hoverHit.SameControl(aim.Hit))
                {
                    SetTrackedHover(TrackedMode.Controller, side, aim.Ray, aim.Hit, now);
                    return true;
                }
                return BeginTrackedGesture(TrackedMode.Controller, side, aim.Ray, aim.Hit, now);
            }

            int laserSide = hoverMode == TrackedMode.HandRay && hoverSide >= 0 && handIntents[hoverSide].Armed
                ? hoverSide : handIntents[first].Armed ? first : handIntents[second].Armed ? second : -1;
            if (laserSide >= 0)
            {
                var intent = handIntents[laserSide];
                if (handButtons[laserSide].Pressed && hoverMode == TrackedMode.HandRay && hoverSide == laserSide && hoverHit.SameControl(intent.Hit))
                    return BeginTrackedGesture(TrackedMode.HandRay, laserSide, intent.Ray, intent.Hit, now);
                SetTrackedHover(TrackedMode.HandRay, laserSide, intent.Ray, intent.Hit, now);
                return true;
            }

            // A close pinch can pick up a window's move/resize handles.
            if (firstNear.Hit.GrabHandle && handButtons[first].Pressed)
                return BeginTrackedGesture(TrackedMode.NearPinch, first, firstNear.Ray, firstNear.Hit, now);
            if (secondNear.Hit.GrabHandle && handButtons[second].Pressed)
                return BeginTrackedGesture(TrackedMode.NearPinch, second, secondNear.Ray, secondNear.Hit, now);

            int controllerSide = hoverMode == TrackedMode.Controller && hoverSide >= 0 && controllerIntents[hoverSide].Aiming
                ? hoverSide : controllerIntents[first].Aiming ? first : controllerIntents[second].Aiming ? second : -1;
            if (controllerSide >= 0)
            {
                var aim = controllerSide == 0 ? aimLeft : aimRight;
                SetTrackedHover(TrackedMode.Controller, controllerSide, aim.Ray, aim.Hit, now);
                return true;
            }

            if (gazeReady && (!hoverHit.Actionable || hoverMode == TrackedMode.Gaze))
            {
                int side = handButtons[first].Pressed ? first : handButtons[second].Pressed ? second : -1;
                if (side >= 0)
                {
                    var hand = trackedHands[side];
                    bool workspaceGrab = hand.HasTip && presenter.Manipulator?.HandGrabCandidate(hand.Tip.position) == true;
                    if (gazeOwnsTarget || gazeHit.Target == null && !workspaceGrab)
                        return BeginTrackedGesture(TrackedMode.Gaze, side, gaze, gazeHit, now);
                }
            }

            if (gazeReady)
            {
                SetTrackedHover(TrackedMode.Gaze, -1, gaze, gazeHit, now);
                return true;
            }
            hoverMode = TrackedMode.None;
            hoverHit = default;
            if (!handsAvailable && !leftController.Tracked && !rightController.Tracked) return false;

            var nearHover = firstNear.Hit.Actionable ? firstNear : secondNear;
            if (nearHover.Hit.Actionable)
                SetTrackedHover(TrackedMode.NearPinch, firstNear.Hit.Actionable ? first : second, nearHover.Ray, nearHover.Hit, now);
            else ClearPointerHover();
            return true;
        }

        void ObserveTrackedRelease()
        {
            if (!requireInputRelease || trackedMode != TrackedMode.None) return;
            if (fencedMode == TrackedMode.None)
            {
                // An interruption without a press allows any independently neutral channel.
                for (int side = 0; side < 2; side++)
                {
                    if (trackedHands[side].HasPinch && !trackedHands[side].Pinching ||
                        trackedControllers[side].Tracked && trackedControllers[side].HasTrigger && !trackedControllers[side].TriggerHeld)
                    {
                        requireInputRelease = previousHeld = false;
                        return;
                    }
                }
                return;
            }
            var hand = trackedHands[fencedSide];
            var controller = trackedControllers[fencedSide];
            bool released = fencedMode == TrackedMode.Controller ? controller.Tracked && controller.HasTrigger && !controller.TriggerHeld :
                fencedMode == TrackedMode.Poke ? hand.HasTip && !touches[fencedSide].WaitingForRetreat : hand.HasPinch && !hand.Pinching;
            if (!released) return;
            fencedMode = TrackedMode.None;
            requireInputRelease = previousHeld = false;
        }

        (Ray Ray, UiHit Hit, bool Pressed) SampleHand(int side, double now)
        {
            var sample = trackedHands[side];
            var button = handButtons[side];
            button.Sample(sample.Tracked && sample.HasPinch, sample.Pinching, unchecked((ulong)(sample.PinchDeviceId + 1)));
            handReserved[side] = sample.HasPinch && sample.Pinching && !button.EligibleHeld;

            var near = default(UiHit);
            var nearRay = default(Ray);
            bool nearFound = sample.HasTip && TryNearUiHit(sample.Tip.position, out nearRay, out near);
            bool poked = sample.HasTip && touches[side].Observe(sample.Tip.position, nearFound, nearRay, near);
            if (!sample.HasTip) touches[side].Fence();
            var intent = handIntents[side];
            var precedingHit = intent.Hit;
            var precedingRay = intent.Ray;
            bool precedingArmed = intent.Armed;
            bool wasNative = intent.Native;
            intent.Update(this, sample, nearFound, now);
            if (button.Pressed && precedingArmed && !intent.Armed && !nearFound && intent.Reaching &&
                (wasNative ? sample.HasNativeAim && !sample.NativeAimReady : sample.HasJointAim && !sample.IndexExtensionHeld) &&
                TryUiHit(precedingRay, out var previousHit) && precedingHit.SameControl(previousHit))
            {
                intent.Armed = true;
                intent.Native = wasNative;
                intent.Hit = previousHit;
                intent.Ray = precedingRay;
            }

            // Consume an armed pinch whose target disappeared before the press.
            if (precedingArmed && !intent.Armed && button.Pressed)
            {
                handReserved[side] = true;
                button.Fence();
            }
            if (button.Pressed && hoverMode == TrackedMode.HandRay && hoverSide != side)
            {
                // A background gaze target is never selected beneath a visible hand ray.
                handReserved[side] = true;
                button.Fence();
            }
            return (nearRay, near, poked);
        }

        (Ray Ray, UiHit Hit) SampleController(int side, bool handsAvailable, double now)
        {
            var sample = trackedControllers[side];
            controllerButtons[side].Sample(sample.Tracked && sample.HasTrigger, sample.TriggerHeld, sample.DeviceId);
            var hit = default(UiHit);
            bool found = sample.Tracked && TryUiHit(sample.Aim, out hit);
            controllerIntents[side].Update(this, sample, handsAvailable, found, now);
            return (sample.Aim, hit);
        }

        bool RouteMapGesture(UiHit left, UiHit right)
        {
            bool both = controllerButtons[0].EligibleHeld && controllerButtons[1].EligibleHeld &&
                trackedControllers[0].Tracked && trackedControllers[1].Tracked;
            if (mapGesture != null)
            {
                if (both && mapGesture.Interactive)
                {
                    mapGesture.Gesture(trackedControllers[0].Aim, trackedControllers[1].Aim, true);
                    return true;
                }
                FenceCurrentGesture();
                ResetTrackedGesture();
                previousHeld = false;
                return true;
            }

            if (!both || !controllerButtons[0].Pressed && !controllerButtons[1].Pressed ||
                !(left.Target is GeoMapPanelRenderer map) || map != right.Target ||
                HasWorkspaceHandCapture || (presenter.Onboarding?.AllowsWorkspace == false) ||
                (trackedMode != TrackedMode.None && (trackedMode != TrackedMode.Controller || trackedHit.Target != map)))
                return false;

            if (!map.Gesture(trackedControllers[0].Aim, trackedControllers[1].Aim, true)) return false;
            mapGesture = map;
            hoverMode = TrackedMode.None;
            hoverHit = default;
            return true;
        }

        void SetTrackedHover(TrackedMode mode, int side, Ray ray, UiHit hit, double now)
        {
            hoverMode = mode;
            hoverSide = side;
            hoverHit = hit;
            if (side >= 0 && mode != TrackedMode.Controller) preferredHandSide = side;
            if (!requireInputRelease) PublishTracked(ray, false, mode, hit, now);
            ShowPointerFeedback(mode, ray, hit, false);
        }

        bool BeginTrackedGesture(TrackedMode mode, int side, Ray ray, UiHit hit, double now)
        {
            trackedMode = mode;
            trackedSide = side;
            hoverMode = mode;
            hoverSide = side;
            hoverHit = trackedHit = hit;
            gestureSession = presenter.Session;
            gestureSourceGeneration = presenter.Session?.SourceGeneration ?? -1;
            gestureStartRay = gestureLastRay = ray;
            gestureFrame = hit.Frame;
            gestureHandOrigin = DragOrigin(trackedHands[side]);
            gestureNativeAim = handIntents[side].Native;
            gestureUsesWrist = trackedHands[side].HasWrist;
            if (gestureUsesWrist || trackedHands[side].HasPalm)
            {
                var pose = gestureUsesWrist ? trackedHands[side].Wrist : trackedHands[side].Palm;
                var inverse = Quaternion.Inverse(pose.rotation);
                wristAimOrigin = inverse * (ray.origin - pose.position);
                wristAimDirection = inverse * ray.direction;
            }
            gestureController = trackedControllers[side].DeviceId;
            if (gestureFrame != null)
            {
                gestureFrameAtPress = gestureFrame.localToWorldMatrix;
                gestureLocalHand = gestureFrame.InverseTransformPoint(gestureHandOrigin);
                gestureLocalOrigin = gestureFrame.InverseTransformPoint(ray.origin);
                gestureLocalDirection = gestureFrame.InverseTransformDirection(ray.direction);
                gestureContact = gestureFrame.InverseTransformPoint(ray.GetPoint(hit.Distance));
                gestureContactNormal = gestureLocalDirection;
            }
            if (mode != TrackedMode.Controller)
            {
                preferredHandSide = side;
                handReserved[side] = hit.Target != null;
            }
            // Physical edges are already fenced per device. The legacy release
            // latch remains for SubmitRay and tutorial action injection.
            requireInputRelease = false;
            fencedMode = TrackedMode.None;
            var generation = dispatchGeneration;
            PublishTracked(ray, true, mode, hit, now);
            if (generation == dispatchGeneration)
            {
                gestureHadCapture = HasRoutedCapture;
                ShowPointerFeedback(mode, ray, hit, !requireInputRelease);
            }
            return true;
        }

        bool ContinueTrackedGesture(double now)
        {
            var mode = trackedMode;
            int side = trackedSide;
            var hand = trackedHands[side];
            var controller = trackedControllers[side];
            bool ownerValid = mode == TrackedMode.Controller
                ? controller.Tracked && controller.HasTrigger && controller.DeviceId == gestureController
                : mode == TrackedMode.Poke ? hand.HasTip : hand.Tracked && hand.HasPinch;
            bool targetLost = (gestureHadCapture && !HasRoutedCapture) ||
                (!ReferenceEquals(trackedHit.Target, null) && trackedHit.Target == null) ||
                (gestureHadCapture && (!ReferenceEquals(gestureSession, presenter.Session) || gestureSourceGeneration != (presenter.Session?.SourceGeneration ?? -1)));
            if (!ownerValid || targetLost)
            {
                RequireInputRelease();
                ClearPointerHover();
                return true;
            }

            bool held = mode == TrackedMode.Controller ? controller.TriggerHeld : hand.Pinching;
            Ray ray;
            if (mode == TrackedMode.Controller) ray = controller.Aim;
            else if (mode == TrackedMode.Poke)
            {
                if (!TryPokeGestureRay(hand, out ray, out held))
                {
                    RequireInputRelease();
                    return true;
                }
            }
            else if (mode == TrackedMode.HandRay)
            {
                bool hasFrame = gestureUsesWrist ? hand.HasWrist : hand.HasPalm;
                if (gestureNativeAim && hand.HasNativeAim) ray = hand.NativeAim;
                else if (!gestureNativeAim && hasFrame)
                {
                    var pose = gestureUsesWrist ? hand.Wrist : hand.Palm;
                    ray = new Ray(pose.position + pose.rotation * wristAimOrigin, pose.rotation * wristAimDirection);
                }
                else if (!held) ray = gestureLastRay;
                else
                {
                    RequireInputRelease();
                    return true;
                }
            }
            else ray = HandDragRay(hand);

            if (mode != TrackedMode.Controller) handReserved[side] = trackedHit.Target != null;
            gestureLastRay = ray;
            var generation = dispatchGeneration;
            bool hasHit = TryUiHit(ray, out var visual);
            bool sameReceiver = hasHit && visual.SameReceiver(trackedHit);
            if (!held && trackedHit.Target == null && hasHit && !HasRoutedCapture) tap.Cancel();
            PublishTracked(ray, held, mode, sameReceiver ? visual : default, now);
            if (generation != dispatchGeneration) return true;
            if (held && sameReceiver) ShowPointerFeedback(mode, ray, visual, true);
            if (!held) ResetTrackedGesture();
            return true;
        }

        Ray HandDragRay(HandDeviceSample hand)
        {
            var position = DragOrigin(hand);
            if (gestureFrame == null || trackedHit.GrabHandle || pointerGrab != null)
                return new Ray(gestureStartRay.origin + position - gestureHandOrigin, gestureStartRay.direction);

            var displacement = position - gestureFrame.TransformPoint(gestureLocalHand);
            if (trackedHit.Target is TimelinePanel timeline && !timeline.LayerNavigation)
                return new Ray(gestureStartRay.origin + displacement, gestureStartRay.direction);

            return new Ray(gestureFrame.TransformPoint(gestureLocalOrigin) + displacement,
                gestureFrame.TransformDirection(gestureLocalDirection));
        }

        bool TryPokeGestureRay(HandDeviceSample hand, out Ray ray, out bool held)
        {
            ray = default;
            held = false;
            if (gestureFrame == null) return false;
            var point = gestureFrame.TransformPoint(gestureContact);
            var normal = gestureFrame.TransformDirection(gestureContactNormal).normalized;
            float depth = Vector3.Dot(point - hand.Tip.position, normal);
            if (depth < -.025f) return false;
            held = depth < TouchRetreatDepth;
            if (trackedHit.Slider)
                point += Vector3.ProjectOnPlane(hand.Tip.position - point, normal);
            ray = new Ray(point - normal * .1f, normal);
            if (trackedHit.Target is TimelinePanel timeline && !timeline.LayerNavigation && trackedHit.Slider)
                ray = new Ray(gestureFrameAtPress.MultiplyPoint3x4(gestureFrame.InverseTransformPoint(ray.origin)),
                    gestureFrameAtPress.MultiplyVector(gestureFrame.InverseTransformDirection(ray.direction)).normalized);
            return true;
        }
    }
}
