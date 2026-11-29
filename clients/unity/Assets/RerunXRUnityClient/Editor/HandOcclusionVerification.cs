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
        public static void RunOverlayBatch()
        {
            try
            {
                UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene, UnityEditor.SceneManagement.NewSceneMode.Single);
                PlatformProbeBuild.Configure();
                Check();
                Debug.Log("PASS hand laser final overlay, paired perspective eyes, beam and marker over UI/skin/scene");
                UnityEditor.EditorApplication.Exit(0);
            }
            catch (Exception error) { Debug.LogException(error); UnityEditor.EditorApplication.Exit(1); }
        }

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
                var indexChain = new[] { Joint("IndexProximal"), Joint("IndexIntermediate"), Joint("IndexDistal") };
                var originalPositions = indexChain.Select(joint => joint.position).ToArray();
                var originalRotations = indexChain.Select(joint => joint.rotation).ToArray();
                foreach (var joint in indexChain)
                    joint.RotateAround(indexChain[0].position, right.up, -40);
                var bent = Read();
                if (one.SequenceEqual(bent))
                    throw new InvalidOperationException("The silhouette did not follow articulated finger motion.");
                CheckSilhouette(reference, bent, size, "articulated hand");
                Save(pixels, "hand-pinch-silhouette");

                for (int index = 0; index < indexChain.Length; index++)
                    indexChain[index].SetPositionAndRotation(originalPositions[index], originalRotations[index]);
                foreach (var fingerName in new[] { "Index", "Middle", "Ring", "Little" })
                {
                    var proximal = Joint(fingerName + "Proximal");
                    var pivot = proximal.position;
                    foreach (var segment in new[] { "Proximal", "Intermediate", "Distal" })
                        Joint(fingerName + segment).RotateAround(pivot, right.right, 38);
                }
                var grip = Read();
                if (grip.SequenceEqual(bent))
                    throw new InvalidOperationException("The grip pose left no visible contour change.");
                CheckSilhouette(reference, grip, size, "grip");
                Save(pixels, "hand-grip-silhouette");

                CheckPointerOverlay(camera, panel, pixels, Read);

                hands.RefreshTrackingVisibility();
                if (!reference.SequenceEqual(Read()))
                    throw new InvalidOperationException("A hand silhouette persisted with no tracking provider.");
                Debug.Log("RERUN_XR_HAND_SILHOUETTE_PASS anatomical skin, white rim shading, overlap, articulation and tracking loss");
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

        static void CheckPointerOverlay(Camera camera, GameObject panel, Texture2D pixels, Func<Color32[]> read)
        {
            var pointer = new GameObject("Pointer overlay fixture");
            var material = new Material(Resources.Load<Shader>("HandInteractionPointer"));
            var marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            int priorMask = camera.cullingMask;
            var activeField = typeof(NarratorCoordinator).GetField("<Active>k__BackingField",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic);
            var priorNarrator = NarratorCoordinator.Active;
            var orbNode = new GameObject("Production narrator overlay occluder");
            var narrator = orbNode.AddComponent<NarratorCoordinator>();
            var orb = new NarratorOrbPresenter(orbNode.transform);
            typeof(NarratorCoordinator).GetField("orb",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).SetValue(narrator,orb);
            orb.AudioOutput.transform.position = new Vector3(.045f,0,.7f);
            activeField.SetValue(null,narrator);
            camera.cullingMask |= 1 << NarrativeBackdropFeature.OrbLayer;
            var ui = panel.GetComponentInChildren<UnityEngine.UI.Graphic>();
            int priorLayer = ui.gameObject.layer;
            try
            {
                // Put UI into the late narrative pass and the pointer behind both
                // that UI and the tracked skin. Queue ordering alone fails here.
                ui.gameObject.layer = NarrativeBackdropFeature.Layer;
                camera.cullingMask |= 1 << NarrativeBackdropFeature.Layer;
                var line = pointer.AddComponent<LineRenderer>();
                line.useWorldSpace = true; line.positionCount = 2;
                line.startWidth = line.endWidth = .012f;
                line.SetPosition(0, new Vector3(-.12f, 0, .9f));
                line.SetPosition(1, new Vector3(.12f, 0, .9f));
                material.color = Color.red; line.sharedMaterial = material;
                marker.transform.position = line.GetPosition(1);
                marker.transform.localScale = Vector3.one * .035f;
                marker.GetComponent<Renderer>().sharedMaterial = material;
                var position = camera.transform.position;
                bool orthographic = camera.orthographic;
                float fieldOfView = camera.fieldOfView;
                var projection = camera.projectionMatrix;
                var reports = new Newtonsoft.Json.Linq.JArray();
                try
                {
                    // Render actual URP geometry independently from both eye origins.
                    // This is a paired-eye software proof, not an XR runtime/SPI claim.
                    camera.orthographic = false; camera.fieldOfView = 35;
                    foreach (int eye in new[] { -1, 1 })
                    {
                        camera.transform.position = position + camera.transform.right * (.032f * eye);
                        camera.ResetProjectionMatrix();
                        line.enabled = false; marker.SetActive(false);
                        var baseline = read();
                        line.enabled = true; marker.SetActive(true);
                        int passes = NarrativeBackdropFeature.InteractionPointersDrawn;
                        int orbPasses = NarrativeBackdropFeature.OrbDrawn;
                        var drawn = read();
                        if (NarrativeBackdropFeature.OrbDrawn != orbPasses + 1)
                            throw new InvalidOperationException("Production narrator occluder did not render for this eye");
                        if (NarrativeBackdropFeature.InteractionPointersDrawn != passes + 1)
                            throw new InvalidOperationException("Final pointer overlay did not execute once for this eye");
                        int visible = 0, overHand = 0, overOrb = 0, tipPixels = 0;
                        var orbView = camera.WorldToViewportPoint(orb.AudioOutput.transform.position);
                        var tipView = camera.WorldToViewportPoint(marker.transform.position);
                        for(int i=0;i<drawn.Length;i++)
                        {
                            if(drawn[i].r < 240 || drawn[i].g > 15 || drawn[i].b > 15) continue;
                            visible++;
                            if(baseline[i].r > 70 && baseline[i].g > 70 && baseline[i].r > baseline[i].b * .8f) overHand++;
                            if(Mathf.Abs(i % pixels.width - orbView.x * pixels.width) < 10 && Mathf.Abs(i / pixels.width - orbView.y * pixels.height) < 10) overOrb++;
                            if(Mathf.Abs(i % pixels.width - tipView.x * pixels.width) < 12 && Mathf.Abs(i / pixels.width - tipView.y * pixels.height) < 12) tipPixels++;
                        }
                        if(visible < 100 || overHand < 3 || overOrb < 5 || tipPixels < 8)
                            throw new InvalidOperationException("Interaction beam/tip was occluded by late UI/hand pass: " + visible + "/" + overHand + "/" + tipPixels);
                        string name = "hand-pointer-above-ui-and-skin-" + (eye < 0 ? "left-eye" : "right-eye");
                        Save(pixels,name);
                        reports.Add(new Newtonsoft.Json.Linq.JObject { ["eye"] = eye < 0 ? "left" : "right", ["ipd_m"] = .064f, ["visible_pointer_pixels"] = visible, ["over_hand_pixels"] = overHand, ["over_orb_pixels"] = overOrb, ["tip_pixels"] = tipPixels, ["final_overlay_passes"] = 1 });
                    }
                    string folder = Environment.GetEnvironmentVariable("RERUN_XR_WINDOW_OUTPUT");
                    if (string.IsNullOrEmpty(folder) && Environment.GetEnvironmentVariable("RERUN_XR_BUILDS") is string builds) folder = Path.Combine(builds,"hand-visual");
                    if (!string.IsNullOrEmpty(folder))
                    {
                        Directory.CreateDirectory(folder);
                        File.WriteAllText(Path.Combine(folder,"laser-paired-eye-proof.json"),new Newtonsoft.Json.Linq.JObject { ["rendering"] = "paired perspective eye views through production URP; no XR runtime or SPI assertion", ["eyes"] = reports }.ToString());
                    }
                }
                finally
                {
                    camera.transform.position = position; camera.orthographic = orthographic;
                    camera.fieldOfView = fieldOfView; camera.projectionMatrix = projection;
                }
            }
            finally
            {
                ui.gameObject.layer = priorLayer; camera.cullingMask = priorMask;
                UnityEngine.Object.DestroyImmediate(orbNode); activeField.SetValue(null,priorNarrator);
                UnityEngine.Object.DestroyImmediate(pointer); UnityEngine.Object.DestroyImmediate(marker); UnityEngine.Object.DestroyImmediate(material);
            }
        }

        static void PositionRig(Transform driver, Vector3 position)
        {
            var renderer = driver.GetComponentInChildren<SkinnedMeshRenderer>();
            driver.transform.rotation = Quaternion.Euler(72, 15, -20);
            var baked = new Mesh();
            try
            {
                renderer.BakeMesh(baked);
                driver.transform.position += position - renderer.transform.TransformPoint(baked.bounds.center);
            }
            finally { UnityEngine.Object.DestroyImmediate(baked); }
        }

        static void CheckRestSkin(Transform driver)
        {
            var renderer = driver.GetComponentInChildren<SkinnedMeshRenderer>(true);
            var mesh = new Mesh();
            try
            {
                renderer.BakeMesh(mesh);
                if (mesh.vertexCount != renderer.sharedMesh.vertexCount ||
                    mesh.vertices.Concat(mesh.normals).Any(v => !float.IsFinite(v.x) || !float.IsFinite(v.y) || !float.IsFinite(v.z)))
                    throw new InvalidOperationException("The imported hand skin could not be baked.");
                var size = mesh.bounds.size.magnitude;
                if (size < .12f || size > .45f)
                    throw new InvalidOperationException($"Unexpected hand render bounds: {mesh.bounds.size}.");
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
