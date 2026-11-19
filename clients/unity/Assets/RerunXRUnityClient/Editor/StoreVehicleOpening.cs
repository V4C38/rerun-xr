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
        const int RevealFrame = 18;
        const int LastFrame = 103;
        const double FrameNanoseconds = 1e9 / 30;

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
        double followCursor;
        int priorFrame = -1;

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
                if (index >= 0)
                {
                    point = roof[index];
                    return true;
                }

                int right = ~index;
                int left = right - 1;
                float fraction = (float)((double)(time - cursor[left]) / (cursor[right] - cursor[left]));
                point = Vector3.Lerp(roof[left], roof[right], fraction);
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
            if (frame == RevealFrame)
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
                carLabel.Initialize(owner.view, owner.theme, "Vehicle", null, () => carRoof,
                    .009f, () => owner.view.transform.right * .035f + owner.view.transform.up * .07f);
                carLabel.Show();
            }

            float turn = Mathf.SmoothStep(0, 1, frame / (float)LastFrame);
            float follow = Mathf.SmoothStep(0, 1, (frame - RevealFrame) / 22f);
            var aim = center - Vector3.up * radius * .10f;
            haveCar = false;
            if (owner.TimelinePresentedCursor is long cursor)
            {
                // Advance the camera on the rendered frame clock. Nudge it back toward
                // the scan clock slowly so repeated or skipped samples cannot jerk the view.
                if (priorFrame < 0) followCursor = cursor;
                else
                {
                    double elapsed = FrameNanoseconds * (frame - priorFrame);
                    double predicted = followCursor + elapsed;
                    double correction = (cursor + 40e6 - predicted) * .13;
                    followCursor = predicted + Math.Clamp(correction, -elapsed * .30, elapsed * .30);
                }
                priorFrame = frame;

                if (frame >= RevealFrame && track.TryPosition(cursor, out var sample))
                {
                    var matrix = owner.points.SceneMatrixFor(lidarView);
                    carRoof = matrix.MultiplyPoint3x4(sample);
                    if (track.TryPosition((long)Math.Round(followCursor), out var smoothSample))
                        aim = Vector3.Lerp(aim, matrix.MultiplyPoint3x4(smoothSample), .72f * follow);
                    else
                        aim = Vector3.Lerp(aim, carRoof, .72f * follow);
                    haveCar = true;
                }
            }
            var view = owner.view;
            var orbit = Quaternion.Euler(Mathf.Lerp(-.7f, .7f, turn), Mathf.Lerp(-2.4f, 3.2f, turn), 0);
            view.transform.position = aim + orbit * direction * distance;
            view.transform.LookAt(aim);
            view.fieldOfView = Mathf.Lerp(34, 30, Mathf.SmoothStep(0, 1, (frame - 31) / (float)(LastFrame - 31)));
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
