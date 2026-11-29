using System;
using System.IO;
using UnityEngine;
using UnityEngine.XR.Hands;

namespace RerunXR.Presentation
{
    // Rendering-only anatomical retarget. Raw XR joints remain owned by the input system.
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

        // Logical chains keep adjacent skin influences coherent without changing the asset's flat renderer rig.
        static readonly int[] Parents = { -1, 0, 1, 2, 0, 4, 5, 0, 7, 8, 0, 10, 11, 0, 13, 14 };
        static readonly int TrackingOpacity = Shader.PropertyToID("_TrackedHandOpacity");
        static readonly int WristPosition = Shader.PropertyToID("_TrackedWristPosition");
        static readonly int WristForward = Shader.PropertyToID("_TrackedWristForward");
        readonly MaterialPropertyBlock properties = new();
        readonly Transform[] bones = new Transform[BoneJoints.Length];
        readonly Vector3[] starts = new Vector3[BoneJoints.Length];
        readonly Vector3[] ends = new Vector3[BoneJoints.Length];
        readonly float[] sourceLengths = new float[BoneJoints.Length];
        readonly Quaternion[] restRotations = new Quaternion[BoneJoints.Length];
        readonly Quaternion[] measuredRotations = new Quaternion[BoneJoints.Length];
        readonly Quaternion[] rotationOffsets = new Quaternion[BoneJoints.Length];
        readonly Quaternion[] solvedRotations = new Quaternion[BoneJoints.Length];
        readonly Quaternion[] candidateLocalRotations = new Quaternion[BoneJoints.Length];
        readonly Quaternion[] filteredLocalRotations = new Quaternion[BoneJoints.Length];
        readonly Vector3[] solvedPositions = new Vector3[BoneJoints.Length];
        readonly Vector3[] calibratedRoots = new Vector3[BoneJoints.Length];
        readonly float[] lengths = new float[BoneJoints.Length];
        readonly float[,] lengthSamples = new float[3, BoneJoints.Length];
        readonly Vector3[,] rootSamples = new Vector3[3, BoneJoints.Length];
        readonly float[] widthSamples = new float[3];
        readonly bool leftHand;
        Quaternion restPalm, filteredPalm;
        Vector3 filteredWrist;
        float widthScale = 1;
        int calibrationSamples;
        bool calibrated, hasPose;
        double lastValid = double.NegativeInfinity, lastFilter;
        internal float Opacity { get; private set; } = 1;
        internal bool Calibrated => calibrated;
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
            restPalm = BoneRotation(ends[0] - starts[0], sourceDorsal);
            var bindPoses = new Matrix4x4[BoneJoints.Length];
            for (int bone = 0; bone < BoneJoints.Length; bone++)
            {
                var direction = ends[bone] - starts[bone];
                sourceLengths[bone] = direction.magnitude;
                var rotation = BoneRotation(direction, sourceDorsal);
                restRotations[bone] = rotation;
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
            ExtendWrist(vertices, normals, weights);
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
            RefreshWristFade();
        }

        // The source skin is capped just forward of the wrist. Stretch only its
        // heel into a short cuff; finger and upper-palm vertices remain unchanged.
        void ExtendWrist(Vector3[] vertices, Vector3[] normals, BoneWeight[] weights)
        {
            var wrist = starts[0];
            var forward = ((starts[1] + starts[7]) * .5f - wrist).normalized;
            float nearest = float.PositiveInfinity;
            foreach (var vertex in vertices)
                nearest = Mathf.Min(nearest, Vector3.Dot(vertex - wrist, forward));
            const float palmStart = .035f, cuffLength = .06f;
            if (nearest >= palmStart) return;
            float span = palmStart - nearest, extension = cuffLength + nearest;
            for (int i = 0; i < vertices.Length; i++)
            {
                float distance = Vector3.Dot(vertices[i] - wrist, forward);
                if (distance >= palmStart) continue;
                float t = Mathf.Clamp01((distance - nearest) / span);
                float blend = 1 - t * t * (3 - 2 * t);
                vertices[i] -= forward * (extension * blend);
                // Inverse-transpose of this longitudinal stretch preserves smooth
                // imported normals, including split vertices at UV seams.
                float stretch = 1 + extension * 6 * t * (1 - t) / span;
                float axial = Vector3.Dot(normals[i], forward);
                normals[i] = (normals[i] + forward * (axial / stretch - axial)).normalized;
                // Keep the added forearm attached to the tracked wrist rather than
                // allowing proximal finger articulation to pull its base around.
                if (Vector3.Dot(vertices[i] - wrist, forward) < 0)
                    weights[i] = new BoneWeight { boneIndex0 = 0, weight0 = 1 };
            }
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

        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);
        static bool ValidRotation(Quaternion value)
        {
            if (!Finite(value.x) || !Finite(value.y) || !Finite(value.z) || !Finite(value.w)) return false;
            float square = value.x * value.x + value.y * value.y + value.z * value.z + value.w * value.w;
            return square > .25f && square < 4;
        }
        static float Median(float a, float b, float c) => Mathf.Max(Mathf.Min(a, b), Mathf.Min(Mathf.Max(a, b), c));
        static Vector3 Median(Vector3 a, Vector3 b, Vector3 c) => new Vector3(Median(a.x,b.x,c.x),Median(a.y,b.y,c.y),Median(a.z,b.z,c.z));

