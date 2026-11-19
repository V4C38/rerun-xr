#if UNITY_EDITOR
using System;
using RerunXR.Presentation;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    sealed class StoreVehicleOpening : IDisposable
    {
        readonly WorkspacePresenter owner;
        readonly ExampleHero hero;

        public bool Ready => hero.EditorCaptureReady;

        public StoreVehicleOpening(WorkspacePresenter owner)
        {
            this.owner = owner;
            hero = owner.Onboarding.GetComponentInChildren<ExampleHero>(true);
            if (hero == null) throw new InvalidOperationException("The existing introduction hero is missing.");
            owner.motion.OpeningHeld = true;
            var camera = owner.view;
            var center = owner.MapBase.Center;
            float radius = Mathf.Max(owner.MapBase.WorldRadius, .24f);
            var direction = new Vector3(-.25f, .54f, -.80f).normalized;
            camera.fieldOfView = 34;
            float distance = radius / (.58f * camera.aspect * Mathf.Tan(camera.fieldOfView * .5f * Mathf.Deg2Rad));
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
            if (frame > 34)
            {
                var view = owner.view;
                view.fieldOfView = Mathf.Lerp(34, 30, Mathf.SmoothStep(0, 1, (frame - 34) / 77f));
            }
            if (frame != 21) return;
            hero.Hide();
            var manipulator = owner.Manipulator;
            float reducedScale = manipulator.ContentScale * .98f;
            manipulator.SettleScaleTo(reducedScale);
            if (!Mathf.Approximately(manipulator.ContentScale, reducedScale))
                throw new InvalidOperationException("The street did not accept the 98% capture scale.");
            owner.motion.OpeningHeld = false;
            owner.motion.PrepareContentReveal();
        }

        public void Dispose()
        {
            hero.HideImmediately();
            hero.EditorCapturePose = null;
            hero.EditorCaptureScale = 1;
            hero.EditorCaptureLabelOffset = null;
            owner.motion.OpeningHeld = false;
        }
    }
}
#endif
