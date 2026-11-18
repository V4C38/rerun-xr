using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem.Controls;
using UnityEngine.XR;
using UnityEngine.XR.Hands;
using UnityEngine.XR.OpenXR.Features.Interactions;
using InputSystem = UnityEngine.InputSystem.InputSystem;
using InputSystemUsages = UnityEngine.InputSystem.CommonUsages;
using TrackedDevice = UnityEngine.InputSystem.TrackedDevice;

namespace RerunXR.Presentation
{
    public sealed partial class TimelinePointerInput
    {
        internal struct HandDeviceSample
        {
            internal bool Tracked;
            internal bool HasTip, HasPalm, HasWrist;
            internal Pose Tip, Palm, Wrist;
            internal bool HasPinch, Pinching;
            internal int PinchDeviceId;
            internal Vector3 PinchOrigin;
            internal bool HasNativeAim, NativeAimReady;
            internal Ray NativeAim;
            internal bool HasJointAim, IndexExtended, IndexExtensionHeld;
            internal Ray JointAim;
            internal bool HasReach, PalmFacingHead, SystemGesture;
            internal float ForwardReach;
        }

        internal struct ControllerDeviceSample
        {
            internal bool Tracked, HasTrigger, TriggerHeld;
            internal ulong DeviceId;
            internal Ray Aim;
            internal float ScrollAxis;
        }

        struct ControllerObservation
        {
            internal InputDevice Device;
            internal ulong Id;
        }

        struct NativePinchSample
        {
            internal int DeviceId;
            internal bool Pressed;
        }

        const int JointPinchProvider = -1;
        const float PinchPressDistance = .028f;
        const float PinchReleaseDistance = .04f;
        const float IndexExtensionEnter = .8660254f; // cos(30°)
        const float IndexExtensionHold = .7071068f; // cos(45°)
        const int TrackedPositionAndRotation = 3;

        readonly List<InputDevice> controllerDevices = new List<InputDevice>(2);
        int leftPinchProvider, rightPinchProvider;
        ControllerObservation leftController, rightController;
        ulong nextControllerId;

        internal HandDeviceSample ReadHandDevice(XRHand hand, bool wasPinching)
        {
            if (!hand.isTracked || presenter?.view == null)
                return default;

            var sample = new HandDeviceSample { Tracked = true };
            sample.HasTip = TryHandJoint(hand, XRHandJointID.IndexTip, out sample.Tip);
            sample.HasPalm = TryHandJoint(hand, XRHandJointID.Palm, out sample.Palm);
            sample.HasWrist = TryHandJoint(hand, XRHandJointID.Wrist, out sample.Wrist);
            bool hasThumb = TryHandJoint(hand, XRHandJointID.ThumbTip, out var thumb);
            bool hasPinchJoints = sample.HasTip && hasThumb;
            float pinchDistance = hasPinchJoints ? Vector3.Distance(sample.Tip.position, thumb.position) : 0;
            sample.PinchOrigin = hasPinchJoints ? (sample.Tip.position + thumb.position) * .5f :
                sample.HasPalm ? sample.Palm.position : sample.HasWrist ? sample.Wrist.position : sample.Tip.position;

            bool isLeft = hand.handedness == Handedness.Left;
            var nativePinch = ReadNativeHand(isLeft, ref sample);
            ref int provider = ref (isLeft ? ref leftPinchProvider : ref rightPinchProvider);
            int observedProvider = provider != 0 ? provider :
                nativePinch.DeviceId != 0 ? nativePinch.DeviceId : JointPinchProvider;
            ObservePinch(ref provider, nativePinch, hasPinchJoints, pinchDistance, wasPinching,
                out sample.HasPinch, out sample.Pinching);
            if (sample.HasPinch)
                sample.PinchDeviceId = observedProvider;

            if (sample.HasTip &&
                TryHandJoint(hand, XRHandJointID.IndexProximal, out var proximal) &&
                TryHandJoint(hand, XRHandJointID.IndexIntermediate, out var intermediate))
            {
                sample.HasJointAim = TryJointHandAim(proximal.position, intermediate.position, sample.Tip.position,
                    out sample.JointAim, out sample.IndexExtended, out sample.IndexExtensionHeld);
            }

            if (sample.HasWrist || sample.HasPalm)
            {
                var head = presenter.view.transform;
                var handPose = sample.HasWrist ? sample.Wrist : sample.Palm;
                var yaw = Quaternion.Euler(0, head.eulerAngles.y, 0);
                sample.HasReach = true;
                sample.ForwardReach = Vector3.Dot(handPose.position - head.position, yaw * Vector3.forward);
                var towardHead = (head.position - handPose.position).normalized;
                sample.PalmFacingHead = Vector3.Dot(handPose.rotation * Vector3.up, towardHead) >
                    (presenter.theme != null ? presenter.theme.wristFacingThreshold : .7f);
            }
            return sample;
        }

