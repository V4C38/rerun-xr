#if UNITY_EDITOR
using System;
using System.IO;
using RerunXR.Presentation;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RerunXR.Spikes.Editor
{
    public static class UiPointerReticleVerification
    {
        const int Size = 480;
        const int PanelLayer = 31;

        public static void Check(string output)
        {
            var cameraObject = new GameObject("Reticle verification camera", typeof(Camera));
            var panelObject = new GameObject("Opaque reticle test panel", typeof(RectTransform), typeof(Canvas));
            var pointerObject = new GameObject("Production UI pointer reticle");
            var target = new RenderTexture(Size, Size, 24, RenderTextureFormat.ARGB32);
            var pixels = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
            try
            {
                var camera = cameraObject.GetComponent<Camera>();
                camera.enabled = false;
                camera.orthographic = true;
                camera.orthographicSize = .15f;
                camera.nearClipPlane = .01f;
                camera.farClipPlane = 5;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.black;
                camera.cullingMask = (1 << PanelLayer) | (1 << NarrativeBackdropFeature.Layer);
                camera.transform.position = Vector3.up * 20;
                camera.targetTexture = target;
                target.Create();

                panelObject.layer = pointerObject.layer = PanelLayer;
                panelObject.transform.position = camera.transform.position + Vector3.forward;
                var canvas = panelObject.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.WorldSpace;
                canvas.worldCamera = camera;
                panelObject.GetComponent<RectTransform>().sizeDelta = Vector2.one * .32f;
                var surface = RerunPanelChrome.Surface(panelObject.transform, "Opaque UI",
                    new Rect(-.16f, -.16f, .32f, .32f), Color.red, 0);
                surface.gameObject.layer = PanelLayer;

                var pointer = pointerObject.AddComponent<UiPointerReticle>();
                var hit = panelObject.transform.TransformPoint(new Vector3(.046f, -.028f));
                var origin = camera.transform.position + new Vector3(-.10f, .04f, .18f);
                var ray = new Ray(origin, hit - origin);
                float distance = Vector3.Distance(origin, hit);
                var projected = camera.WorldToScreenPoint(hit);
                int x = Mathf.FloorToInt(projected.x);
                int y = Mathf.FloorToInt(projected.y);

                void Render()
                {
                    Canvas.ForceUpdateCanvases();
                    camera.Render();
                    var previous = RenderTexture.active;
                    try
                    {
                        RenderTexture.active = target;
                        pixels.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
                        pixels.Apply();
                    }
                    finally { RenderTexture.active = previous; }
                }

                bool AtHit(Func<Color, bool> matches)
                {
                    for (int offsetY = -1; offsetY <= 1; offsetY++)
                        for (int offsetX = -1; offsetX <= 1; offsetX++)
                            if (matches(pixels.GetPixel(x + offsetX, y + offsetY))) return true;
                    return false;
                }

                bool Red(Color color) => color.r > .75f && color.g < .15f && color.b < .15f;
                bool Cyan(Color color) => color.r < .7f && color.g > .65f && color.b > .75f;
                bool White(Color color) => color.r > .85f && color.g > .85f && color.b > .85f;
                void CheckHover(string screenshot)
                {
                    pointer.Hide();
                    Render();
                    Need(AtHit(Red), "the UI did not cover the reticle location in " + screenshot);
                    pointer.Show(camera, ray, distance, false);
                    Render();
                    Need(AtHit(Cyan), "hover dot did not mark the exact hit in " + screenshot);
                    int ringPixels = 0;
                    for (int offsetY = -10; offsetY <= 10; offsetY++)
                        for (int offsetX = -10; offsetX <= 10; offsetX++)
                            if (offsetX * offsetX + offsetY * offsetY > 16 &&
                                Cyan(pixels.GetPixel(x + offsetX, y + offsetY))) ringPixels++;
                    Need(ringPixels >= 12, "hover ring was not legible in " + screenshot);
                    File.WriteAllBytes(Path.Combine(output, screenshot), pixels.EncodeToPNG());
                }

                Directory.CreateDirectory(output);
                CheckHover("pointer-reticle-panel.png");
                MenuOverlay.Apply(panelObject.transform);
                CheckHover("pointer-reticle-menu.png");
                WristOverlay.Apply(panelObject.transform);
                CheckHover("pointer-reticle-wrist.png");
                NarrativeBackdropFeature.SetLayer(panelObject.transform);
                MenuOverlay.Apply(panelObject.transform);
                CheckHover("pointer-reticle-narrative.png");

                var beam = pointerObject.GetComponentInChildren<LineRenderer>();
                Need(beam.enabled && Vector3.Distance(beam.GetPosition(1), ray.GetPoint(.35f)) < .001f,
                    "controller beam did not point along the shared ray");
                pointer.Show(camera, ray, distance, true, hand: true);
                Render();
                Need(AtHit(White), "admitted press did not change the ring state");
                Need(beam.enabled && Vector3.Distance(beam.GetPosition(1), ray.GetPoint(.25f)) < .001f,
                    "hand beam did not point along the shared ray");
                File.WriteAllBytes(Path.Combine(output, "pointer-reticle-pressed.png"), pixels.EncodeToPNG());

                pointer.Show(camera, ray, float.PositiveInfinity, false);
                Render();
                Need(!beam.enabled && AtHit(Red) && !AtHit(Cyan) && !AtHit(White),
                    "pointer feedback survived a miss");
                Debug.Log("RERUN_XR_UI_POINTER_RETICLE_PASS panel, menu, wrist and narrative pixels");
            }
            finally
            {
                Object.DestroyImmediate(pointerObject);
                Object.DestroyImmediate(panelObject);
                Object.DestroyImmediate(cameraObject);
                Object.DestroyImmediate(pixels);
                target.Release();
                Object.DestroyImmediate(target);
            }
        }

        static void Need(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Pointer reticle render: " + message);
        }
    }
}
#endif
