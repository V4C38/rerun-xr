using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Hands;

namespace RerunXR.Presentation
{
    public sealed class TrackedHandPresentation : MonoBehaviour
    {
        static readonly XRHandJointID[] Knuckles =
        {
            XRHandJointID.IndexProximal, XRHandJointID.MiddleProximal,
            XRHandJointID.RingProximal, XRHandJointID.LittleProximal
        };

        readonly List<XRHandSubsystem> systems = new();
        Surface[] surfaces;
#if UNITY_EDITOR
        AnatomicalSurface[] anatomicalSurfaces;
#endif
        WorkspacePresenter presenter;
        WorkspacePassthrough background;
        Material passthroughMask, gradientHand;

        void Start()
        {
            surfaces = new[] { new Surface(), new Surface() };
#if UNITY_EDITOR
            const string anatomicalAssetPath = "Assets/RerunXRUnityClient/Editor/AnatomicalHand.bytes";
            var asset = UnityEditor.AssetDatabase.LoadAssetAtPath<TextAsset>(anatomicalAssetPath);
            if (asset != null) anatomicalSurfaces = new[]
            {
                new AnatomicalSurface(asset.bytes, true), new AnatomicalSurface(asset.bytes, false)
            };
#endif
            presenter = GetComponent<WorkspacePresenter>();
            background = GetComponent<WorkspacePassthrough>();
            passthroughMask = new Material(Resources.Load<Shader>("XRHands/HandOcclusion"));
            gradientHand = new Material(Resources.Load<Shader>("XRHands/TrackedHand"));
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
            var matrix = origin != null ? origin.localToWorldMatrix : Matrix4x4.identity;
            Draw(system.leftHand, 0);
            Draw(system.rightHand, 1);

            void Draw(XRHand hand, int side)
            {
                if (!hand.isTracked) return;
                Mesh mesh;
#if UNITY_EDITOR
                if (anatomicalSurfaces != null && anatomicalSurfaces[side].Update(hand))
                    mesh = anatomicalSurfaces[side].Mesh;
                else
#endif
                {
                    var surface = surfaces[side];
                    if (!surface.Update(hand)) return;
                    mesh = surface.Mesh;
                }
                Graphics.DrawMesh(mesh, matrix, material, gameObject.layer, camera, 0, null,
                    ShadowCastingMode.Off, false);
            }
        }

        void OnDestroy()
        {
            if (surfaces != null)
                foreach (var surface in surfaces) Destroy(surface.Mesh);
#if UNITY_EDITOR
            if (anatomicalSurfaces != null)
                foreach (var surface in anatomicalSurfaces) Destroy(surface.Mesh);
#endif
            if (passthroughMask != null) Destroy(passthroughMask);
            if (gradientHand != null) Destroy(gradientHand);
        }

#if UNITY_EDITOR
        // The reel uses the CC0 Innerscene hand sculpted from MakeHuman. Retarget each
        // skinned bone to the tracked positions, including the distal length, so the
        // art mesh preserves its pads and knuckles without shifting the pinch target.
        sealed class AnatomicalSurface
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

            internal readonly Mesh Mesh = new() { name = "CC0 anatomical capture hand" };
            readonly Vector3[] sourcePositions, sourceNormals, deformedPositions, deformedNormals;
            readonly BoneWeight[] weights;
            readonly Matrix4x4[] sourceInverse = new Matrix4x4[BoneJoints.Length];
            readonly Matrix4x4[] transforms = new Matrix4x4[BoneJoints.Length];
            readonly Matrix4x4[] normalTransforms = new Matrix4x4[BoneJoints.Length];
            readonly float[] sourceLengths = new float[BoneJoints.Length];
            readonly Vector3[] starts = new Vector3[BoneJoints.Length], ends = new Vector3[BoneJoints.Length];
            readonly bool leftHand;
            readonly float sourceSpan;

