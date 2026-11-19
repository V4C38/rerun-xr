#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RerunXR.Presentation;
using Unity.Collections;
using UnityEngine;
using UnityEngine.XR.Hands;
using UnityEngine.XR.Hands.ProviderImplementation;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Produces a scripted XR joint stream for the Unity walkthrough.</summary>
    public sealed class ReviewTrackedHandPose : IDisposable
    {
        const string SubsystemId = "RerunXR Review Hand";
        const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        static readonly MethodInfo InitializeRenderer = typeof(TrackedHandPresentation).GetMethod("Start", PrivateInstance);
        static readonly MethodInfo DrawRenderer = typeof(TrackedHandPresentation).GetMethod("LateUpdate", PrivateInstance);
        static ReviewTrackedHandPose active;

        readonly Camera camera;
        readonly XRHandJoint[] joints = new XRHandJoint[XRHandJointID.EndMarker.ToIndex()];
        readonly XRHandJoint[] leftJoints = new XRHandJoint[XRHandJointID.EndMarker.ToIndex()];
        readonly XRHandSubsystem subsystem;
        readonly TrackedHandPresentation existingRenderer, captureRenderer;
        readonly bool existingRendererWasEnabled;
        Pose rootPose, leftRootPose;
        bool leftVisible;

        internal XRHand Hand => subsystem.rightHand;
        internal bool Visible { get; private set; }

        internal ReviewTrackedHandPose(WorkspacePresenter presenter)
        {
            if (!Application.isPlaying || active != null)
                throw new InvalidOperationException("The review hand requires a single Unity Play Mode capture.");
            camera = presenter.view;
            var systems = new List<XRHandSubsystem>();
            SubsystemManager.GetSubsystems(systems);
            if (systems.Any(item => item.running))
                throw new InvalidOperationException("The review hand requires an Editor session with no active hardware hand provider.");

            var descriptors = new List<XRHandSubsystemDescriptor>();
            SubsystemManager.GetSubsystemDescriptors(descriptors);
            var descriptor = descriptors.Find(item => item.id == SubsystemId);
            if (descriptor == null)
            {
                XRHandSubsystemDescriptor.Register(new XRHandSubsystemDescriptor.Cinfo
                {
                    id = SubsystemId,
                    providerType = typeof(Provider)
                });
                SubsystemManager.GetSubsystemDescriptors(descriptors);
                descriptor = descriptors.Find(item => item.id == SubsystemId);
            }
            if (descriptor == null)
                throw new InvalidOperationException("Unity did not register the review hand provider.");
            subsystem = descriptor.Create();
            existingRenderer = presenter.GetComponent<TrackedHandPresentation>();
            existingRendererWasEnabled = existingRenderer != null && existingRenderer.enabled;
            if (existingRenderer != null) existingRenderer.enabled = false;
            captureRenderer = presenter.gameObject.AddComponent<TrackedHandPresentation>();
            captureRenderer.enabled = false;
            active = this;
            try
            {
                InitializeRenderer.Invoke(captureRenderer, null);
                subsystem.Start();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal void Update(Vector3 fingertip, Vector3 direction, bool pinching) =>
            Update(fingertip, direction, pinching ? 1f : 0f);

        internal void Update(Vector3 fingertip, Vector3 direction, float pinch) =>
            UpdateJoints(fingertip, direction, pinch, false);

        internal void UpdatePair(Vector3 left, Vector3 right, Vector3 direction, float pinch)
        {
            // A two-hand reach has inward-facing wrists and a higher knuckle
            // line. Each fingertip stays at its authored interaction point.
            var raised = (direction.normalized + camera.transform.up * .20f).normalized;
            var inward = camera.transform.right * .22f;
            UpdateJoints(left, raised + inward, pinch, true);
            UpdateJoints(right, raised - inward, pinch, false);
        }

        void UpdateJoints(Vector3 fingertip, Vector3 direction, float pinch, bool isLeft)
        {
            var forward = direction.normalized;
            var dorsalUp = Vector3.ProjectOnPlane(camera.transform.up, forward);
            if (dorsalUp.sqrMagnitude < .01f)
                dorsalUp = Vector3.ProjectOnPlane(camera.transform.forward, forward);
            dorsalUp = Quaternion.AngleAxis(isLeft ? 11 : -11, forward) * dorsalUp.normalized;
            var lateral = Vector3.Cross(dorsalUp, forward).normalized * (isLeft ? -1 : 1);
            var rotation = Quaternion.LookRotation(forward, -dorsalUp);
            var origin = camera.transform.parent;
            var localRotation = origin != null ? Quaternion.Inverse(origin.rotation) * rotation : rotation;

            void Joint(XRHandJointID id, float x, float y, float z, float radius)
            {
                var world = fingertip + lateral * x + dorsalUp * y + forward * z;
                var pose = new Pose(origin != null ? origin.InverseTransformPoint(world) : world, localRotation);
                (isLeft ? leftJoints : joints)[id.ToIndex()] = XRHandProviderUtility.CreateJoint(isLeft ? Handedness.Left : Handedness.Right,
                    XRHandJointTrackingState.Pose | XRHandJointTrackingState.Radius, id, pose, radius);
                if (id == XRHandJointID.Wrist)
                {
                    if (isLeft) leftRootPose = pose;
                    else rootPose = pose;
                }
            }

            void RelaxedFinger(XRHandJointID metacarpal, float x, float length, float curl)
            {
                float baseDepth = -.065f - x * .20f;
                float baseHeight = -.001f - x * .09f;
                Joint(metacarpal, x * .77f, 0, -.122f, .008f);
                Joint(metacarpal + 1, x, baseHeight, baseDepth, .009f);

                // Use consecutive phalanx vectors so the finger bends along
                // an arc with realistic lengths, including in a loose pinch.
                float y = baseHeight, z = baseDepth;
                for (int segment = 0; segment < 3; segment++)
                {
                    float angle = (curl + segment * 23f) * Mathf.Deg2Rad;
                    float bone = length * (segment == 0 ? .030f : segment == 1 ? .021f : .016f);
                    y -= Mathf.Sin(angle) * bone;
                    z += Mathf.Cos(angle) * bone;
                    Joint(metacarpal + 2 + segment, x * (1f + .045f * (segment + 1)),
                        y, z, .008f - segment * .001f);
                }
            }

            void Thumb(XRHandJointID id, Vector3 resting, Vector3 closed, float radius)
            {
                var point = Vector3.Lerp(resting, closed, Mathf.Clamp01(pinch));
                Joint(id, point.x, point.y, point.z, radius);
            }

            Joint(XRHandJointID.Wrist, .026f, .003f, -.143f, .017f);
            Joint(XRHandJointID.Palm, .025f, .002f, -.107f, .017f);
            Joint(XRHandJointID.IndexMetacarpal, .009f, 0, -.130f, .008f);
            Joint(XRHandJointID.IndexProximal, .001f, -.005f, -.062f, .009f);
            Joint(XRHandJointID.IndexIntermediate, 0, .005f, -.033f, .008f);
            Joint(XRHandJointID.IndexDistal, 0, .005f, -.014f, .007f);
            Joint(XRHandJointID.IndexTip, 0, 0, 0, .006f);
            RelaxedFinger(XRHandJointID.MiddleMetacarpal, .018f, 1.09f, 21f);
            RelaxedFinger(XRHandJointID.RingMetacarpal, .035f, 1f, 29f);
            RelaxedFinger(XRHandJointID.LittleMetacarpal, .051f, .80f, 36f);

            Joint(XRHandJointID.ThumbMetacarpal, -.008f, -.009f, -.127f, .010f);
            Thumb(XRHandJointID.ThumbProximal,
                new Vector3(-.024f, -.014f, -.093f), new Vector3(-.019f, -.015f, -.080f), .009f);
            Thumb(XRHandJointID.ThumbDistal,
                new Vector3(-.037f, -.021f, -.061f), new Vector3(-.018f, -.018f, -.040f), .008f);
            Thumb(XRHandJointID.ThumbTip,
                new Vector3(-.046f, -.023f, -.035f), new Vector3(-.002f, -.003f, -.001f), .006f);

            if (isLeft) { leftVisible = true; return; }
            Visible = true;
            subsystem.TryUpdateHands(XRHandSubsystem.UpdateType.Dynamic);
            if (!subsystem.rightHand.isTracked || leftVisible && !subsystem.leftHand.isTracked)
                throw new InvalidOperationException("The review joint stream failed to report a tracked hand.");
        }

        internal void Hide()
        {
            leftVisible = false;
            Visible = false;
            subsystem.TryUpdateHands(XRHandSubsystem.UpdateType.Dynamic);
        }

        internal void Draw()
        {
            if (Visible) DrawRenderer.Invoke(captureRenderer, null);
        }

        public void Dispose()
        {
            if (active != this) return;
            active = null;
            Visible = false;
            subsystem.Stop();
            subsystem.Destroy();
            if (captureRenderer != null) UnityEngine.Object.Destroy(captureRenderer);
            if (existingRenderer != null) existingRenderer.enabled = existingRendererWasEnabled;
        }

        public sealed class Provider : XRHandSubsystemProvider
        {
            public override void Start() { }
            public override void Stop() { }
            public override void Destroy() { }

            public override void GetHandLayout(NativeArray<bool> handJointsInLayout)
            {
                for (int i = 0; i < handJointsInLayout.Length; i++)
                    handJointsInLayout[i] = true;
            }

            public override XRHandSubsystem.UpdateSuccessFlags TryUpdateHands(
                XRHandSubsystem.UpdateType updateType, ref Pose leftHandRootPose, NativeArray<XRHandJoint> leftHandJoints,
                ref Pose rightHandRootPose, NativeArray<XRHandJoint> rightHandJoints)
            {
                if (active == null || !active.Visible)
                    return XRHandSubsystem.UpdateSuccessFlags.None;
                rightHandRootPose = active.rootPose;
                for (int i = 0; i < active.joints.Length; i++)
                    rightHandJoints[i] = active.joints[i];
                var flags = XRHandSubsystem.UpdateSuccessFlags.RightHandRootPose | XRHandSubsystem.UpdateSuccessFlags.RightHandJoints;
                if (!active.leftVisible) return flags;
                leftHandRootPose = active.leftRootPose;
                for (int i = 0; i < active.leftJoints.Length; i++)
                    leftHandJoints[i] = active.leftJoints[i];
                return flags | XRHandSubsystem.UpdateSuccessFlags.LeftHandRootPose | XRHandSubsystem.UpdateSuccessFlags.LeftHandJoints;
            }
        }
    }
}
#endif
