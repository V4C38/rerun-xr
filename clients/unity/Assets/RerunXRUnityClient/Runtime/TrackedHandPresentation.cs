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
        WorkspacePresenter presenter;
        WorkspacePassthrough background;
        Material passthroughMask, gradientHand;

        void Start()
        {
            surfaces = new[] { new Surface(), new Surface() };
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
            Draw(system.leftHand, surfaces[0]);
            Draw(system.rightHand, surfaces[1]);

            void Draw(XRHand hand, Surface surface)
            {
                if (!hand.isTracked || !surface.Update(hand)) return;
                Graphics.DrawMesh(surface.Mesh, matrix, material, gameObject.layer, camera, 0, null,
                    ShadowCastingMode.Off, false);
            }
        }

        void OnDestroy()
        {
            if (surfaces != null)
                foreach (var surface in surfaces) Destroy(surface.Mesh);
            if (passthroughMask != null) Destroy(passthroughMask);
            if (gradientHand != null) Destroy(gradientHand);
        }

        // The palm is a closed surface with five openings. Each opening shares
        // its boundary vertices with the corresponding articulated finger.
        sealed class Surface
        {
            internal readonly Mesh Mesh = new() { name = "Articulated tracked hand" };
            readonly List<Vector3> positions = new(160);
            readonly List<int> triangles = new(960);
            readonly Vector3[] joints = new Vector3[XRHandJointID.EndMarker.ToIndex()];
            readonly int[,,] palm = new int[3, 5, 2];
            readonly int[] socket = new int[4];
            readonly List<int> fingertips = new(5);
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
                    if (!hand.GetJoint(id).TryGetPose(out var pose)) return false;
                    joints[id.ToIndex()] = pose.position;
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
                fingertips.Clear();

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
                    // Preserve the tracked fingertip rather than rounding it backward.
                    if (fingertips.Contains(i))
                    {
                        smoothPositions[i] = positions[i];
                        continue;
                    }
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
                    float size = radius * (1f - .14f * (id - first));
                    Ring(point, width * size * .82f, normal * size * .70f);
                    previous = point;
                }

                var end = Joint(last);
                var axis = (end - previous).normalized;
                var bendToTip = Quaternion.FromToRotation(previousTangent,
                    axis == Vector3.zero ? previousTangent : axis);
                Ring(Vector3.Lerp(previous, end, .78f), bendToTip * width * (radius * .44f),
                    bendToTip * normal * (radius * .41f));
                int tip = Vertex(end);
                fingertips.Add(tip);
                for (int i = 0; i < 4; i++) Triangle(socket[i], socket[(i + 1) % 4], tip);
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