            internal AnatomicalSurface(byte[] bytes, bool left)
            {
                leftHand = left;
                using var reader = new System.IO.BinaryReader(new System.IO.MemoryStream(bytes));
                if (reader.ReadUInt32() != 0x31304852)
                    throw new System.IO.InvalidDataException("Unknown anatomical hand mesh format");
                int vertexCount = reader.ReadInt32();
                int indexCount = reader.ReadInt32();
                if (reader.ReadInt32() != BoneJoints.Length)
                    throw new System.IO.InvalidDataException("Anatomical hand bone count does not match the XR rig");

                for (int bone = 0; bone < BoneJoints.Length; bone++)
                {
                    starts[bone] = ReadMirrored();
                    ends[bone] = ReadMirrored();
                }
                sourceSpan = Vector3.Distance(starts[1], starts[7]);
                var sourceDorsal = Dorsal(starts[0], starts[1], starts[7], leftHand);
                for (int bone = 0; bone < BoneJoints.Length; bone++)
                {
                    var direction = ends[bone] - starts[bone];
                    sourceLengths[bone] = direction.magnitude;
                    sourceInverse[bone] = Matrix4x4.TRS(starts[bone], BoneRotation(direction, sourceDorsal), Vector3.one).inverse;
                }

                sourcePositions = new Vector3[vertexCount];
                sourceNormals = new Vector3[vertexCount];
                deformedPositions = new Vector3[vertexCount];
                deformedNormals = new Vector3[vertexCount];
                weights = new BoneWeight[vertexCount];
                for (int vertex = 0; vertex < vertexCount; vertex++)
                {
                    sourcePositions[vertex] = ReadMirrored();
                    sourceNormals[vertex] = ReadMirrored();
                    weights[vertex] = new BoneWeight
                    {
                        boneIndex0 = reader.ReadByte(), boneIndex1 = reader.ReadByte(),
                        boneIndex2 = reader.ReadByte(), boneIndex3 = reader.ReadByte(),
                        weight0 = reader.ReadSingle(), weight1 = reader.ReadSingle(),
                        weight2 = reader.ReadSingle(), weight3 = reader.ReadSingle()
                    };
                }

                var indices = new int[indexCount];
                for (int index = 0; index < indices.Length; index += 3)
                {
                    indices[index] = reader.ReadUInt16();
                    // The source GLB has a reflected root. Its stored normals
                    // face opposite the source index winding before importing.
                    indices[index + (left ? 1 : 2)] = reader.ReadUInt16();
                    indices[index + (left ? 2 : 1)] = reader.ReadUInt16();
                }
                Mesh.MarkDynamic();
                Mesh.SetVertices(sourcePositions);
                Mesh.SetTriangles(indices, 0);

                Vector3 ReadMirrored() => new Vector3(reader.ReadSingle() * (left ? -1 : 1),
                    reader.ReadSingle(), reader.ReadSingle());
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

            internal bool Update(XRHand hand)
            {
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
                    var scale = new Vector3(crossScale, crossScale, direction.magnitude / sourceLengths[bone]);
                    transforms[bone] = Matrix4x4.TRS(starts[bone], BoneRotation(direction, dorsal), scale) * sourceInverse[bone];
                    normalTransforms[bone] = transforms[bone].inverse.transpose;
                }

                for (int vertex = 0; vertex < sourcePositions.Length; vertex++)
                {
                    var weightsForVertex = weights[vertex];
                    var position = sourcePositions[vertex];
                    var normal = sourceNormals[vertex];
                    deformedPositions[vertex] =
                        transforms[weightsForVertex.boneIndex0].MultiplyPoint3x4(position) * weightsForVertex.weight0 +
                        transforms[weightsForVertex.boneIndex1].MultiplyPoint3x4(position) * weightsForVertex.weight1 +
                        transforms[weightsForVertex.boneIndex2].MultiplyPoint3x4(position) * weightsForVertex.weight2 +
                        transforms[weightsForVertex.boneIndex3].MultiplyPoint3x4(position) * weightsForVertex.weight3;
                    deformedNormals[vertex] = (
                        normalTransforms[weightsForVertex.boneIndex0].MultiplyVector(normal) * weightsForVertex.weight0 +
                        normalTransforms[weightsForVertex.boneIndex1].MultiplyVector(normal) * weightsForVertex.weight1 +
                        normalTransforms[weightsForVertex.boneIndex2].MultiplyVector(normal) * weightsForVertex.weight2 +
                        normalTransforms[weightsForVertex.boneIndex3].MultiplyVector(normal) * weightsForVertex.weight3).normalized;
                }

                Mesh.SetVertices(deformedPositions);
                Mesh.SetNormals(deformedNormals);
                Mesh.RecalculateBounds();
                return true;
            }
        }
#endif

