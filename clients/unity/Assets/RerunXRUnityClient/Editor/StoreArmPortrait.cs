#if UNITY_EDITOR
using System;
using RerunXR.Presentation;
using TMPro;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    sealed class StoreArmPortrait : IDisposable
    {
        readonly WorkspacePresenter owner;
        readonly ExampleHero hero;
        readonly TextMeshPro title;
        readonly Vector3 portraitPosition;

        public bool Ready => hero.EditorCaptureReady;

        public StoreArmPortrait(WorkspacePresenter owner)
        {
            this.owner = owner;
            owner.motion.OpeningHeld = true;

            var camera = owner.view;
            var center = owner.MapBase.Center;
            camera.fieldOfView = 34;
            camera.transform.position = center + new Vector3(.10f, .30f, -1.17f);
            camera.transform.rotation = Quaternion.LookRotation(center - camera.transform.position, Vector3.up);
            portraitPosition = camera.transform.position;

            hero = new GameObject("Store reel UR5e model").AddComponent<ExampleHero>();
            hero.Initialize(owner.Onboarding.Narration, owner.theme);
            hero.EditorCapturePose = new Pose(center - camera.transform.up * .18f, Quaternion.Euler(0, -14, 0));
            hero.EditorCaptureScale = .98f;
            hero.EditorCaptureLabelOffset = (index, target) =>
            {
                float depth = camera.WorldToViewportPoint(target).z;
                return camera.ViewportToWorldPoint(
                    new Vector3(index == 0 ? .09f : .71f, index == 0 ? .56f : .43f, depth)) - target;
            };
            hero.Show(ExampleIntroduction.For("ur5-hanoi"));

            title = new GameObject("Store reel UR5e title").AddComponent<TextMeshPro>();
            title.font = Resources.Load<TMP_FontAsset>("RerunXR/Fonts/Inter-Medium-SDF");
            title.alignment = TextAlignmentOptions.Center;
            title.text = "UR5e";
            title.fontSize = 12;
            title.color = new Color(.9f, .94f, 1);
            title.ForceMeshUpdate();
            const float titleDepth = 1;
            float frameWidth = 2 * titleDepth * Mathf.Tan(camera.fieldOfView * .5f * Mathf.Deg2Rad) * camera.aspect;
            title.transform.SetPositionAndRotation(
                camera.ViewportToWorldPoint(new Vector3(.5f, .88f, titleDepth)), camera.transform.rotation);
            title.transform.localScale = Vector3.one * (frameWidth * .13f / Mathf.Max(title.textBounds.size.x, .001f));
        }

        public void RevealReplay(int frame)
        {
            if (frame > 15)
            {
                var view = owner.view;
                var pivot = owner.MapBase.Center;
                float move = Mathf.SmoothStep(0, 1, (frame - 15) / 49f);
                view.transform.position = pivot + Quaternion.Euler(0, -11f * move, 0) * (portraitPosition - pivot);
                view.transform.LookAt(pivot);
                view.fieldOfView = Mathf.Lerp(34, 31, move);
            }
            if (frame != 0) return;
            hero.Hide();
            title.gameObject.SetActive(false);
            owner.motion.OpeningHeld = false;
            owner.motion.PrepareContentReveal();
        }

        public void Dispose()
        {
            hero.HideImmediately();
            UnityEngine.Object.Destroy(hero.gameObject);
            UnityEngine.Object.Destroy(title.gameObject);
            owner.motion.OpeningHeld = false;
        }
    }
}
#endif
