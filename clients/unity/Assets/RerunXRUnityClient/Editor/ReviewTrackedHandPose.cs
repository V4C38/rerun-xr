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

        internal void UpdatePair(Vector3 left, Vector3 right, Vector3 direction, float pinch, float? rightPinch = null)
        {
            // A two-hand reach has inward-facing wrists and a higher knuckle
            // line. Each fingertip stays at its authored interaction point.
            var raised = (direction.normalized + camera.transform.up * .20f).normalized;
            var inward = camera.transform.right * .22f;
            UpdateJoints(left, raised + inward, pinch, true);
            UpdateJoints(right, raised - inward + camera.transform.up * .08f, rightPinch ?? pinch, false);
        }

        // Joint positions and radii from the IWER 2.6.0 Oculus hand profiles used by
        // the Spectacles Dimensional OS WebXR integration fixture.
        /*
        MIT License

        Copyright (c) Meta Platforms, Inc. and affiliates.

        Permission is hereby granted, free of charge, to any person obtaining a copy
        of this software and associated documentation files (the "Software"), to deal
        in the Software without restriction, including without limitation the rights
        to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
        copies of the Software, and to permit persons to whom the Software is
        furnished to do so, subject to the following conditions:

        The above copyright notice and this permission notice shall be included in all
        copies or substantial portions of the Software.

        THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
        IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
        FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
        AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
        LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
        OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
        SOFTWARE.
        */
        static readonly XRHandJointID[] PoseJoints =
        {
            XRHandJointID.Wrist, XRHandJointID.Palm,
            XRHandJointID.ThumbMetacarpal, XRHandJointID.ThumbProximal,
            XRHandJointID.ThumbDistal, XRHandJointID.ThumbTip,
            XRHandJointID.IndexMetacarpal, XRHandJointID.IndexProximal,
            XRHandJointID.IndexIntermediate, XRHandJointID.IndexDistal,
            XRHandJointID.IndexTip, XRHandJointID.MiddleMetacarpal,
            XRHandJointID.MiddleProximal, XRHandJointID.MiddleIntermediate,
            XRHandJointID.MiddleDistal, XRHandJointID.MiddleTip,
            XRHandJointID.RingMetacarpal, XRHandJointID.RingProximal,
            XRHandJointID.RingIntermediate, XRHandJointID.RingDistal,
            XRHandJointID.RingTip, XRHandJointID.LittleMetacarpal,
            XRHandJointID.LittleProximal, XRHandJointID.LittleIntermediate,
            XRHandJointID.LittleDistal, XRHandJointID.LittleTip,
        };

        static readonly Vector4[] RelaxedPose =
        {
            new Vector4(-0.0491359f, 0.0021464f, 0.1170200f, 0.0214608f), // Wrist
            new Vector4(-0.0287690f, 0.0287262f, 0.0610468f, 0.0180000f), // Palm
            new Vector4(-0.0106438f, 0.0006937f, 0.0873664f, 0.0193825f), // ThumbMetacarpal
            new Vector4(0.0155472f, -0.0003481f, 0.0681300f, 0.0122830f), // ThumbProximal
            new Vector4(0.0433072f, 0.0034092f, 0.0492292f, 0.0097688f), // ThumbDistal
            new Vector4(0.0620033f, 0.0040696f, 0.0332221f, 0.0087688f), // ThumbTip
            new Vector4(-0.0200981f, 0.0087708f, 0.0866039f, 0.0212283f), // IndexMetacarpal
            new Vector4(-0.0001774f, 0.0389001f, 0.0390734f, 0.0102953f), // IndexProximal
            new Vector4(0.0161793f, 0.0548294f, 0.0087881f, 0.0085381f), // IndexIntermediate
            new Vector4(0.0259905f, 0.0599027f, -0.0128606f, 0.0076362f), // IndexDistal
            new Vector4(0.0336249f, 0.0642142f, -0.0334613f, 0.0066362f), // IndexTip
            new Vector4(-0.0362785f, 0.0115797f, 0.0855014f, 0.0212320f), // MiddleMetacarpal
            new Vector4(-0.0212595f, 0.0458726f, 0.0365921f, 0.0111739f), // MiddleProximal
            new Vector4(-0.0145706f, 0.0678968f, 0.0003579f, 0.0080310f), // MiddleIntermediate
            new Vector4(-0.0103923f, 0.0741424f, -0.0261471f, 0.0076294f), // MiddleDistal
            new Vector4(-0.0069718f, 0.0802418f, -0.0501415f, 0.0066294f), // MiddleTip
            new Vector4(-0.0540248f, 0.0157977f, 0.0815230f, 0.0190883f), // RingMetacarpal
            new Vector4(-0.0416236f, 0.0417187f, 0.0358297f, 0.0099221f), // RingProximal
            new Vector4(-0.0399909f, 0.0643879f, 0.0041416f, 0.0076117f), // RingIntermediate
            new Vector4(-0.0378335f, 0.0733474f, -0.0207826f, 0.0072311f), // RingDistal
            new Vector4(-0.0344557f, 0.0802423f, -0.0439227f, 0.0062311f), // RingTip
            new Vector4(-0.0619186f, 0.0136201f, 0.0785020f, 0.0180883f), // LittleMetacarpal
            new Vector4(-0.0615024f, 0.0327412f, 0.0370511f, 0.0084834f), // LittleProximal
            new Vector4(-0.0660819f, 0.0497557f, 0.0118860f, 0.0067642f), // LittleIntermediate
            new Vector4(-0.0687975f, 0.0549485f, -0.0075617f, 0.0064260f), // LittleDistal
            new Vector4(-0.0694751f, 0.0613851f, -0.0285435f, 0.0054260f), // LittleTip
        };

        static readonly Vector4[] PointPose =
        {
            new Vector4(-0.0578913f, 0.0167089f, 0.1118335f, 0.0214608f), // Wrist
            new Vector4(-0.0319759f, 0.0364149f, 0.0557388f, 0.0180000f), // Palm
            new Vector4(-0.0164882f, 0.0127086f, 0.0886234f, 0.0193825f), // ThumbMetacarpal
            new Vector4(0.0131124f, 0.0125080f, 0.0751751f, 0.0122830f), // ThumbProximal
            new Vector4(0.0415035f, 0.0160396f, 0.0571905f, 0.0097688f), // ThumbDistal
            new Vector4(0.0654833f, 0.0168370f, 0.0516641f, 0.0087688f), // ThumbTip
            new Vector4(-0.0259257f, 0.0199826f, 0.0847933f, 0.0212283f), // IndexMetacarpal
            new Vector4(-0.0015710f, 0.0430782f, 0.0346576f, 0.0102953f), // IndexProximal
            new Vector4(0.0140239f, 0.0528359f, 0.0014903f, 0.0085381f), // IndexIntermediate
            new Vector4(0.0234823f, 0.0563385f, -0.0206217f, 0.0076362f), // IndexDistal
            new Vector4(0.0309679f, 0.0628161f, -0.0407031f, 0.0066362f), // IndexTip
            new Vector4(-0.0418445f, 0.0224748f, 0.0817730f, 0.0212320f), // MiddleMetacarpal
            new Vector4(-0.0221073f, 0.0503550f, 0.0297045f, 0.0111739f), // MiddleProximal
            new Vector4(-0.0171695f, 0.0225843f, -0.0026549f, 0.0080310f), // MiddleIntermediate
            new Vector4(-0.0217062f, -0.0006044f, 0.0115114f, 0.0076294f), // MiddleDistal
            new Vector4(-0.0243827f, -0.0026928f, 0.0362725f, 0.0066294f), // MiddleTip
            new Vector4(-0.0594423f, 0.0264606f, 0.0747822f, 0.0190883f), // RingMetacarpal
            new Vector4(-0.0424937f, 0.0467498f, 0.0277222f, 0.0099221f), // RingProximal
            new Vector4(-0.0374928f, 0.0162851f, 0.0038980f, 0.0076117f), // RingIntermediate
            new Vector4(-0.0381306f, -0.0020653f, 0.0231074f, 0.0072311f), // RingDistal
            new Vector4(-0.0390594f, 0.0041763f, 0.0466573f, 0.0062311f), // RingTip
            new Vector4(-0.0671524f, 0.0241958f, 0.0713755f, 0.0180883f), // LittleMetacarpal
            new Vector4(-0.0627391f, 0.0385596f, 0.0282689f, 0.0084834f), // LittleProximal
            new Vector4(-0.0542823f, 0.0138708f, 0.0120612f, 0.0067642f), // LittleIntermediate
            new Vector4(-0.0517369f, 0.0014194f, 0.0279054f, 0.0064260f), // LittleDistal
            new Vector4(-0.0509863f, 0.0084631f, 0.0486889f, 0.0054260f), // LittleTip
        };

        static readonly Vector4[] PinchPose =
        {
            new Vector4(-0.0686741f, -0.0094238f, 0.1062777f, 0.0214608f), // Wrist
            new Vector4(-0.0405619f, 0.0223460f, 0.0554080f, 0.0180000f), // Palm
            new Vector4(-0.0321226f, -0.0119683f, 0.0719423f, 0.0193825f), // ThumbMetacarpal
            new Vector4(-0.0176257f, -0.0196748f, 0.0438792f, 0.0122830f), // ThumbProximal
            new Vector4(-0.0071267f, -0.0210214f, 0.0117866f, 0.0097688f), // ThumbDistal
            new Vector4(0.0003423f, -0.0245280f, -0.0114109f, 0.0087688f), // ThumbTip
            new Vector4(-0.0380374f, -0.0020236f, 0.0762674f, 0.0212283f), // IndexMetacarpal
            new Vector4(-0.0068694f, 0.0339382f, 0.0420644f, 0.0102953f), // IndexProximal
            new Vector4(0.0033307f, 0.0148409f, 0.0109240f, 0.0085381f), // IndexIntermediate
            new Vector4(0.0021551f, -0.0058362f, -0.0017938f, 0.0076362f), // IndexDistal
            new Vector4(-0.0013159f, -0.0252221f, -0.0124426f, 0.0066362f), // IndexTip
            new Vector4(-0.0539509f, 0.0030634f, 0.0740294f, 0.0212320f), // MiddleMetacarpal
            new Vector4(-0.0271728f, 0.0416287f, 0.0367867f, 0.0111739f), // MiddleProximal
            new Vector4(-0.0103092f, 0.0529677f, -0.0010256f, 0.0080310f), // MiddleIntermediate
            new Vector4(-0.0004834f, 0.0510347f, -0.0266907f, 0.0076294f), // MiddleDistal
            new Vector4(0.0081590f, 0.0500404f, -0.0501206f, 0.0066294f), // MiddleTip
            new Vector4(-0.0673291f, 0.0079021f, 0.0720973f, 0.0190883f), // RingMetacarpal
            new Vector4(-0.0471299f, 0.0380613f, 0.0321477f, 0.0099221f), // RingProximal
            new Vector4(-0.0357934f, 0.0612796f, 0.0029399f, 0.0076117f), // RingIntermediate
            new Vector4(-0.0262918f, 0.0680039f, -0.0209483f, 0.0072311f), // RingDistal
            new Vector4(-0.0163456f, 0.0730051f, -0.0426387f, 0.0062311f), // RingTip
            new Vector4(-0.0746017f, 0.0062340f, 0.0675689f, 0.0180883f), // LittleMetacarpal
            new Vector4(-0.0669775f, 0.0294824f, 0.0290286f, 0.0084834f), // LittleProximal
            new Vector4(-0.0644720f, 0.0514440f, 0.0076943f, 0.0067642f), // LittleIntermediate
            new Vector4(-0.0618792f, 0.0603643f, -0.0103683f, 0.0064260f), // LittleDistal
            new Vector4(-0.0567962f, 0.0704201f, -0.0292144f, 0.0054260f), // LittleTip
        };

        static Vector4 Sample(Vector4[] neutral, XRHandJointID id, float pinch) =>
            Vector4.Lerp(neutral[id.ToIndex() - XRHandJointID.Wrist.ToIndex()],
                PinchPose[id.ToIndex() - XRHandJointID.Wrist.ToIndex()], pinch);

        static float FlexNoise(float seed, float time) =>
            Mathf.Clamp01(Mathf.PerlinNoise(seed, time)) * 2f - 1f;

        static Vector3 MoveFreeFinger(Vector3 offset, Vector4[] neutral, Vector4 tip,
            XRHandJointID joint, XRHandJointID knuckle, float amount, float seconds, float seed, float amplitude)
        {
            // Blend slow changes in tension with smaller, faster adjustments. Each finger
            // and hand uses a separate noise field so the motion never falls into a cadence.
            float curl = amplitude * (.85f * FlexNoise(seed, seconds * .94f) +
                .15f * FlexNoise(seed + 8.3f, seconds * 2.3f));
            float drift = 1.8f * FlexNoise(seed + 17.1f, seconds * .76f);

            if (joint > knuckle + 1)
            {
                var hinge = (Vector3)(Sample(neutral, knuckle + 1, amount) - tip);
                float bend = curl * .38f + 1.6f * FlexNoise(seed + 29.7f, seconds * 1.24f);
                offset = hinge + Quaternion.Euler(bend, 0, 0) * (offset - hinge);
            }

            var root = (Vector3)(Sample(neutral, knuckle, amount) - tip);
            return root + Quaternion.Euler(curl, drift, 0) * (offset - root);
        }

        void UpdateJoints(Vector3 fingertip, Vector3 direction, float pinch, bool isLeft)
        {
            var forward = direction.normalized;
            var dorsalUp = Vector3.ProjectOnPlane(camera.transform.up, forward);
            if (dorsalUp.sqrMagnitude < .01f)
                dorsalUp = Vector3.ProjectOnPlane(camera.transform.forward, forward);
            dorsalUp = Quaternion.AngleAxis(isLeft ? 11 : -11, forward) * dorsalUp.normalized;
            var cameraRight = Vector3.Cross(dorsalUp, forward).normalized;
            var rotation = Quaternion.LookRotation(forward, -dorsalUp);
            var origin = camera.transform.parent;
            var localRotation = origin != null ? Quaternion.Inverse(origin.rotation) * rotation : rotation;

            float amount = Mathf.Clamp01(pinch);
            var neutral = leftVisible || isLeft ? RelaxedPose : PointPose;
            var tip = Sample(neutral, XRHandJointID.IndexTip, amount);
            var points = isLeft ? leftJoints : joints;
            // Keep the index and thumb on the exact target during the pinch.
            float seconds = PresentationTime.Now;
            float seed = isLeft ? 2.73f : 58.24f;
            foreach (var id in PoseJoints)
            {
                var sample = Sample(neutral, id, amount);
                Vector3 offset = (Vector3)(sample - tip);
                if (id >= XRHandJointID.MiddleIntermediate && id <= XRHandJointID.MiddleTip)
                    offset = MoveFreeFinger(offset, neutral, tip, id, XRHandJointID.MiddleProximal,
                        amount, seconds, seed, 7f);
                else if (id >= XRHandJointID.RingIntermediate && id <= XRHandJointID.RingTip)
                    offset = MoveFreeFinger(offset, neutral, tip, id, XRHandJointID.RingProximal,
                        amount, seconds, seed + 11.42f, 8f);
                else if (id >= XRHandJointID.LittleIntermediate && id <= XRHandJointID.LittleTip)
                    offset = MoveFreeFinger(offset, neutral, tip, id, XRHandJointID.LittleProximal,
                        amount, seconds, seed + 24.91f, 9f);
                // IWER stores left-hand WebXR offsets with -Z forward. Mirror X for
                // the right hand and keep the authored index tip on the interaction rail.
                var world = fingertip + cameraRight * (isLeft ? offset.x : -offset.x)
                    + dorsalUp * offset.y - forward * offset.z;
                var pose = new Pose(origin != null ? origin.InverseTransformPoint(world) : world, localRotation);
                points[id.ToIndex()] = XRHandProviderUtility.CreateJoint(
                    isLeft ? Handedness.Left : Handedness.Right,
                    XRHandJointTrackingState.Pose | XRHandJointTrackingState.Radius, id, pose, sample.w);
                if (id == XRHandJointID.Wrist)
                {
                    if (isLeft) leftRootPose = pose;
                    else rootPose = pose;
                }
            }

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
