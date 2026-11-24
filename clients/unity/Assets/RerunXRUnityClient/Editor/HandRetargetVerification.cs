#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using RerunXR.Presentation;
using Unity.Collections;
using UnityEngine;
using UnityEngine.XR.Hands;
using UnityEngine.XR.Hands.ProviderImplementation;

namespace RerunXR.Spikes.Editor
{
    public static class HandRetargetVerification
    {
        const string Id = "RerunXR Retarget Verification";
        static readonly XRHandJoint[] joints = new XRHandJoint[XRHandJointID.EndMarker.ToIndex()];
        static Pose rootPose;
        static Handedness trackingSide;

        public sealed class Provider : XRHandSubsystemProvider
        {
            public override void Start() { }
            public override void Stop() { }
            public override void Destroy() { }
            public override void GetHandLayout(NativeArray<bool> layout)
            {
                for (int i = 0; i < layout.Length; i++) layout[i] = true;
            }
            public override XRHandSubsystem.UpdateSuccessFlags TryUpdateHands(
                XRHandSubsystem.UpdateType type, ref Pose leftRoot, NativeArray<XRHandJoint> left,
                ref Pose rightRoot, NativeArray<XRHandJoint> right)
            {
                if (trackingSide == Handedness.Left)
                {
                    leftRoot = rootPose;
                    for (int i = 0; i < joints.Length; i++) left[i] = joints[i];
                    return XRHandSubsystem.UpdateSuccessFlags.LeftHandRootPose |
                           XRHandSubsystem.UpdateSuccessFlags.LeftHandJoints;
                }
                rightRoot = rootPose;
                for (int i = 0; i < joints.Length; i++) right[i] = joints[i];
                return XRHandSubsystem.UpdateSuccessFlags.RightHandRootPose |
                       XRHandSubsystem.UpdateSuccessFlags.RightHandJoints;
            }
        }

        public static Vector3[] ReadRestPose(Handedness side)
        {
            var asset = Resources.Load<TextAsset>("XRHands/AnatomicalHand");
            if (asset == null) throw new InvalidOperationException("The anatomical hand asset is missing.");
            using var reader = new BinaryReader(new MemoryStream(asset.bytes));
            if (reader.ReadUInt32() != 0x31304852)
                throw new InvalidOperationException("Unexpected anatomical hand asset format.");
            reader.ReadInt32(); reader.ReadInt32();
            if (reader.ReadInt32() != 16) throw new InvalidOperationException("Unexpected anatomical bone count.");
            var boneJoints = new[]
            {
                XRHandJointID.Wrist,
                XRHandJointID.IndexProximal, XRHandJointID.IndexIntermediate, XRHandJointID.IndexDistal,
                XRHandJointID.MiddleProximal, XRHandJointID.MiddleIntermediate, XRHandJointID.MiddleDistal,
                XRHandJointID.LittleProximal, XRHandJointID.LittleIntermediate, XRHandJointID.LittleDistal,
                XRHandJointID.RingProximal, XRHandJointID.RingIntermediate, XRHandJointID.RingDistal,
                XRHandJointID.ThumbMetacarpal, XRHandJointID.ThumbProximal, XRHandJointID.ThumbDistal
            };
            var rest = new Vector3[joints.Length];
            Vector3 ReadPosition() => new Vector3(reader.ReadSingle() * (side == Handedness.Left ? -1 : 1),
                reader.ReadSingle(), reader.ReadSingle());
            foreach (var joint in boneJoints)
            {
                var start = ReadPosition();
                var end = ReadPosition();
                rest[joint.ToIndex()] = start;
                if (joint != XRHandJointID.Wrist) rest[(joint + 1).ToIndex()] = end;
            }
            var wrist = rest[XRHandJointID.Wrist.ToIndex()];
            rest[XRHandJointID.Palm.ToIndex()] = (rest[XRHandJointID.IndexProximal.ToIndex()] +
                rest[XRHandJointID.LittleProximal.ToIndex()] + wrist) / 3;
            foreach (var finger in new[] { XRHandFingerID.Index, XRHandFingerID.Middle, XRHandFingerID.Ring, XRHandFingerID.Little })
            {
                var metacarpal = finger.GetFrontJointID();
                rest[metacarpal.ToIndex()] = Vector3.Lerp(wrist, rest[(metacarpal + 1).ToIndex()], .35f);
            }
            return rest;
        }