        internal void ResetTracking()
        {
            calibrated = hasPose = false; calibrationSamples = 0; lastValid = double.NegativeInfinity;
            Opacity = 0; RefreshWristFade();
        }

        bool Hold(double now)
        {
            if (!calibrated && calibrationSamples >= 3) calibrationSamples = 0;
            double age = now - lastValid;
            Opacity = hasPose ? Mathf.Clamp01(1 - (float)((age - .1) / .1)) : 0;
            if (Opacity <= 0) hasPose = false;
            RefreshWristFade();
            return Opacity > 0;
        }

        // A sample is committed only after its complete geometry and all rotations have passed validation.
        // Repeated renders of one provider sample do not advance smoothing or keep stale data alive.
        internal bool Apply(XRHand hand, double now, bool fresh)
        {
            if (double.IsNaN(now) || double.IsInfinity(now)) return false;
            if (!hand.isTracked || !hand.GetJoint(XRHandJointID.Wrist).TryGetPose(out var wrist) ||
                !Finite(wrist.position) || !ValidRotation(wrist.rotation))
            { ResetTracking(); return false; }
            if (!fresh) return Hold(now);
            for (int bone = 0; bone < BoneJoints.Length; bone++)
            {
                var joint = BoneJoints[bone];
                if (!hand.GetJoint(joint).TryGetPose(out var pose) || !Finite(pose.position) || !ValidRotation(pose.rotation)) return Hold(now);
                starts[bone] = pose.position; measuredRotations[bone] = pose.rotation.normalized;
                if ((starts[bone] - wrist.position).sqrMagnitude > .35f * .35f) return Hold(now);
                if (bone == 0) continue;
                if (!hand.GetJoint(joint + 1).TryGetPose(out var child) || !Finite(child.position) || !ValidRotation(child.rotation)) return Hold(now);
                ends[bone] = child.position;
            }
            ends[0] = (starts[1] + starts[7]) * .5f;
            float width = Vector3.Distance(starts[1], starts[7]);
            var dorsal = Dorsal(starts[0], starts[1], starts[7], leftHand);
            if (!Finite(dorsal) || dorsal.sqrMagnitude < .9f || width < .025f || width > .14f) return Hold(now);
            var palm = Quaternion.LookRotation(ends[0] - starts[0], dorsal);
            for (int bone = 0; bone < BoneJoints.Length; bone++)
            {
                float length = (ends[bone] - starts[bone]).magnitude;
                if (!Finite(length) || length < (bone == 0 ? .025f : .004f) || length > (bone == 0 ? .2f : .08f)) return Hold(now);
                if (calibrated && (length < lengths[bone] * .65f || length > lengths[bone] * 1.35f)) return Hold(now);
            }
            for (int first = 1; first < BoneJoints.Length; first += 3)
            {
                float fingerLength = 0;
                for (int bone = first; bone < first + 3; bone++) fingerLength += (ends[bone] - starts[bone]).magnitude;
                if (fingerLength < .025f || fingerLength > .16f || fingerLength / width > 2.5f) return Hold(now);
            }
            if (!calibrated)
            {
                int sample = calibrationSamples;
                widthSamples[sample] = width;
                for (int bone = 0; bone < BoneJoints.Length; bone++)
                {
                    lengthSamples[sample,bone] = (ends[bone] - starts[bone]).magnitude;
                    rootSamples[sample,bone] = Quaternion.Inverse(palm) * (starts[bone] - starts[0]);
                }
                if (++calibrationSamples < 3) return false;
                widthScale = Median(widthSamples[0],widthSamples[1],widthSamples[2]) / sourceSpan;
                for (int bone = 0; bone < BoneJoints.Length; bone++)
                {
                    lengths[bone] = Median(lengthSamples[0,bone],lengthSamples[1,bone],lengthSamples[2,bone]);
                    calibratedRoots[bone] = Median(rootSamples[0,bone],rootSamples[1,bone],rootSamples[2,bone]);
                }
            }
            solvedRotations[0] = palm; solvedPositions[0] = wrist.position;
            for (int bone = 1; bone < BoneJoints.Length; bone++)
            {
                int parent = Parents[bone];
                // Swing the parent's calibrated bind frame onto the measured segment. No palm-normal projection,
                // global-axis fallback, or discontinuity when a curled finger points into the palm exists here.
                var reference = solvedRotations[parent] * Quaternion.Inverse(restRotations[parent]) * restRotations[bone];
                var direction = (ends[bone] - starts[bone]).normalized;
                if (Vector3.Angle(reference * Vector3.forward, direction) > 165) return Hold(now);
                var transported = Quaternion.FromToRotation(reference * Vector3.forward, direction) * reference;
                if (!calibrated) rotationOffsets[bone] = Quaternion.Inverse(measuredRotations[bone]) * transported;
                var tracked = measuredRotations[bone] * rotationOffsets[bone];
                // Tracked rotations contribute calibrated twist only when they agree with the measured chain.
                // An unavailable/inconsistent twist uses the continuous parent frame, never an invented input pose.
                float correction = Vector3.Angle(tracked * Vector3.forward, direction);
                var aligned = correction < 120 ? Quaternion.FromToRotation(tracked * Vector3.forward, direction) * tracked : transported;
                float twist = Quaternion.Angle(transported, aligned);
                float trust = (1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(30, 65, correction))) *
                    (1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(35, 75, twist)));
                solvedRotations[bone] = Quaternion.Slerp(transported, aligned, trust);
                solvedPositions[bone] = parent == 0 ? wrist.position + palm * calibratedRoots[bone] :
                    solvedPositions[parent] + solvedRotations[parent] * Vector3.forward * lengths[parent];
                if (!Finite(solvedPositions[bone]) || !ValidRotation(solvedRotations[bone])) return Hold(now);
            }
            for (int bone = 1; bone < BoneJoints.Length; bone++)
                candidateLocalRotations[bone] = Quaternion.Inverse(solvedRotations[Parents[bone]]) * solvedRotations[bone];
            calibrated = true;
            float alpha = hasPose ? 1 - Mathf.Exp(-(float)Math.Max(0, now - lastFilter) / .018f) : 1;
            filteredWrist = hasPose ? Vector3.Lerp(filteredWrist, wrist.position, alpha) : wrist.position;
            filteredPalm = hasPose ? Quaternion.Slerp(filteredPalm, palm, alpha) : palm;
            solvedPositions[0] = filteredWrist; solvedRotations[0] = filteredPalm;
            for (int bone = 1; bone < BoneJoints.Length; bone++)
            {
                // Filter relative articulation, so whole-hand movement never distorts finger proportions.
                var targetLocal = candidateLocalRotations[bone];
                filteredLocalRotations[bone] = hasPose ? Quaternion.Slerp(filteredLocalRotations[bone], targetLocal, alpha) : targetLocal;
            }
            for (int bone = 1; bone < BoneJoints.Length; bone++)
            {
                int parent = Parents[bone];
                solvedRotations[bone] = solvedRotations[parent] * filteredLocalRotations[bone];
                solvedPositions[bone] = parent == 0 ? filteredWrist + filteredPalm * calibratedRoots[bone] :
                    solvedPositions[parent] + solvedRotations[parent] * Vector3.forward * lengths[parent];
            }
            for (int bone = 0; bone < BoneJoints.Length; bone++)
            {
                bones[bone].SetLocalPositionAndRotation(solvedPositions[bone], solvedRotations[bone]);
                bones[bone].localScale = new Vector3(widthScale, widthScale, lengths[bone] / sourceLengths[bone]);
            }
            hasPose = true; lastValid = lastFilter = now; Opacity = 1; RefreshWristFade(); return true;
        }

        internal void RefreshWristFade()
        {
            var wrist = bones[0].position;
            var forward = ((bones[1].position + bones[7].position) * .5f - wrist).normalized;
            properties.SetFloat(TrackingOpacity, Opacity);
            properties.SetVector(WristPosition, wrist);
            properties.SetVector(WristForward, forward);
            Mesh.SetPropertyBlock(properties);
        }
    }
}