        public bool IsPinching(XRHand hand, bool wasPinching)
        {
            var sample = sampledTrackedFrame == Time.frameCount && hand.isTracked
                ? trackedHands[hand.handedness == Handedness.Left ? 0 : 1] : ReadHandDevice(hand, wasPinching);
            return sample.HasPinch && sample.Pinching;
        }

        NativePinchSample ReadNativeHand(bool isLeft, ref HandDeviceSample sample)
        {
            var usage = isLeft ? InputSystemUsages.LeftHand : InputSystemUsages.RightHand;
            int provider = isLeft ? leftPinchProvider : rightPinchProvider;
            NativePinchSample latchedPinch = default;
            NativePinchSample profilePinch = default;
            NativePinchSample legacyPinch = default;
            Ray legacyAim = default;
            bool hasLegacyAim = false;
            foreach (var device in InputSystem.devices)
            {
                if (!device.enabled)
                    continue;
                bool matchingSide = false;
                foreach (var deviceUsage in device.usages)
                    matchingSide |= deviceUsage == usage;
                if (!matchingSide)
                    continue;

                if (device is HandInteractionProfile.HandInteraction profile)
                {
                    var pointer = profile.pointer.ReadValue();
                    if (pointer.isTracked &&
                        ((int)pointer.trackingState & TrackedPositionAndRotation) == TrackedPositionAndRotation &&
                        TryDeviceAim(pointer.position, pointer.rotation, out var ray))
                    {
                        sample.HasNativeAim = true;
                        sample.NativeAim = ray;
                        sample.NativeAimReady = profile.pointerActivateReady.isPressed;
                    }
                    if (profile.pinchReady.isPressed)
                    {
                        profilePinch = new NativePinchSample { DeviceId = device.deviceId, Pressed = profile.pinchTouched.isPressed };
                        if (profilePinch.DeviceId == provider)
                            latchedPinch = profilePinch;
                    }
                    continue;
                }

                // Optional aim devices on runtimes that expose the legacy layouts.
                bool meta = device.layout == "MetaAimHand";
                if ((!meta && device.layout != "PicoAimHand") || !(device is TrackedDevice tracked) ||
                    !tracked.isTracked.isPressed)
                    continue;
                var flags = device.TryGetChildControl<IntegerControl>("aimFlags");
                int aimFlags = flags == null ? 0 : flags.ReadValue();
                if ((aimFlags & 1) == 0)
                    continue;
                if (meta && (aimFlags & (int)MetaAimFlags.SystemGesture) != 0)
                {
                    sample.SystemGesture = true;
                    continue;
                }
                var pinch = device.TryGetChildControl<ButtonControl>("indexPressed");
                if (pinch != null)
                {
                    legacyPinch = new NativePinchSample { DeviceId = device.deviceId, Pressed = pinch.isPressed };
                    if (legacyPinch.DeviceId == provider)
                        latchedPinch = legacyPinch;
                }
                if ((aimFlags & 2) != 0 &&
                    (tracked.trackingState.ReadValue() & TrackedPositionAndRotation) == TrackedPositionAndRotation &&
                    TryDeviceAim(tracked.devicePosition.ReadValue(), tracked.deviceRotation.ReadValue(), out var legacyRay))
                {
                    hasLegacyAim = true;
                    legacyAim = legacyRay;
                }
            }

            // A legacy aim validity flag has no separate gesture readiness signal.
            // Keep the ray available but require articulated intent before using it.
            if (!sample.HasNativeAim && hasLegacyAim)
            {
                sample.HasNativeAim = true;
                sample.NativeAim = legacyAim;
            }
            if (latchedPinch.DeviceId != 0)
                return latchedPinch;
            return profilePinch.DeviceId != 0 ? profilePinch : legacyPinch;
        }