        // The palm is a closed surface with five openings. Each opening shares
        // its boundary vertices with the corresponding articulated finger.
        sealed class Surface
        {
            internal readonly Mesh Mesh = new() { name = "Articulated tracked hand" };
            readonly List<Vector3> positions = new(160);
            readonly List<int> triangles = new(960);
            readonly Vector3[] joints = new Vector3[XRHandJointID.EndMarker.ToIndex()];
            readonly float[] radii = new float[XRHandJointID.EndMarker.ToIndex()];
            readonly int[,,] palm = new int[3, 5, 2];
            readonly int[] socket = new int[4];
            readonly Dictionary<(int, int), int> edgeIndices = new();
            readonly List<(int a, int b, int oppositeA, int oppositeB)> edges = new();
            readonly List<int> smoothTriangles = new();
            List<int>[] neighbors;
            Vector3[] smoothPositions;
            Vector3 across, forward, dorsal;
            bool flip;

            internal Surface() => Mesh.MarkDynamic();

            Vector3 Joint(XRHandJointID joint) => joints[joint.ToIndex()];

            internal bool Update(XRHand hand)
            {
                for (var id = XRHandJointID.Wrist; id < XRHandJointID.EndMarker; id++)
                {
                    if (id is XRHandJointID.Palm or XRHandJointID.ThumbMetacarpal or
                        XRHandJointID.IndexMetacarpal or XRHandJointID.MiddleMetacarpal or
                        XRHandJointID.RingMetacarpal or XRHandJointID.LittleMetacarpal)
                        continue;
                    var joint = hand.GetJoint(id);
                    if (!joint.TryGetPose(out var pose)) return false;
                    joints[id.ToIndex()] = pose.position;
                    radii[id.ToIndex()] = joint.TryGetRadius(out float radius) ? radius : 0;
                }

                var wrist = Joint(XRHandJointID.Wrist);
                var index = Joint(Knuckles[0]);
                var little = Joint(Knuckles[3]);
                var span = Vector3.Distance(index, little);
                across = (little - index).normalized;
                forward = Vector3.ProjectOnPlane((index + little) * .5f - wrist, across).normalized;
                if (span < .025f || forward == Vector3.zero) return false;
                dorsal = Vector3.Cross(forward, across) * (hand.handedness == Handedness.Left ? -1 : 1);
                flip = Vector3.Dot(Vector3.Cross(across, forward), dorsal) < 0;

                positions.Clear();
                triangles.Clear();

                for (int column = 0; column < 5; column++)
                {
                    Vector3 tip = column == 0 ? index - across * (span * .18f) :
                        column == 4 ? little + across * (span * .14f) :
                        (Joint(Knuckles[column - 1]) + Joint(Knuckles[column])) * .5f;
                    var cuff = wrist - forward * .014f + across * ((column - 2) * span * .23f);
                    var middle = Vector3.Lerp(cuff, tip, .48f);
                    for (int face = 0; face < 2; face++)
                    {
                        float sign = face == 0 ? 1f : -1f;
                        float round = column == 0 || column == 4 ? .67f : 1f;
                        palm[0, column, face] = Vertex(cuff + dorsal * (sign * round * span * .17f));
                        palm[1, column, face] = Vertex(middle + dorsal * (sign * round * span * .19f));
                        palm[2, column, face] = Vertex(tip + dorsal * (sign * round * span * .12f));
                    }
                }

                for (int column = 0; column < 4; column++)
                {
                    for (int row = 0; row < 2; row++)
                    {
                        Quad(palm[row, column, 0], palm[row, column + 1, 0],
                            palm[row + 1, column + 1, 0], palm[row + 1, column, 0]);
                        Quad(palm[row, column + 1, 1], palm[row, column, 1],
                            palm[row + 1, column, 1], palm[row + 1, column + 1, 1]);
                    }

                    Quad(palm[0, column + 1, 0], palm[0, column, 0],
                        palm[0, column, 1], palm[0, column + 1, 1]);

                    Digit(Knuckles[column], Knuckles[column] + 3, span * (.175f - .014f * column),
                        palm[2, column, 0], palm[2, column + 1, 0],
                        palm[2, column + 1, 1], palm[2, column, 1], across);
                }

                for (int row = 0; row < 2; row++)
                    Quad(palm[row + 1, 4, 0], palm[row, 4, 0], palm[row, 4, 1], palm[row + 1, 4, 1]);
                Quad(palm[0, 0, 0], palm[1, 0, 0], palm[1, 0, 1], palm[0, 0, 1]);
                Digit(XRHandJointID.ThumbProximal, XRHandJointID.ThumbTip, span * .19f,
                    palm[1, 0, 0], palm[2, 0, 0], palm[2, 0, 1], palm[1, 0, 1], forward);

                bool firstUpdate = smoothPositions == null;
                if (firstUpdate) BuildSubdivision();
                UpdateSubdivision();
                Mesh.SetVertices(smoothPositions);
                if (firstUpdate) Mesh.SetTriangles(smoothTriangles, 0);
                Mesh.RecalculateBounds();
                Mesh.RecalculateNormals();
                return true;
            }

