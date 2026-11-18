using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.OpenXR.Features.Interactions;

namespace RerunXR.Presentation
{
    public sealed partial class TimelinePointerInput
    {
        enum EyeProvider { None, OpenXR, XrDevice, PicoPose, PicoCombined }

        const double EyeWarmupSeconds = .08;
        const float MaxEyeOffset = .25f;
        const float MinEyeForwardDot = .258819f; // 75 degrees
        static readonly InputFeatureUsage<bool> PicoEyeTracked = new InputFeatureUsage<bool>("isEyeGazeTracked");
        static readonly InputFeatureUsage<uint> PicoEyeTrackingState = new InputFeatureUsage<uint>("eyeGazeTrackingState");
        static readonly InputFeatureUsage<Vector3> PicoEyePosition = new InputFeatureUsage<Vector3>("eyeGazePosition");
        static readonly InputFeatureUsage<Quaternion> PicoEyeRotation = new InputFeatureUsage<Quaternion>("eyeGazeRotation");
        static readonly InputFeatureUsage<uint> PicoCombinedStatus = new InputFeatureUsage<uint>("CombinedEyePoseStatus");
        static readonly InputFeatureUsage<Vector3> PicoCombinedPoint = new InputFeatureUsage<Vector3>("CombinedEyeGazePoint");
        static readonly InputFeatureUsage<Vector3> PicoCombinedDirection = new InputFeatureUsage<Vector3>("CombinedEyeGazeVector");
        readonly List<InputDevice> eyeDevices = new List<InputDevice>();
        readonly OneEuroVector3 gazeFilter = new OneEuroVector3();
        EyeProvider eyeProvider;
        int eyeProviderDevice;
        double eyeStarted = double.NaN, eyeStableSince;
        int eyeFrame = -1;
        bool eyeValid, loggedEyeReady;
        Ray eyeCached;
        string inputStatus = "Checking tracking";

#if UNITY_ANDROID && !UNITY_EDITOR
        const string PicoEyePermission = "com.picovr.permission.EYE_TRACKING";
        static bool eyePermissionRequested;
        static bool eyePermissionPending;
        static bool? eyePermissionGranted;
#endif

