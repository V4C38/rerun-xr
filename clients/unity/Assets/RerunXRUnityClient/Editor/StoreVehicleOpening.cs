#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using RerunXR.Presentation;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    sealed class StoreVehicleOpening : IDisposable
    {
        const int RevealFrame = 15;
        const int LastFrame = 103;

        readonly WorkspacePresenter owner;
        readonly VehicleTrack track;
        readonly uint lidarView;
        readonly float radius, distance;
        readonly Vector3 direction = new Vector3(-.25f, .54f, -.80f).normalized;
        readonly Material boxMaterial;
        readonly GameObject boxRoot;
        readonly LineRenderer[][] edges;
        FeatureAnnotation carLabel;
        static readonly (int, int)[] Edges =
        {
            (0, 1), (1, 3), (3, 2), (2, 0),
            (4, 5), (5, 7), (7, 6), (6, 4),
            (0, 4), (1, 5), (2, 6), (3, 7)
        };
        Vector3 lidarOrigin;
        bool haveCar;
        long? firstPresentedCursor;

        [Serializable]
        sealed class VehicleTrack
        {
            public long[] cursor;
            public Vector3[] lidarOrigin;
            public BoxTrack[] boxes;

            public bool TryPosition(long time, out Vector3 point)
            {
                point = default;
                if (time < cursor[0] || time > cursor[^1]) return false;
                int index = Array.BinarySearch(cursor, time);
                if (index >= 0)
                {
                    point = lidarOrigin[index];
                    return true;
                }

                int right = ~index;
                int left = right - 1;
                float fraction = (float)((double)(time - cursor[left]) / (cursor[right] - cursor[left]));
                point = Vector3.Lerp(lidarOrigin[left], lidarOrigin[right], fraction);
                return true;
            }
        }

        [Serializable]
        sealed class BoxTrack
        {
            public long[] cursor;
            public Vector3[] center;
            public Vector3[] size;
            public float[] yaw;

            public bool TryBox(long time, out Vector3 position, out Vector3 dimensions, out Quaternion orientation)
            {
                position = dimensions = default;
                orientation = Quaternion.identity;
                if (time < cursor[0] || time > cursor[^1]) return false;
                int right = Array.BinarySearch(cursor, time);
                int left = right;
                float blend = 0;
                if (right < 0)
                {
                    right = ~right;
                    left = right - 1;
                    if (cursor[right] - cursor[left] > 180_000_000) return false;
                    blend = (float)((double)(time - cursor[left]) / (cursor[right] - cursor[left]));
                }
                position = Vector3.Lerp(center[left], center[right], blend);
                dimensions = Vector3.Lerp(size[left], size[right], blend);
                orientation = Quaternion.AngleAxis(Mathf.LerpAngle(yaw[left] * Mathf.Rad2Deg,
                    yaw[right] * Mathf.Rad2Deg, blend), Vector3.forward);
                return true;
            }
        }

        public bool Ready => owner.motion.ContentReady;

        public StoreVehicleOpening(WorkspacePresenter owner)
        {
            this.owner = owner;
            var package = Environment.GetEnvironmentVariable("RERUN_XR_STORE_STREET_PACKAGE");
            var path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(package)), "vehicle-track.json");
            track = JsonUtility.FromJson<VehicleTrack>(File.ReadAllText(path));
            if (track?.cursor == null || track.lidarOrigin == null || track.cursor.Length < 2 ||
                track.cursor.Length != track.lidarOrigin.Length || track.boxes == null || track.boxes.Length < 3 ||
                track.boxes.Any(box => box.cursor == null || box.cursor.Length < 2 ||
                    box.center?.Length != box.cursor.Length || box.size?.Length != box.cursor.Length ||
                    box.yaw?.Length != box.cursor.Length))
                throw new InvalidDataException("The PandaSet vehicle and bounding-box tracks are incomplete.");
            lidarView = owner.Session.Scene.Representations.First(entity =>
                ((string)entity.Parameters["entity_path"])?.EndsWith("/lidar", StringComparison.Ordinal) == true).view_id;
            var camera = owner.view;
            radius = Mathf.Max(owner.MapBase.WorldRadius, .24f);
            camera.fieldOfView = 34;
            distance = radius / (.58f * camera.aspect *
                Mathf.Tan(camera.fieldOfView * .5f * Mathf.Deg2Rad));
            owner.Manipulator.SettleScaleTo(owner.Manipulator.ContentScale * .98f);

            boxRoot = new GameObject("PandaSet source cuboids");
            boxMaterial = new Material(Resources.Load<Shader>("TutorialLine"));
            edges = track.boxes.Select(_ => Edges.Select(edge =>
            {
                var node = new GameObject("Cuboid edge");
                node.transform.SetParent(boxRoot.transform, false);
                var line = node.AddComponent<LineRenderer>();
                line.sharedMaterial = boxMaterial;
                line.useWorldSpace = true;
                line.positionCount = 2;
                line.startWidth = line.endWidth = .0028f;
                line.enabled = false;
                return line;
            }).ToArray()).ToArray();
        }

        void UpdateBoxes(int frame, long cursor, Matrix4x4 matrix)
        {
            for (int index = 0; index < edges.Length; index++)
            {
                float entrance = Mathf.SmoothStep(0, 1, (frame - 46 - 6 * index) / 9f);
                bool visible = track.boxes[index].TryBox(cursor, out var position, out var size, out var orientation)
                    && entrance > .001f;
                var color = new Color(.39f, .89f, 1f, .85f * entrance);
                Vector3 Corner(int corner)
                {
                    var signs = new Vector3((corner & 1) == 0 ? -1 : 1,
                        (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1);
                    return matrix.MultiplyPoint3x4(position + orientation * Vector3.Scale(signs, size) * (.5f * entrance));
                }
                for (int edge = 0; edge < Edges.Length; edge++)
                {
                    var line = edges[index][edge];
                    line.enabled = visible;
                    if (!visible) continue;
                    line.startColor = line.endColor = color;
                    line.SetPosition(0, Corner(Edges[edge].Item1));
                    line.SetPosition(1, Corner(Edges[edge].Item2));
                }
            }
        }

        public void Tick(int frame)
        {
            if (frame == RevealFrame)
            {
                var label = new GameObject("PandaSet LiDAR source label");
                carLabel = label.AddComponent<FeatureAnnotation>();
                carLabel.NarrateOnPresentation = false;
                carLabel.VisibilityConstraint = () => haveCar;
                carLabel.Initialize(owner.view, owner.theme, "Autonomous vehicle", null, () => lidarOrigin,
                    .009f, () => owner.view.transform.right * .035f + owner.view.transform.up * .07f);
                carLabel.Show();
            }

            float turn = Mathf.SmoothStep(0, 1, frame / (float)LastFrame);
            float pullback = Mathf.SmoothStep(0, 1, frame / 53f);
            var aim = owner.MapBase.Center;
            haveCar = false;
            if (owner.TimelinePresentedCursor is long cursor)
            {
                firstPresentedCursor ??= cursor;
                // Scan frames retain their source cadence. Interpolate the ego pose on
                // the movie clock so a repeated scan never stalls the camera pullback.
                long cameraCursor = firstPresentedCursor.Value + (long)Math.Round(frame * (1_000_000_000.0 / 30));
                var matrix = owner.points.SceneMatrixFor(lidarView);
                if (track.TryPosition(cameraCursor, out var cameraSample) ||
                    track.TryPosition(cursor, out cameraSample))
                {
                    aim = matrix.MultiplyPoint3x4(cameraSample);
                    lidarOrigin = aim;
                    haveCar = true;
                }
                UpdateBoxes(frame, cursor, matrix);
            }
            var view = owner.view;
            var orbit = Quaternion.Euler(Mathf.Lerp(-.7f, .7f, turn), Mathf.Lerp(-2.4f, 3.2f, turn), 0);
            view.transform.position = aim + orbit * direction * (distance * Mathf.Lerp(.25f, 1f, pullback));
            view.transform.LookAt(aim);
            view.fieldOfView = Mathf.Lerp(34, 30, Mathf.SmoothStep(0, 1, (frame - 31) / (float)(LastFrame - 31)));
            if (carLabel != null && haveCar) carLabel.Advance(0);
        }

        public void Dispose()
        {
            if (carLabel != null) UnityEngine.Object.Destroy(carLabel.gameObject);
            UnityEngine.Object.Destroy(boxRoot);
            UnityEngine.Object.Destroy(boxMaterial);
        }
    }
}
#endif