            // One Loop subdivision rounds the digit cross-sections and thumb
            // web. Cache topology, then deform only positions on each update.
            void BuildSubdivision()
            {
                neighbors = new List<int>[positions.Count];
                for (int i = 0; i < neighbors.Length; i++) neighbors[i] = new List<int>();
                for (int i = 0; i < triangles.Count; i += 3)
                {
                    int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
                    int ab = Edge(a, b, c), bc = Edge(b, c, a), ca = Edge(c, a, b);
                    smoothTriangles.Add(a); smoothTriangles.Add(ab); smoothTriangles.Add(ca);
                    smoothTriangles.Add(b); smoothTriangles.Add(bc); smoothTriangles.Add(ab);
                    smoothTriangles.Add(c); smoothTriangles.Add(ca); smoothTriangles.Add(bc);
                    smoothTriangles.Add(ab); smoothTriangles.Add(bc); smoothTriangles.Add(ca);
                }
                smoothPositions = new Vector3[positions.Count + edges.Count];

                int Edge(int a, int b, int opposite)
                {
                    var key = a < b ? (a, b) : (b, a);
                    if (edgeIndices.TryGetValue(key, out int index))
                    {
                        var edge = edges[index];
                        edges[index] = (edge.a, edge.b, edge.oppositeA, opposite);
                    }
                    else
                    {
                        index = edges.Count;
                        edgeIndices.Add(key, index);
                        edges.Add((a, b, opposite, opposite));
                        neighbors[a].Add(b);
                        neighbors[b].Add(a);
                    }
                    return positions.Count + index;
                }
            }

            void UpdateSubdivision()
            {
                for (int i = 0; i < positions.Count; i++)
                {
                    var adjacent = neighbors[i];
                    float weight = adjacent.Count == 3 ? 3f / 16 : 3f / (8 * adjacent.Count);
                    var position = positions[i] * (1 - adjacent.Count * weight);
                    foreach (int vertex in adjacent) position += positions[vertex] * weight;
                    smoothPositions[i] = position;
                }
                for (int i = 0; i < edges.Count; i++)
                {
                    var edge = edges[i];
                    smoothPositions[positions.Count + i] =
                        (positions[edge.a] + positions[edge.b]) * .375f +
                        (positions[edge.oppositeA] + positions[edge.oppositeB]) * .125f;
                }
            }