        static void ObservePinch(ref int provider, NativePinchSample native, bool hasJoints, float distance,
            bool wasPinching, out bool valid, out bool pressed)
        {
            valid = false;
            pressed = false;
            if (provider > 0 && native.DeviceId != provider)
            {
                // Losing native readiness yields a zero value. A tracked open
                // thumb/index pair can still independently prove release.
                if (hasJoints && distance >= PinchReleaseDistance)
                {
                    provider = 0;
                    valid = true;
                }
                return;
            }
            if (provider > 0 || provider == 0 && native.DeviceId != 0)
            {
                valid = true;
                pressed = native.Pressed;
                provider = pressed ? native.DeviceId : 0;
                return;
            }
            if (!hasJoints)
                return;

            valid = true;
            bool continuing = provider == JointPinchProvider || wasPinching;
            pressed = distance < (continuing ? PinchReleaseDistance : PinchPressDistance);
            provider = pressed ? JointPinchProvider : 0;
        }

        internal static bool TryJointHandAim(Vector3 proximal, Vector3 intermediate, Vector3 tip,
            out Ray ray, out bool extended, out bool extensionHeld)
        {
            ray = default;
            extended = extensionHeld = false;
            if (!IsFiniteDeviceVector(proximal) || !IsFiniteDeviceVector(intermediate) || !IsFiniteDeviceVector(tip))
                return false;
            var first = intermediate - proximal;
            var second = tip - intermediate;
            var direction = tip - proximal;
            if (first.sqrMagnitude < .000009f || second.sqrMagnitude < .000009f || direction.sqrMagnitude < .000009f)
                return false;
            float alignment = Vector3.Dot(first.normalized, second.normalized);
            extended = alignment >= IndexExtensionEnter;
            extensionHeld = alignment >= IndexExtensionHold;
            ray = new Ray(tip, direction.normalized);
            return true;
        }

        internal ControllerDeviceSample ReadControllerDevice(XRNode node, ulong preferredDeviceId = 0,
            bool wasTriggerHeld = false)
        {
            if (presenter?.view == null)
                return default;
            bool isLeft = node == XRNode.LeftHand;
            ref ControllerObservation observation = ref (isLeft ? ref leftController : ref rightController);
            if (observation.Id != 0 && (preferredDeviceId == 0 || preferredDeviceId == observation.Id) &&
                TryControllerSample(observation.Device, wasTriggerHeld, out var previous))
                return IdentifyController(ref observation, observation.Device, previous);

            var atNode = InputDevices.GetDeviceAtXRNode(node);
            if (TryControllerSample(atNode, wasTriggerHeld, out var fallback) && fallback.HasTrigger)
                return IdentifyController(ref observation, atNode, fallback);

            var fallbackDevice = atNode;
            var side = isLeft ? InputDeviceCharacteristics.Left : InputDeviceCharacteristics.Right;
            InputDevices.GetDevicesWithCharacteristics(InputDeviceCharacteristics.Controller | side, controllerDevices);
            foreach (var device in controllerDevices)
            {
                if (!TryControllerSample(device, wasTriggerHeld, out var sample))
                    continue;
                if (sample.HasTrigger)
                    return IdentifyController(ref observation, device, sample);
                if (!fallback.Tracked)
                {
                    fallback = sample;
                    fallbackDevice = device;
                }
            }
            return fallback.Tracked ? IdentifyController(ref observation, fallbackDevice, fallback) : default;
        }

        ControllerDeviceSample IdentifyController(ref ControllerObservation observation, InputDevice device,
            ControllerDeviceSample sample)
        {
            // Unity's XR device identity is opaque but has exact value equality.
            if (observation.Id == 0 || !observation.Device.Equals(device))
            {
                observation.Device = device;
                observation.Id = ++nextControllerId;
            }
            sample.DeviceId = observation.Id;
            return sample;
        }

