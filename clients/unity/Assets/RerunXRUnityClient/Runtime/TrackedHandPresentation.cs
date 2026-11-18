using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Hands;
namespace RerunXR.Presentation
{
    public sealed class TrackedHandPresentation : MonoBehaviour
    {
        const int JointCount = (int)XRHandJointID.EndMarker - (int)XRHandJointID.Wrist;
        readonly List<XRHandSubsystem> systems = new List<XRHandSubsystem>();
        readonly Matrix4x4[] joints = new Matrix4x4[2 * (JointCount + 1)];
        readonly Matrix4x4[] bones = new Matrix4x4[2 * (JointCount - 2)];
        WorkspacePresenter presenter;
        WorkspacePassthrough background;
        Mesh sphere, capsule;
        Material passthroughMask, gradientHand;

        Mesh Primitive(PrimitiveType type)
        {
            var primitive = GameObject.CreatePrimitive(type);
            var mesh = primitive.GetComponent<MeshFilter>().sharedMesh;
            primitive.SetActive(false);
            Destroy(primitive);
            return mesh;
        }

        void Start()
        {
            presenter = GetComponent<WorkspacePresenter>();
            background = GetComponent<WorkspacePassthrough>();
            passthroughMask = new Material(Resources.Load<Shader>("XRHands/HandOcclusion")) { enableInstancing = true };
            gradientHand = new Material(Resources.Load<Shader>("XRHands/TrackedHand")) { enableInstancing = true };
            sphere = Primitive(PrimitiveType.Sphere);
            capsule = Primitive(PrimitiveType.Capsule);
        }

        void LateUpdate()
        {
            var camera = presenter != null && presenter.view != null ? presenter.view : Camera.main;
            if (camera == null) return;
            var material = background != null && background.GradientOpacity >= .5f ? gradientHand : passthroughMask;
            if (material == null) return;
            SubsystemManager.GetSubsystems(systems);
            var system = systems.Find(subsystem => subsystem.running);
            if (system == null) return;

            var origin = camera.transform.parent;
            Vector3 WorldPosition(Vector3 position) => origin != null ? origin.TransformPoint(position) : position;
            int jointCount = 0, boneCount = 0;
            for (int side = 0; side < 2; side++)
            {
                var hand = side == 0 ? system.leftHand : system.rightHand;
                if (!hand.isTracked) continue;
                if (hand.GetJoint(XRHandJointID.Palm).TryGetPose(out var palm))
                {
                    float width = .075f, length = .09f;
                    if (hand.GetJoint(XRHandJointID.IndexProximal).TryGetPose(out var index) &&
                        hand.GetJoint(XRHandJointID.LittleProximal).TryGetPose(out var little))
                        width = Mathf.Clamp(Vector3.Distance(index.position, little.position), .055f, .11f);
                    if (hand.GetJoint(XRHandJointID.Wrist).TryGetPose(out var wrist) &&
                        hand.GetJoint(XRHandJointID.MiddleProximal).TryGetPose(out var middle))
                        length = Mathf.Clamp(Vector3.Distance(wrist.position, middle.position), .065f, .13f);
                    var rotation = origin != null ? origin.rotation * palm.rotation : palm.rotation;
                    joints[jointCount++] = Matrix4x4.TRS(WorldPosition(palm.position), rotation,
                        new Vector3(width * .9f, .018f, length * .9f));
                }

                for (var id = XRHandJointID.Wrist; id < XRHandJointID.EndMarker; id++)
                {
                    var joint = hand.GetJoint(id);
                    if (!joint.TryGetPose(out var pose)) continue;
                    var position = WorldPosition(pose.position);
                    float radius = joint.TryGetRadius(out var measured) ? Mathf.Clamp(measured, .004f, .018f) : .007f;
                    float width = radius * 1.5f;
                    joints[jointCount++] = Matrix4x4.TRS(position, Quaternion.identity, Vector3.one * width);
                    if (id <= XRHandJointID.Palm) continue;
                    var parent = id switch
                    {
                        XRHandJointID.ThumbMetacarpal or XRHandJointID.IndexMetacarpal or XRHandJointID.MiddleMetacarpal or
                            XRHandJointID.RingMetacarpal or XRHandJointID.LittleMetacarpal => XRHandJointID.Wrist,
                        _ => id - 1
                    };
                    if (!hand.GetJoint(parent).TryGetPose(out var before)) continue;
                    var from = WorldPosition(before.position);
                    var delta = position - from;
                    bones[boneCount++] = Matrix4x4.TRS((from + position) * .5f,
                        Quaternion.FromToRotation(Vector3.up, delta),
                        new Vector3(width, (delta.magnitude + radius) * .5f, width));
                }
            }

            if (jointCount > 0)
                Graphics.DrawMeshInstanced(sphere, 0, material, joints, jointCount, null, ShadowCastingMode.Off, false, 0, camera);
            if (boneCount > 0)
                Graphics.DrawMeshInstanced(capsule, 0, material, bones, boneCount, null, ShadowCastingMode.Off, false, 0, camera);
        }

        void OnDestroy()
        {
            if (passthroughMask != null) Destroy(passthroughMask);
            if (gradientHand != null) Destroy(gradientHand);
        }
    }
}