        public bool GazeAvailable => eyeValid;
        public bool EyeTrackingInitializing
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                if (eyePermissionPending) return true;
#endif
                return double.IsNaN(eyeStarted) || Time.realtimeSinceStartupAsDouble - eyeStarted < 2;
            }
        }
        public string InputStatus => UiLocalization.Text(inputStatus);

        void InitializeGaze()
        {
            if (double.IsNaN(eyeStarted)) eyeStarted = Time.realtimeSinceStartupAsDouble;
        }

        void ResetGaze()
        {
            eyeFrame = -1;
            eyeValid = false;
            eyeCached = default;
            ClearEyeProvider();
#if UNITY_ANDROID && !UNITY_EDITOR
            eyePermissionGranted = null;
#endif
        }

        void ClearEyeProvider()
        {
            if (eyeProvider == EyeProvider.None) return;
            eyeProvider = EyeProvider.None;
            gazeFilter.Reset();
        }

        public bool EyeRay(out Ray ray)
        {
            if (eyeFrame != Time.frameCount)
            {
                InitializeGaze();
                eyeFrame = Time.frameCount;
                eyeValid = ReadEyeRay(out eyeCached);
                if (eyeValid && !loggedEyeReady)
                {
                    loggedEyeReady = true;
                    double seconds = Time.realtimeSinceStartupAsDouble - eyeStarted;
                    Debug.Log("XR_EYE_READY seconds=" + seconds.ToString("F3", CultureInfo.InvariantCulture));
                }
            }

            ray = eyeCached;
            return eyeValid;
        }

        bool ReadEyeRay(out Ray ray)
        {
            ray = default;
            var head = presenter?.view?.transform;
            if (head == null)
            {
                ClearEyeProvider();
                return false;
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!Application.isFocused)
            {
                ClearEyeProvider();
                return false;
            }
            if (!EyePermissionGranted())
            {
                ClearEyeProvider();
                inputStatus = "Touch controls · eye permission required";
                return false;
            }
#endif
            if (!TryReadEyeSample(head, out var sample, out var provider, out int device))
            {
                ClearEyeProvider();
                inputStatus = "Touch controls · eyes unavailable";
                return false;
            }

            double now = Time.realtimeSinceStartupAsDouble;
            if (provider != eyeProvider || device != eyeProviderDevice)
            {
                eyeProvider = provider;
                eyeProviderDevice = device;
                eyeStableSince = now;
                gazeFilter.Reset();
            }
            if (now - eyeStableSince < EyeWarmupSeconds)
            {
                inputStatus = "Stabilizing eyes";
                return false;
            }

            inputStatus = "Eyes + pinch";
            ray = new Ray(sample.origin, gazeFilter.Filter(sample.direction, now, 2, .15f, 1).normalized);
            return true;
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        static bool EyePermissionGranted()
        {
            eyePermissionGranted ??= UnityEngine.Android.Permission.HasUserAuthorizedPermission(PicoEyePermission);
            if (eyePermissionGranted.Value) return true;
            if (eyePermissionRequested) return false;

            eyePermissionRequested = true;
            eyePermissionPending = true;
            var callbacks = new UnityEngine.Android.PermissionCallbacks();
            callbacks.PermissionGranted += _ => CompleteEyePermission(true);
            callbacks.PermissionDenied += _ => CompleteEyePermission(false);
            callbacks.PermissionDeniedAndDontAskAgain += _ => CompleteEyePermission(false);
            UnityEngine.Android.Permission.RequestUserPermission(PicoEyePermission, callbacks);
            return false;
        }

        static void CompleteEyePermission(bool granted)
        {
            eyePermissionGranted = granted;
            eyePermissionPending = false;
        }
#endif

        bool TryReadEyeSample(Transform head, out Ray ray, out EyeProvider provider, out int deviceId)
        {
            foreach (var device in UnityEngine.InputSystem.InputSystem.devices)
            {
                if (!(device is EyeGazeInteraction.EyeGazeDevice eyes)) continue;
                var pose = eyes.pose.ReadValue();
                if (!TryTrackingSpaceEyeRay(head, pose.trackingState, pose.position, pose.rotation, out ray)) continue;
                provider = EyeProvider.OpenXR;
                deviceId = device.deviceId;
                return true;
            }

            InputDevices.GetDevicesWithCharacteristics(InputDeviceCharacteristics.EyeTracking, eyeDevices);
            foreach (var device in eyeDevices)
            {
                if (TryEyeDevicePose(head, device, false, out ray))
                {
                    provider = EyeProvider.XrDevice;
                }
                else if (TryEyeDevicePose(head, device, true, out ray))
                {
                    provider = EyeProvider.PicoPose;
                }
                else if (TryPicoCombinedEyeRay(head, device, out ray))
                {
                    provider = EyeProvider.PicoCombined;
                }
                else continue;

                deviceId = device.GetHashCode();
                return true;
            }

            ray = default;
            provider = EyeProvider.None;
            deviceId = 0;
            return false;
        }

        static bool TryEyeDevicePose(Transform head, InputDevice device, bool pico, out Ray ray)
        {
            ray = default;
            bool hasState;
            InputTrackingState state;
            if (pico)
            {
                hasState = device.TryGetFeatureValue(PicoEyeTrackingState, out uint picoState);
                state = (InputTrackingState)picoState;
            }
            else hasState = device.TryGetFeatureValue(CommonUsages.trackingState, out state);

            if (!device.TryGetFeatureValue(pico ? PicoEyeRotation : EyeTrackingUsages.gazeRotation, out var rotation))
                return false;
            bool hasPosition = device.TryGetFeatureValue(pico ? PicoEyePosition : EyeTrackingUsages.gazePosition, out var position);
            if (!hasState)
            {
                if (!device.TryGetFeatureValue(pico ? PicoEyeTracked : CommonUsages.isTracked, out bool tracked) || !tracked)
                    return false;

                state = InputTrackingState.Rotation;
                if (hasPosition) state |= InputTrackingState.Position;
            }
            else if (!hasPosition) state &= ~InputTrackingState.Position;

            return TryTrackingSpaceEyeRay(head, state, position, rotation, out ray);
        }

        static bool TryPicoCombinedEyeRay(Transform head, InputDevice device, out Ray ray)
        {
            ray = default;
            // PICO's combined status is 0 or 1. The individual eye statuses are bit masks.
            if (!device.TryGetFeatureValue(PicoCombinedStatus, out uint status) || status != 1 ||
                !device.TryGetFeatureValue(PicoCombinedDirection, out var direction))
                return false;

            bool hasPoint = device.TryGetFeatureValue(PicoCombinedPoint, out var point) &&
                FiniteEyeValue(point.sqrMagnitude) && point.sqrMagnitude <= MaxEyeOffset * MaxEyeOffset;
            var origin = hasPoint ? head.TransformPoint(point) : head.position;
            return TryWorldEyeRay(head, origin, head.TransformDirection(direction), out ray);
        }

        internal static bool TryTrackingSpaceEyeRay(Transform head, InputTrackingState state, Vector3 position,
            Quaternion rotation, out Ray ray)
        {
            ray = default;
            float rotationLength = Quaternion.Dot(rotation, rotation);
            if ((state & InputTrackingState.Rotation) == 0 || !FiniteEyeValue(rotationLength) ||
                rotationLength < .8f || rotationLength > 1.2f)
                return false;

            var trackingOrigin = head.parent;
            var direction = rotation.normalized * Vector3.forward;
            if (trackingOrigin != null) direction = trackingOrigin.TransformDirection(direction);
            var origin = head.position;
            if ((state & InputTrackingState.Position) != 0)
                origin = trackingOrigin != null ? trackingOrigin.TransformPoint(position) : position;

            return TryWorldEyeRay(head, origin, direction, out ray);
        }

        static bool TryWorldEyeRay(Transform head, Vector3 origin, Vector3 direction, out Ray ray)
        {
            ray = default;
            float eyeOffsetSquared = (origin - head.position).sqrMagnitude;
            float directionLengthSquared = direction.sqrMagnitude;
            if (!FiniteEyeValue(eyeOffsetSquared) || eyeOffsetSquared > MaxEyeOffset * MaxEyeOffset ||
                !FiniteEyeValue(directionLengthSquared) || directionLengthSquared < .000001f)
                return false;

            direction /= Mathf.Sqrt(directionLengthSquared);
            if (Vector3.Dot(head.forward, direction) < MinEyeForwardDot) return false;
            ray = new Ray(origin, direction);
            return true;
        }

        static bool FiniteEyeValue(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