        bool TryControllerSample(InputDevice device, bool wasTriggerHeld, out ControllerDeviceSample sample)
        {
            sample = default;
            if (!device.isValid || (device.characteristics & InputDeviceCharacteristics.Controller) == 0 ||
                (device.characteristics & InputDeviceCharacteristics.HandTracking) != 0 ||
                !device.TryGetFeatureValue(CommonUsages.isTracked, out var tracked) || !tracked)
                return false;

            // Prefer the OpenXR aim pose even when a runtime omits the grip pose.
            // ReadAimPose also supports the controller input used by the editor probe.
            var position = default(Vector3);
            var rotation = default(Quaternion);
            ReadAimPose(device, ref position, ref rotation);
            if (!TryDeviceAim(position, rotation, out sample.Aim) &&
                (!device.TryGetFeatureValue(CommonUsages.devicePosition, out position) ||
                 !device.TryGetFeatureValue(CommonUsages.deviceRotation, out rotation) ||
                 !TryDeviceAim(position, rotation, out sample.Aim)))
                return false;

            sample.Tracked = true;
            sample.HasTrigger = device.TryGetFeatureValue(CommonUsages.triggerButton, out sample.TriggerHeld);
            if (!sample.HasTrigger && device.TryGetFeatureValue(CommonUsages.trigger, out var trigger) &&
                IsFiniteDeviceFloat(trigger) && trigger >= 0 && trigger <= 1)
            {
                sample.HasTrigger = true;
                sample.TriggerHeld = trigger >= (wasTriggerHeld ? .45f : .55f);
            }
            if (device.TryGetFeatureValue(CommonUsages.primary2DAxis, out var stick) && IsFiniteDeviceFloat(stick.y))
                sample.ScrollAxis = Mathf.Clamp(stick.y, -1, 1);
            return true;
        }

        internal static void ReadAimPose(InputDevice device, ref Vector3 position, ref Quaternion rotation)
        {
            if (TryReadAimPose(device, "PointerPosition", "PointerRotation", out var aimPosition, out var aimRotation) ||
                TryReadAimPose(device, "pointerPosition", "pointerRotation", out aimPosition, out aimRotation))
            {
                position = aimPosition;
                rotation = aimRotation;
            }
        }

        static bool TryReadAimPose(InputDevice device, string positionUsage, string rotationUsage,
            out Vector3 position, out Quaternion rotation)
        {
            rotation = default;
            return device.TryGetFeatureValue(new InputFeatureUsage<Vector3>(positionUsage), out position) &&
                device.TryGetFeatureValue(new InputFeatureUsage<Quaternion>(rotationUsage), out rotation) &&
                IsFiniteDeviceVector(position) && IsValidDeviceRotation(rotation);
        }

        bool TryHandJoint(XRHand hand, XRHandJointID joint, out Pose world)
        {
            world = default;
            if (!hand.GetJoint(joint).TryGetPose(out var local) ||
                !IsFiniteDeviceVector(local.position) || !IsValidDeviceRotation(local.rotation))
                return false;
            var origin = presenter.view.transform.parent;
            world = new Pose(ToWorld(local.position), origin == null ? local.rotation : origin.rotation * local.rotation);
            return IsFiniteDeviceVector(world.position);
        }

        bool TryDeviceAim(Vector3 position, Quaternion rotation, out Ray ray)
        {
            ray = default;
            if (!IsFiniteDeviceVector(position) || !IsValidDeviceRotation(rotation))
                return false;
            var direction = rotation * Vector3.forward;
            var origin = presenter.view.transform.parent;
            position = ToWorld(position);
            if (origin != null)
                direction = origin.TransformDirection(direction);
            if (!IsFiniteDeviceVector(position) || !IsFiniteDeviceVector(direction) || direction.sqrMagnitude < .5f)
                return false;
            ray = new Ray(position, direction.normalized);
            return true;
        }

        static bool IsValidDeviceRotation(Quaternion rotation)
        {
            float length = Quaternion.Dot(rotation, rotation);
            return length >= .8f && length <= 1.2f;
        }

        static bool IsFiniteDeviceFloat(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        static bool IsFiniteDeviceVector(Vector3 value) =>
            IsFiniteDeviceFloat(value.x) && IsFiniteDeviceFloat(value.y) && IsFiniteDeviceFloat(value.z);
    }
}
