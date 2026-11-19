using System;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using RerunXR.Presentation;
namespace RerunXR.Spikes.Editor
{
    public static class HandOcclusionVerification
    {
        public static void Check()
        {
            const int layer = 29, size = 128, center = 64 * size + 64, edge = 64 * size + 16;
            var cameraObject = new GameObject("Hand occlusion test camera", typeof(Camera));
            var canvasObject = new GameObject("Hand occlusion UI", typeof(RectTransform), typeof(Canvas));
            var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            var sky = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            var foreground = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var target = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32);
            var pixels = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var mask = new Material(Resources.Load<Shader>("XRHands/HandOcclusion"));
            var hand = new Material(Resources.Load<Shader>("XRHands/TrackedHand")) { enableInstancing = true };
            var gradient = new Material(Resources.Load<Shader>("WorkspaceGradient"));
            var opaque = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { color = Color.black };
            var previousTarget = RenderTexture.active;
            try
            {
                target.antiAliasing = 4;
                target.Create();
                var camera = cameraObject.GetComponent<Camera>();
                camera.enabled = false;
                camera.orthographic = true;
                camera.orthographicSize = .5f;
                camera.aspect = 1;
                camera.nearClipPlane = .01f;
                camera.farClipPlane = 10;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.clear;
                camera.allowHDR = false;
                camera.allowMSAA = true;
                camera.cullingMask = 1 << layer;
                camera.targetTexture = target;

                var canvas = canvasObject.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.WorldSpace;
                canvas.worldCamera = camera;
                canvasObject.transform.position = Vector3.forward;
                canvasObject.layer = layer;
                var graphic = RerunPanelChrome.Surface(canvasObject.transform, "Occluded UI",
                    new Rect(-.4f, -.4f, .8f, .8f), Color.blue, 0);
                graphic.gameObject.layer = layer;

                sphere.layer = layer;
                sphere.transform.position = new Vector3(0, 0, .5f);
                sphere.transform.localScale = Vector3.one * .2f;
                sphere.GetComponent<Renderer>().sharedMaterial = mask;
                var handMesh = sphere.GetComponent<MeshFilter>().sharedMesh;
                var handMatrices = new[] { sphere.transform.localToWorldMatrix };
                sky.layer = layer;
                sky.transform.localScale = Vector3.one * 4;
                sky.GetComponent<Renderer>().sharedMaterial = gradient;
                gradient.SetColor("_Bottom", Color.black);
                gradient.SetColor("_Top", new Color32(34, 34, 34, 255));
                sky.SetActive(false);
                foreground.layer = layer;
                foreground.transform.position = new Vector3(0, 0, .3f);
                foreground.transform.localScale = Vector3.one * .14f;
                foreground.GetComponent<Renderer>().sharedMaterial = opaque;
                foreground.SetActive(false);

                Color32[] Read(bool drawGradientHand = false)
                {
                    Canvas.ForceUpdateCanvases();
                    if (drawGradientHand)
                        Graphics.DrawMeshInstanced(handMesh, 0, hand, handMatrices, 1, null,
                            ShadowCastingMode.Off, false, layer, camera);
                    camera.Render();
                    RenderTexture.active = target;
                    pixels.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                    pixels.Apply();
                    RenderTexture.active = previousTarget;
                    return pixels.GetPixels32();
                }

                void Save(string name)
                {
                    var output = Environment.GetEnvironmentVariable("RERUN_XR_WINDOW_OUTPUT");
                    if (output == null)
                    {
                        var builds = Environment.GetEnvironmentVariable("RERUN_XR_BUILDS");
                        if (builds == null) return;
                        output = Path.Combine(builds, "hand-visual");
                    }
                    Directory.CreateDirectory(output);
                    File.WriteAllBytes(Path.Combine(output, name + ".png"), pixels.EncodeToPNG());
                }

                sphere.SetActive(false);
                var reference = Read();
                sphere.SetActive(true);
                var masked = Read();
                if (reference[center].a < 240)
                    throw new InvalidOperationException("UI alpha reference was not opaque");
                if (masked[center].a > 16 || masked[edge].a < 240)
                    throw new InvalidOperationException("Hand mask does not reveal passthrough through UI");
                if (masked.Select(pixel => pixel.a).Distinct().Count() < 8)
                    throw new InvalidOperationException("Hand edge has no fractional MSAA coverage");
                Save("hand-depth-mask");

                WristOverlay.Apply(canvasObject.transform);
                var overlay = Read();
                if (overlay[center].a < 240 || overlay[center].b < 200)
                    throw new InvalidOperationException("Wrist controls were erased by the hand cutout");

                sphere.SetActive(false);
                canvasObject.SetActive(false);
                sky.SetActive(true);
                var background = Read();
                var colored = Read(drawGradientHand: true);
                var handPixel = colored[center];
                if (background[center].a < 240 || background[center].g > 64 ||
                    handPixel.a < 240 || handPixel.g < 95 || handPixel.g <= handPixel.r ||
                    handPixel.b < handPixel.g || !colored[edge].Equals(background[edge]))
                    throw new InvalidOperationException("Tracked hand fill is not clearly visible on the dark gradient");
                if (colored.Count(pixel => pixel.r > 220 && pixel.g > 220 && pixel.b > 220) < 4)
                    throw new InvalidOperationException("Tracked hand lacks a visible white silhouette");
                Save("hand-gradient-color");

                foreground.SetActive(true);
                var hidden = Read(drawGradientHand: true);
                if (hidden[center].g > 16)
                    throw new InvalidOperationException("Colored hand rendered through nearer opaque geometry");
                foreground.SetActive(false);
                canvasObject.SetActive(true);
                var wristOnGradient = Read(drawGradientHand: true);
                if (!wristOnGradient[center].Equals(overlay[center]))
                    throw new InvalidOperationException("Colored hand rendered over the wrist UI");
                Debug.Log("RERUN_XR_HAND_DEPTH_PASS passthrough cutout, gradient hand color and wrist layering");
            }
            finally
            {
                RenderTexture.active = previousTarget;
                foreach (var value in new UnityEngine.Object[]
                    { sphere, sky, foreground, canvasObject, cameraObject, mask, hand, gradient, opaque, pixels })
                    UnityEngine.Object.DestroyImmediate(value);
                target.Release();
                UnityEngine.Object.DestroyImmediate(target);
            }
        }
    }
}
