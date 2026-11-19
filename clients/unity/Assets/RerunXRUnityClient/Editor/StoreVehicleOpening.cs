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
        readonly WorkspacePresenter owner;
        readonly ExampleHero hero;
        readonly VehicleTrack track;
        readonly uint lidarView;
        readonly Vector3 center;
        readonly float radius, distance;
        readonly Vector3 direction = new Vector3(-.25f, .54f, -.80f).normalized;
        FeatureAnnotation carLabel;
        Vector3 carRoof;
        bool haveCar;

        [Serializable]
        sealed class VehicleTrack
        {
            public long[] cursor;
            public Vector3[] roof;

            public bool TryPosition(long time, out Vector3 point)
            {
                point = default;
                if (time < cursor[0] || time > cursor[^1]) return false;
                int index = Array.BinarySearch(cursor, time);
                if (index < 0) index = ~index - 1;
                // The presented LiDAR cloud is a discrete scan, so use the matching cuboid sample.
                point = roof[index];
                return true;
            }
        }

        public bool Ready => hero.EditorCaptureReady;

        public StoreVehicleOpening(WorkspacePresenter owner)
        {
            this.owner = owner;
            hero = owner.Onboarding.GetComponentInChildren<ExampleHero>(true);
            if (hero == null) throw new InvalidOperationException("The existing introduction hero is missing.");
            var package = Environment.GetEnvironmentVariable("RERUN_XR_STORE_STREET_PACKAGE");
            var path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(package)), "vehicle-track.json");
            track = JsonUtility.FromJson<VehicleTrack>(File.ReadAllText(path));
            if (track?.cursor == null || track.roof == null || track.cursor.Length < 2 ||
                track.cursor.Length != track.roof.Length)
                throw new InvalidDataException("The PandaSet vehicle track is incomplete.");
            lidarView = owner.Session.Scene.Representations.First(entity =>
                ((string)entity.Parameters["entity_path"])?.EndsWith("/lidar", StringComparison.Ordinal) == true).view_id;
            owner.motion.OpeningHeld = true;
            var camera = owner.view;
            center = owner.MapBase.Center;
            radius = Mathf.Max(owner.MapBase.WorldRadius, .24f);
            camera.fieldOfView = 34;
            distance = radius / (.58f * camera.aspect *
                Mathf.Tan(camera.fieldOfView * .5f * Mathf.Deg2Rad));
            camera.transform.position = center + direction * distance;
            var aim = center - Vector3.up * radius * .10f;
            camera.transform.rotation = Quaternion.LookRotation(aim - camera.transform.position, Vector3.up);
            hero.EditorCapturePose = new Pose(center - camera.transform.up * radius * .20f, Quaternion.Euler(0, -16, 0));
            hero.EditorCaptureScale = radius * 3.9f;
            hero.EditorCaptureLabelOffset = (index, target) =>
            {
                var distanceToTarget = camera.WorldToViewportPoint(target).z;
                var labelPosition = camera.ViewportToWorldPoint(
                    new Vector3(index == 0 ? .18f : .66f, .78f, distanceToTarget));
                return labelPosition - target;
            };
            hero.Show(ExampleIntroduction.For("nuscenes"));
        }

        public void Tick(int frame)
        {
            if (frame == 21)
            {
                hero.Hide();
                var manipulator = owner.Manipulator;
                float reducedScale = manipulator.ContentScale * .98f;
                manipulator.SettleScaleTo(reducedScale);
                if (!Mathf.Approximately(manipulator.ContentScale, reducedScale))
                    throw new InvalidOperationException("The street did not accept the 98% capture scale.");
                owner.motion.OpeningHeld = false;
                owner.motion.PrepareContentReveal();

                var label = new GameObject("PandaSet crossing car label");
                carLabel = label.AddComponent<FeatureAnnotation>();
                carLabel.NarrateOnPresentation = false;
                carLabel.VisibilityConstraint = () => haveCar;
                carLabel.Initialize(owner.view, owner.theme, "Car · PandaSet", null, () => carRoof,
                    .009f, () => owner.view.transform.right * .035f + owner.view.transform.up * .07f);
                carLabel.Show();
            }

            float turn = Mathf.SmoothStep(0, 1, frame / 111f);
            float follow = Mathf.SmoothStep(0, 1, (frame - 21) / 22f);
            var aim = center - Vector3.up * radius * .10f;
            if (frame >= 21 && owner.TimelinePresentedCursor is long cursor &&
                track.TryPosition(cursor, out var source))
            {
                carRoof = owner.points.SceneMatrixFor(lidarView).MultiplyPoint3x4(source);
                aim = Vector3.Lerp(aim, carRoof, .72f * follow);
                haveCar = true;
            }
            else haveCar = false;
            var view = owner.view;
            var orbit = Quaternion.Euler(Mathf.Lerp(-.7f, .7f, turn), Mathf.Lerp(-2.4f, 3.2f, turn), 0);
            view.transform.position = aim + orbit * direction * distance;
            view.transform.LookAt(aim);
            view.fieldOfView = Mathf.Lerp(34, 30, Mathf.SmoothStep(0, 1, (frame - 34) / 77f));
            if (carLabel != null && haveCar) carLabel.Advance(carLabel.IsPresented ? 0 : 1f);
        }

        public void Dispose()
        {
            if (carLabel != null) UnityEngine.Object.Destroy(carLabel.gameObject);
            hero.HideImmediately();
            hero.EditorCapturePose = null;
            hero.EditorCaptureScale = 1;
            hero.EditorCaptureLabelOffset = null;
            owner.motion.OpeningHeld = false;
        }
    }
}
#endif
