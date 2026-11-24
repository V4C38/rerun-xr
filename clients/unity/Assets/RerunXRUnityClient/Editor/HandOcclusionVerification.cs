using System;
using System.IO;
using System.Linq;
using RerunXR.Presentation;
using UnityEngine;
using UnityEngine.XR.Hands;

namespace RerunXR.Spikes.Editor
{
    public static class HandOcclusionVerification
    {
        public static void Run()
        {
            Check();
            RerunXR.Presentation.Editor.WristOverlayVerification.Check();
        }

        public static void Check()
        {
            const int size = 256;
            const int layer = 29;
            var root = new GameObject("Tracked hand verification", typeof(Camera));
            var panel = new GameObject("Translucent panel", typeof(RectTransform), typeof(Canvas));
            var opaque = GameObject.CreatePrimitive(PrimitiveType.Quad);
            var opaqueMaterial = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            var target = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32);
            var pixels = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var previousTarget = RenderTexture.active;
            var camera = root.GetComponent<Camera>();
            var hands = root.AddComponent<TrackedHandPresentation>();
            try
            {
                target.antiAliasing = 4;
                target.Create();
                camera.enabled = false;
                camera.orthographic = true;
                camera.orthographicSize = .14f;
                camera.nearClipPlane = .01f;
                camera.farClipPlane = 10;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.clear;
                camera.allowHDR = false;
                camera.allowMSAA = true;
                camera.cullingMask = (1 << layer) | 1;
                camera.targetTexture = target;
                hands.Bind(camera);

                opaque.layer = layer;
                opaque.transform.position = new Vector3(-.07f, 0, .3f);
                opaque.transform.localScale = new Vector3(.14f, .3f, 1);
                opaqueMaterial.SetColor("_BaseColor", new Color(.08f,.2f,.46f,1));
                opaque.GetComponent<Renderer>().sharedMaterial = opaqueMaterial;

                var canvas = panel.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.WorldSpace;
                canvas.worldCamera = camera;
                panel.transform.position = new Vector3(.07f, 0, .4f);
                var graphic = RerunPanelChrome.Surface(panel.transform, "Panel over the hand",
                    new Rect(-.07f, -.14f, .14f, .28f), new Color(.1f,.23f,.5f,.5f), 0);
                graphic.gameObject.layer = layer;

                Color32[] Read()
                {
                    hands.RefreshVerificationPose();
                    Canvas.ForceUpdateCanvases();
                    camera.Render();
                    RenderTexture.active = target;
                    pixels.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                    pixels.Apply();
                    RenderTexture.active = previousTarget;
                    return pixels.GetPixels32();
                }

                var reference = Read();
                var right = hands.SetVerificationPose(Handedness.Right, true);
                var left = hands.SetVerificationPose(Handedness.Left, false);
                CheckRestSkin(right);
                CheckRestSkin(left);
                PositionRig(right, new Vector3(-.025f, 0, .6f));
                PositionRig(left, new Vector3(.025f, 0, .65f));
                var one = Read();
                CheckSilhouette(reference, one, size, "single hand");
                Save(pixels, "hand-open-silhouette");

                hands.SetVerificationPose(Handedness.Left, true);
                var both = Read();
                CheckSilhouette(reference, both, size, "overlapping hands");
                if (one.SequenceEqual(both))
                    throw new InvalidOperationException("The second articulated hand left no visible contour.");
                Save(pixels, "hands-overlapping-silhouettes");

                hands.SetVerificationPose(Handedness.Left, false);
                var joints = right.GetComponentsInChildren<Transform>();
                Transform Joint(string name) => joints.First(joint => joint.name == name);
                var openIndex = new[] { Joint("index_a"), Joint("index_b"), Joint("index_c") };
                var openRotations = openIndex.Select(joint => joint.localRotation).ToArray();
                var indexTip = Joint("index_end");
                var thumbTip = Joint("thumb_end");
                var indexChain = new[] { Joint("index_c"), Joint("index_b"), Joint("index_a") };
                for (int iteration = 0; iteration < 8; iteration++)
                {
                    foreach (var joint in indexChain)
                    {
                        var towardThumb = Quaternion.FromToRotation(indexTip.position - joint.position,
                            thumbTip.position - joint.position);
                        var step = Quaternion.RotateTowards(Quaternion.identity, towardThumb, 20);
                        joint.rotation = step * joint.rotation;
                    }
                }
                if (Vector3.Distance(indexTip.position, thumbTip.position) > .014f)
                    throw new InvalidOperationException("The index and thumb tips did not meet for the pinch.");
                var bent = Read();
                if (one.SequenceEqual(bent))
                    throw new InvalidOperationException("The silhouette did not follow articulated finger motion.");
                CheckSilhouette(reference, bent, size, "articulated hand");
                Save(pixels, "hand-pinch-silhouette");

                for (int joint = 0; joint < openIndex.Length; joint++)
                    openIndex[joint].localRotation = openRotations[joint];
                foreach (var fingerName in new[] { "index", "middle", "ring", "pinky" })
                {
                    foreach (var segment in new[] { "_a", "_b" })
                    {
                        var joint = Joint(fingerName + segment);
                        joint.rotation = Quaternion.AngleAxis(35, right.right) * joint.rotation;
                    }
                }
                var grip = Read();
                if (grip.SequenceEqual(bent))
                    throw new InvalidOperationException("The grip pose left no visible contour change.");
                CheckSilhouette(reference, grip, size, "grip");
                Save(pixels, "hand-grip-silhouette");

                hands.RefreshTrackingVisibility();
                if (!reference.SequenceEqual(Read()))
                    throw new InvalidOperationException("A hand silhouette persisted with no tracking provider.");
                Debug.Log("RERUN_XR_HAND_SILHOUETTE_PASS Ultraleap skin, white rim shading, overlap, articulation and tracking loss");
            }
            finally
            {
                RenderTexture.active = previousTarget;
                foreach (var value in new UnityEngine.Object[] { root, panel, opaque, opaqueMaterial, pixels })
                    UnityEngine.Object.DestroyImmediate(value);
                target.Release();
                UnityEngine.Object.DestroyImmediate(target);
            }
        }

