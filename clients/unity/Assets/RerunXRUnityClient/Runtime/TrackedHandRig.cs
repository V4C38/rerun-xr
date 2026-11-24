using System;
using System.IO;
using UnityEngine;
using UnityEngine.XR.Hands;

namespace RerunXR.Presentation
{
    // The anatomical mesh and position-driven retarget follow the video branch.
    // The source is a CC0 Innerscene hand based on the MakeHuman base mesh.
    internal sealed class TrackedHandRig
    {
        static readonly XRHandJointID[] BoneJoints =
        {
            XRHandJointID.Wrist,
            XRHandJointID.IndexProximal, XRHandJointID.IndexIntermediate, XRHandJointID.IndexDistal,
            XRHandJointID.MiddleProximal, XRHandJointID.MiddleIntermediate, XRHandJointID.MiddleDistal,
            XRHandJointID.LittleProximal, XRHandJointID.LittleIntermediate, XRHandJointID.LittleDistal,
            XRHandJointID.RingProximal, XRHandJointID.RingIntermediate, XRHandJointID.RingDistal,
            XRHandJointID.ThumbMetacarpal, XRHandJointID.ThumbProximal, XRHandJointID.ThumbDistal
        };

        static readonly int WristPosition = Shader.PropertyToID("_TrackedWristPosition");
        static readonly int WristForward = Shader.PropertyToID("_TrackedWristForward");
        readonly MaterialPropertyBlock properties = new();
        readonly Transform[] bones = new Transform[BoneJoints.Length];
        readonly Vector3[] starts = new Vector3[BoneJoints.Length];
        readonly Vector3[] ends = new Vector3[BoneJoints.Length];
        readonly float[] sourceLengths = new float[BoneJoints.Length];
        readonly bool leftHand;
        readonly float sourceSpan;

        internal Transform Root { get; }
        internal SkinnedMeshRenderer Mesh { get; }

        internal TrackedHandRig(byte[] bytes, Transform origin, bool left)
        {
            leftHand = left;
            Root = new GameObject(left ? "Left tracked hand" : "Right tracked hand").transform;
            Root.SetParent(origin, false);
            var surface = new GameObject("Anatomical hand skin");
            surface.transform.SetParent(Root, false);
            Mesh = surface.AddComponent<SkinnedMeshRenderer>();

            using var reader = new BinaryReader(new MemoryStream(bytes));
            if (reader.ReadUInt32() != 0x31304852)
                throw new InvalidDataException("Unknown anatomical hand mesh format.");
            int vertexCount = reader.ReadInt32();
            int indexCount = reader.ReadInt32();
            if (reader.ReadInt32() != BoneJoints.Length)
                throw new InvalidDataException("Anatomical hand bone count does not match the XR rig.");

            Vector3 ReadMirrored() => new Vector3(reader.ReadSingle() * (left ? -1 : 1),
                reader.ReadSingle(), reader.ReadSingle());

            for (int bone = 0; bone < BoneJoints.Length; bone++)
            {
                starts[bone] = ReadMirrored();
                ends[bone] = ReadMirrored();
            }
            sourceSpan = Vector3.Distance(starts[1], starts[7]);
            var sourceDorsal = Dorsal(starts[0], starts[1], starts[7], left);
            var bindPoses = new Matrix4x4[BoneJoints.Length];
            for (int bone = 0; bone < BoneJoints.Length; bone++)
            {
                var direction = ends[bone] - starts[bone];
                sourceLengths[bone] = direction.magnitude;
                var rotation = BoneRotation(direction, sourceDorsal);
                bindPoses[bone] = Matrix4x4.TRS(starts[bone], rotation, Vector3.one).inverse;
                bones[bone] = new GameObject(BoneJoints[bone].ToString()).transform;
                bones[bone].SetParent(Root, false);
                bones[bone].SetLocalPositionAndRotation(starts[bone], rotation);
            }

            var vertices = new Vector3[vertexCount];
            var normals = new Vector3[vertexCount];
            var weights = new BoneWeight[vertexCount];
            for (int vertex = 0; vertex < vertexCount; vertex++)
            {
                vertices[vertex] = ReadMirrored();
                normals[vertex] = ReadMirrored();
                weights[vertex] = new BoneWeight
                {
                    boneIndex0 = reader.ReadByte(), boneIndex1 = reader.ReadByte(),
                    boneIndex2 = reader.ReadByte(), boneIndex3 = reader.ReadByte(),
                    weight0 = reader.ReadSingle(), weight1 = reader.ReadSingle(),
                    weight2 = reader.ReadSingle(), weight3 = reader.ReadSingle()
                };
            }
            var indices = new int[indexCount];
            for (int index = 0; index < indexCount; index += 3)
            {
                indices[index] = reader.ReadUInt16();
                indices[index + (left ? 1 : 2)] = reader.ReadUInt16();
                indices[index + (left ? 2 : 1)] = reader.ReadUInt16();
            }

            var geometry = new UnityEngine.Mesh { name = "CC0 anatomical tracked hand" };
            geometry.vertices = vertices;
            geometry.normals = normals;
            geometry.triangles = indices;
            geometry.boneWeights = weights;
            geometry.bindposes = bindPoses;
            geometry.RecalculateBounds();
            Mesh.sharedMesh = geometry;
            Mesh.bones = bones;
            Mesh.rootBone = Root;
            Mesh.localBounds = new Bounds(Vector3.zero, Vector3.one * 10);
        }