            void Digit(XRHandJointID first, XRHandJointID last, float radius,
                int upperLeft, int upperRight, int lowerRight, int lowerLeft, Vector3 widthAxis)
            {
                socket[0] = upperLeft;
                socket[1] = upperRight;
                socket[2] = lowerRight;
                socket[3] = lowerLeft;
                var previous = (positions[upperLeft] + positions[upperRight] +
                    positions[lowerRight] + positions[lowerLeft]) * .25f;

                var previousTangent = Vector3.zero;
                var width = widthAxis;
                var normal = dorsal;
                for (var id = first; id < last; id++)
                {
                    var point = Joint(id);
                    var next = Joint(id + 1);
                    var tangent = ((next - point).normalized + (point - previous).normalized).normalized;
                    if (tangent == Vector3.zero) tangent = (next - point).normalized;
                    if (tangent == Vector3.zero) tangent = forward;
                    if (previousTangent != Vector3.zero)
                    {
                        var bend = Quaternion.FromToRotation(previousTangent, tangent);
                        width = bend * width;
                        normal = bend * normal;
                    }
                    else
                    {
                        width = Vector3.ProjectOnPlane(widthAxis, tangent).normalized;
                        if (width == Vector3.zero) width = Vector3.ProjectOnPlane(dorsal, tangent).normalized;
                        normal = Vector3.Cross(width, tangent) * (flip ? -1 : 1);
                    }
                    previousTangent = tangent;
                    float typicalRadius = radius * (1f - .11f * (id - first));
                    float size = JointRadius(id, typicalRadius);
                    Ring(point, width * size, normal * size * .85f);
                    previous = point;
                }

                // Keep the pad broad along the distal phalanx and round over just
                // its last few millimeters. The four shared tip vertices soften into
                // a continuous cap under subdivision, without a pointed center.
                var end = Joint(last);
                var axis = (end - previous).normalized;
                if (axis == Vector3.zero) axis = previousTangent;
                var bendToTip = Quaternion.FromToRotation(previousTangent, axis);
                var tipWidth = bendToTip * width;
                var tipNormal = bendToTip * normal;
                float pad = JointRadius(last, radius * .76f);
                float capLength = Mathf.Min(pad * .78f, Vector3.Distance(previous, end) * .4f);
                Ring(end - axis * capLength, tipWidth * pad, tipNormal * (pad * .83f));
                Ring(end - axis * (capLength * .25f), tipWidth * (pad * .76f),
                    tipNormal * (pad * .60f));
                Ring(end, tipWidth * (pad * .38f), tipNormal * (pad * .30f));
                Quad(socket[0], socket[1], socket[2], socket[3]);
            }

            float JointRadius(XRHandJointID id, float typical)
            {
                float radius = radii[id.ToIndex()];
                return radius > 0 ? Mathf.Clamp(radius, typical * .74f, typical * 1.22f) : typical;
            }

            void Ring(Vector3 center, Vector3 width, Vector3 normal)
            {
                int start = positions.Count;
                Vertex(center - width + normal);
                Vertex(center + width + normal);
                Vertex(center + width - normal);
                Vertex(center - width - normal);
                for (int i = 0; i < 4; i++)
                {
                    int next = (i + 1) % 4;
                    Quad(socket[i], socket[next], start + next, start + i);
                }
                for (int i = 0; i < 4; i++) socket[i] = start + i;
            }

            int Vertex(Vector3 position)
            {
                positions.Add(position);
                return positions.Count - 1;
            }

            void Quad(int a, int b, int c, int d)
            {
                Triangle(a, b, c);
                Triangle(a, c, d);
            }

            void Triangle(int a, int b, int c)
            {
                triangles.Add(a);
                triangles.Add(flip ? c : b);
                triangles.Add(flip ? b : c);
            }
        }
    }
}
