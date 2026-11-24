using System;
using System.Linq;
using UnityEngine;
using UnityEngine.XR.Hands;

namespace RerunXR.Presentation
{
    // Retarget the imported left-hand skin in tracking space. X reflection
    // mirrors both the skin and the orientation basis for the right hand.
    internal sealed class TrackedHandRig
    {
        static readonly int WristPosition = Shader.PropertyToID("_TrackedWristPosition");
        static readonly int WristForward = Shader.PropertyToID("_TrackedWristForward");
        readonly MaterialPropertyBlock properties = new();
        static readonly string[] fingers = { "thumb", "index", "middle", "ring", "pinky" };
        static readonly string[] segments = { "_meta", "_a", "_b", "_c", "_end" };
        readonly Transform[] bones = new Transform[27];
        readonly Quaternion[] offsets = new Quaternion[27];
        readonly Pose[] poses = new Pose[27];
        readonly Transform elbow, wrist;
        readonly Vector3 elbowPosition;
        readonly Quaternion elbowRotation;
        readonly bool mirrored;

        internal Transform Root { get; }
        internal SkinnedMeshRenderer Mesh { get; }

        internal TrackedHandRig(GameObject model, Transform origin, bool mirrored)
        {
            this.mirrored = mirrored;
            Root = new GameObject(mirrored ? "Right tracked hand" : "Left tracked hand").transform;
            Root.SetParent(origin, false);
            var instance = UnityEngine.Object.Instantiate(model, Root, false);
            Mesh = instance.GetComponentInChildren<SkinnedMeshRenderer>();
            var nodes = instance.GetComponentsInChildren<Transform>().GroupBy(node => node.name).ToDictionary(group => group.Key, group => group.First());
            elbow = nodes["Elbow"];
            wrist = bones[(int)XRHandJointID.Wrist] = nodes["Wrist"];
            for (int finger = 0; finger < fingers.Length; finger++)
            {
                int joint = (int)((XRHandFingerID)finger).GetFrontJointID();
                foreach (string segment in segments)
                {
                    if (finger == 0 && segment == "_c") continue;
                    bones[joint++] = nodes[fingers[finger] + segment];
                }
            }

            var forward = bones[(int)XRHandJointID.MiddleProximal].position - wrist.position;
            var across = bones[(int)XRHandJointID.IndexProximal].position - bones[(int)XRHandJointID.LittleProximal].position;
            var up = Vector3.Cross(forward, across).normalized;
            var wristFrame = Quaternion.LookRotation(forward, up);
            // Center and orient the model before applying handedness reflection.
            instance.transform.rotation = Root.rotation * Quaternion.Inverse(wristFrame) * instance.transform.rotation;
            instance.transform.position += Root.position - wrist.position;
            for (int joint = 1; joint < bones.Length; joint++)
            {
                var bone = bones[joint];
                if (bone == null) continue;
                var next = joint + 1 < bones.Length ? bones[joint + 1] : null;
                if (bone.childCount == 0 || next == null || next.parent != bone)
                    next = joint == 1 ? null : bone.parent;
                var direction = next == null ? Root.forward :
                    next == bone.parent ? bone.position - next.position : next.position - bone.position;
                var frame = Quaternion.LookRotation(direction, Root.up);
                offsets[joint] = Quaternion.Inverse(frame) * bone.rotation;
            }
            elbowPosition = Root.InverseTransformPoint(elbow.position);
            elbowRotation = Quaternion.Inverse(wrist.rotation) * elbow.rotation;
            if (mirrored) Root.localScale = new Vector3(-1, 1, 1);
        }

        internal bool Apply(XRHand hand)
        {
            if (!hand.isTracked) return false;
            for (int joint = 1; joint < bones.Length; joint++)
                if (bones[joint] != null && !hand.GetJoint((XRHandJointID)joint).TryGetPose(out poses[joint]))
                    return false;

            var wristPose = poses[(int)XRHandJointID.Wrist];
            var rotation = Root.rotation * Reflect(wristPose.rotation) * offsets[(int)XRHandJointID.Wrist];
            var position = Root.parent != null ? Root.parent.TransformPoint(wristPose.position) : wristPose.position;
            var elbowOffset = wristPose.rotation * (mirrored
                ? Vector3.Scale(elbowPosition, new Vector3(-1, 1, 1))
                : elbowPosition);
            if (Root.parent != null) elbowOffset = Root.parent.TransformVector(elbowOffset);
            elbow.SetPositionAndRotation(position + elbowOffset, rotation * elbowRotation);
            for (int joint = 1; joint < bones.Length; joint++)
            {
                var bone = bones[joint];
                if (bone == null) continue;
                var pose = poses[joint];
                var point = Root.parent != null ? Root.parent.TransformPoint(pose.position) : pose.position;
                bone.SetPositionAndRotation(point, Root.rotation * Reflect(pose.rotation) * offsets[joint]);
            }
            RefreshWristFade();
            return true;
        }

        internal void RefreshWristFade()
        {
            var forward = (bones[(int)XRHandJointID.MiddleProximal].position - wrist.position).normalized;
            properties.SetVector(WristPosition, wrist.position);
            properties.SetVector(WristForward, forward);
            Mesh.SetPropertyBlock(properties);
        }

        Quaternion Reflect(Quaternion rotation) => mirrored
            ? new Quaternion(rotation.x, -rotation.y, -rotation.z, rotation.w)
            : rotation;
    }
}