        static void PositionRig(Transform driver, Vector3 position)
        {
            var renderer = driver.GetComponentInChildren<SkinnedMeshRenderer>();
            driver.transform.rotation = Quaternion.Euler(72, 15, -20);
            driver.transform.position += position - renderer.bounds.center;
        }

        static void CheckRestSkin(Transform driver)
        {
            var renderer = driver.GetComponentInChildren<SkinnedMeshRenderer>(true);
            var mesh = new Mesh();
            try
            {
                renderer.BakeMesh(mesh);
                if (mesh.vertexCount != renderer.sharedMesh.vertexCount ||
                    mesh.vertices.Any(v => !float.IsFinite(v.x) || !float.IsFinite(v.y) || !float.IsFinite(v.z)))
                    throw new InvalidOperationException("The imported hand skin could not be baked.");
                var size = renderer.bounds.size.magnitude;
                if (size < .12f || size > .45f)
                    throw new InvalidOperationException($"Unexpected hand render bounds: {renderer.bounds.size}.");
            }
            finally { UnityEngine.Object.DestroyImmediate(mesh); }
        }

        static void CheckSilhouette(Color32[] reference, Color32[] drawn, int size, string name)
        {
            int rim = 0, soft = 0, left = 0, right = 0;
            for (int index = 0; index < drawn.Length; index++)
            {
                var before = reference[index];
                var after = drawn[index];
                if (before.Equals(after)) continue;
                if (after.a < before.a || after.r < before.r || after.g < before.g || after.b < before.b)
                    throw new InvalidOperationException($"The {name} darkened the scene or reduced its alpha.");
                int increase = Math.Max(after.r - before.r, Math.Max(after.g - before.g, after.b - before.b));
                if (increase > 40) rim++;
                else if (increase > 0) soft++;
                if (increase < 10) continue;
                if (index % size < size/2) left++;
                else right++;
            }
            if (rim < 24 || soft < 24 || left < 8 || right < 8)
                throw new InvalidOperationException($"Expected both bright rims and soft skin shading over scene and UI for the {name}, got {rim} rim, {soft} soft, {left} left and {right} right pixels.");
        }

        static void Save(Texture2D image, string name)
        {
            var output = Environment.GetEnvironmentVariable("RERUN_XR_WINDOW_OUTPUT");
            if (output == null)
            {
                var builds = Environment.GetEnvironmentVariable("RERUN_XR_BUILDS");
                if (builds == null) return;
                output = Path.Combine(builds, "hand-visual");
            }
            Directory.CreateDirectory(output);
            File.WriteAllBytes(Path.Combine(output, name + ".png"), image.EncodeToPNG());
        }
    }
}