        static Vector3 Dorsal(Vector3 wrist, Vector3 index, Vector3 little, bool left)
        {
            return Vector3.Cross((index + little) * .5f - wrist, little - index).normalized * (left ? -1 : 1);
        }

        static Quaternion BoneRotation(Vector3 direction, Vector3 dorsal)
        {
            var up = Vector3.ProjectOnPlane(dorsal, direction);
            if (up.sqrMagnitude < .0001f) up = Vector3.Cross(direction, Vector3.right);
            if (up.sqrMagnitude < .00000001f) up = Vector3.Cross(direction, Vector3.up);
            return Quaternion.LookRotation(direction, up);
        }

        internal bool Apply(XRHand hand)
        {
            if (!hand.isTracked) return false;
            for (int bone = 0; bone < BoneJoints.Length; bone++)
            {
                var joint = BoneJoints[bone];
                if (!hand.GetJoint(joint).TryGetPose(out var pose)) return false;
                starts[bone] = pose.position;
                if (bone == 0) continue;
                if (!hand.GetJoint(joint + 1).TryGetPose(out var child)) return false;
                ends[bone] = child.position;
            }
            ends[0] = (starts[1] + starts[7]) * .5f;
            var dorsal = Dorsal(starts[0], starts[1], starts[7], leftHand);
            if (dorsal == Vector3.zero) return false;
            float crossScale = Mathf.Clamp(Vector3.Distance(starts[1], starts[7]) / sourceSpan, .5f, 1.5f);
            for (int bone = 0; bone < BoneJoints.Length; bone++)
            {
                var direction = ends[bone] - starts[bone];
                if (direction.sqrMagnitude < .000001f) return false;
            }
            for (int bone = 0; bone < BoneJoints.Length; bone++)
            {
                var direction = ends[bone] - starts[bone];
                bones[bone].SetLocalPositionAndRotation(starts[bone], BoneRotation(direction, dorsal));
                bones[bone].localScale = new Vector3(crossScale, crossScale, direction.magnitude / sourceLengths[bone]);
            }
            RefreshWristFade();
            return true;
        }

        internal void RefreshWristFade()
        {
            var wrist = bones[0].position;
            var forward = ((bones[1].position + bones[7].position) * .5f - wrist).normalized;
            properties.SetVector(WristPosition, wrist);
            properties.SetVector(WristForward, forward);
            Mesh.SetPropertyBlock(properties);
        }
    }
}