        public static void Run()
        {
            var systems = new List<XRHandSubsystem>();
            SubsystemManager.GetSubsystems(systems);
            if (systems.Any(system => system.running)) throw new InvalidOperationException("A hand provider is already running.");
            var descriptors = new List<XRHandSubsystemDescriptor>();
            SubsystemManager.GetSubsystemDescriptors(descriptors);
            var descriptor = descriptors.Find(item => item.id == Id);
            if (descriptor == null)
            {
                XRHandSubsystemDescriptor.Register(new XRHandSubsystemDescriptor.Cinfo { id = Id, providerType = typeof(Provider) });
                SubsystemManager.GetSubsystemDescriptors(descriptors);
                descriptor = descriptors.Find(item => item.id == Id);
            }
            var subsystem = descriptor.Create();
            var root = new GameObject("Hand retarget test", typeof(Camera));
            var renderer = root.AddComponent<TrackedHandPresentation>();
            var first = new Mesh();
            var second = new Mesh();
            try
            {
                renderer.Bind(root.GetComponent<Camera>());
                subsystem.Start();
                foreach (var side in new[] { Handedness.Left, Handedness.Right })
                {
                    trackingSide = side;
                    var rig = renderer.SetVerificationPose(side, true);
                    var skin = rig.GetComponentInChildren<SkinnedMeshRenderer>();
                    skin.BakeMesh(first);
                    var bindVertices = first.vertices.Select(skin.transform.TransformPoint).ToArray();
                    var rest = ReadRestPose(side);
                    var bindRotations = Enumerable.Repeat(Quaternion.identity, joints.Length).ToArray();
                    void PoseHands(Quaternion rotation)
                    {
                        var wrist = rest[XRHandJointID.Wrist.ToIndex()];
                        for (int id = (int)XRHandJointID.Wrist; id < (int)XRHandJointID.EndMarker; id++)
                        {
                            var joint = (XRHandJointID)id;
                            var position = wrist + rotation * (rest[joint.ToIndex()] - wrist);
                            var pose = new Pose(position, rotation * bindRotations[joint.ToIndex()]);
                            joints[joint.ToIndex()] = XRHandProviderUtility.CreateJoint(side,
                                XRHandJointTrackingState.Pose, joint, pose, .008f);
                            if (joint == XRHandJointID.Wrist) rootPose = pose;
                        }
                        subsystem.TryUpdateHands(XRHandSubsystem.UpdateType.Dynamic);
                        renderer.RefreshTrackingVisibility();
                    }
                    PoseHands(Quaternion.identity);
                    skin.BakeMesh(first);
                    var firstVertices = first.vertices.Select(skin.transform.TransformPoint).ToArray();
                    float bindError = 0;
                    for (int i = 0; i < firstVertices.Length; i++)
                        bindError = Mathf.Max(bindError, Vector3.Distance(firstVertices[i], bindVertices[i]));
                    Debug.Log("HAND_RETARGET_BIND_MAX_ERROR " + side + " " + bindError);
                    if (bindError > .002f)
                        throw new InvalidOperationException(side + " tracked rest pose does not preserve the bind mesh: " + bindError);
                    var turn = Quaternion.Euler(23, 47, -18);
                    PoseHands(turn);
                    skin.BakeMesh(second);
                    var secondVertices = second.vertices.Select(skin.transform.TransformPoint).ToArray();
                    var pivot = rest[XRHandJointID.Wrist.ToIndex()];
                    float max = 0;
                    for (int i = 0; i < firstVertices.Length; i++)
                        max = Mathf.Max(max, Vector3.Distance(secondVertices[i], pivot + turn * (firstVertices[i] - pivot)));
                    Debug.Log("HAND_RETARGET_RIGID_ROTATION_MAX_ERROR " + side + " " + max);
                    if (max > .002f) throw new InvalidOperationException(side + " hand deformation changed under rigid tracked rotation: " + max);
                }
                Debug.Log("RERUN_XR_HAND_RETARGET_PASS anatomical bind pose and tracked joint rigid rotation");
            }
            finally
            {
                subsystem.Stop();
                subsystem.Destroy();
                UnityEngine.Object.DestroyImmediate(root);
                UnityEngine.Object.DestroyImmediate(first);
                UnityEngine.Object.DestroyImmediate(second);
            }
        }
    }
}
#endif
