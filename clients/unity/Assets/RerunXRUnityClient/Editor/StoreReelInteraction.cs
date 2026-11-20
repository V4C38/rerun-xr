#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using System.Reflection;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Stages the film's single-hand gestures without bypassing production input.</summary>
    internal sealed class StoreReelInteraction : IDisposable
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        readonly WorkspacePresenter owner;
        readonly TimelinePointerInput input;
        readonly ReviewTrackedHandPose hand;
        readonly int shot;
        readonly TensorPanelRenderer slice;
        readonly MotionSystem mriPanelMotion;
        readonly long initialLayer;
        readonly int mriDimension;
        readonly SceneEntity volume;
        Vector3 mriCameraPosition;
        Vector3 mriCameraPivot;
        Material mriAxialDisplayMaterial;
        Vector2 mriAxialDisplayImageSize;
        string mriRegionView;
        GameObject mriRegionSurface;
        Mesh mriRegionMesh;
        Material mriRegionMaterial;
        FeatureAnnotation mriRegionPoint;
        bool offeredMriRegion;
        float mriPanelDepth;
        (MotionSystem Motion, Vector3 Position, Quaternion Rotation, float Scale)[] mriPanelPoses;
        Quaternion mriCameraRotation;
        bool mriFramed;
        MeshRenderer mriForegroundRim;
        bool mriForegroundRimWasHidden;
        readonly Canvas[] hiddenMriCanvases;
        readonly TensorPanelRenderer mriAxialDisplay;
        readonly Transform[] mriHiddenRailGraphics;
        readonly Vector3[] mriRailGraphicScales;
        readonly Vector3 tabletopCenter;
        readonly float tabletopScale;
        readonly float tabletopRadius;
        float tabletopPeak;
        bool wasPinching, capturedSlice;
        static readonly FieldInfo CarouselIndex = typeof(RerunXR.Presentation.Connectivity.ConnectWizard)
            .GetField("carouselIndex", Private);

        internal StoreReelInteraction(WorkspacePresenter owner, int shot)
        {
            this.owner = owner;
            this.shot = shot;
            input = owner.GetComponent<TimelinePointerInput>();
            input.CancelCapturedInput();

            if (shot is 4 or 5)
            {
                tabletopCenter = owner.MapBase.Center;
                tabletopScale = owner.Manipulator.ContentScale;
                tabletopRadius = tabletopPeak = owner.motion.SpatialPresentation.RadiusMultiplier;
                owner.Manipulator.enabled = false;
            }
            if (shot == 6)
            {
                volume = owner.Session.Scene.Representations.First(entity => entity.kind == "volume");
                var matrix = VolumeMatrix();
                var vertical = new[] { matrix.m12, matrix.m11, matrix.m10 };
                mriDimension = Enumerable.Range(0, 3).OrderByDescending(axis => Mathf.Abs(vertical[axis])).First();
                Require(vertical[mriDimension] > 0 &&
                    vertical.Where((_, axis) => axis != mriDimension).All(value =>
                        Mathf.Abs(value) < vertical[mriDimension] * .27f),
                    "MRI source has no upward anatomical slice axis");
                slice = owner.TensorPanels.FirstOrDefault(panel => panel.LayerCount > 1 &&
                    panel.Entity.entity_idx == volume.entity_idx &&
                    (int)panel.Parameters.Selection["sliders"][0] == mriDimension);
                Require(slice != null, "MRI has no axial slice control");
                mriPanelMotion = slice.GetComponent<MotionSystem>();
                Require(mriPanelMotion != null, "MRI slice is missing panel motion");
                mriAxialDisplay = owner.TensorPanels.Where(panel => panel != slice &&
                    panel.Entity?.entity_idx == volume.entity_idx && panel.GetComponent<MotionSystem>() != null)
                    .OrderBy(panel => panel.ViewId).FirstOrDefault();
                Require(mriAxialDisplay != null, "MRI has no secondary panel for the live axial image");
                mriAxialDisplayMaterial = mriAxialDisplay.Pixels.material;
                mriAxialDisplayImageSize = mriAxialDisplay.Pixels.rectTransform.sizeDelta;
                mriAxialDisplay.Pixels.material = slice.Material;
                hiddenMriCanvases = PanelWindowController.Windows.Where(window => !window.Standalone &&
                    window.Target != null && window.Target != slice.transform &&
                    window.Target != mriAxialDisplay.transform)
                    .Select(window => window.Target.GetComponent<Canvas>())
                    .Where(canvas => canvas != null && canvas.enabled).ToArray();
                mriHiddenRailGraphics = slice.GetComponentsInChildren<UnityEngine.UI.Graphic>(true)
                    .Select(graphic => graphic.transform).Distinct()
                    .Where(graphic => graphic != slice.transform &&
                        graphic.name is not ("Slice slider" or "Slice progress" or "Slice thumb"))
                    .ToArray();
                mriRailGraphicScales = mriHiddenRailGraphics.Select(graphic => graphic.localScale).ToArray();
                const float start = .86f;
                initialLayer = (long)Math.Round(start * (slice.LayerCount - 1));
                slice.SelectLayer(start);
            }
            if (shot == 7)
            {
                CarouselIndex.SetValue(owner.ConnectionWizard, 0);
                owner.ShowMainMenu();
            }
            hand = new ReviewTrackedHandPose(owner);
        }

        internal void Frame(Camera camera, float progress = 0)
        {
            if (shot is 4 or 5)
            {
                var center = tabletopCenter + Vector3.up * (owner.MapBase.WorldRadius * 1.06f);
                var pose = camera.transform;
                pose.position -= pose.forward * .40f;
                pose.LookAt(center);
                camera.fieldOfView = 61;
                return;
            }
            if (shot == 6)
            {
                foreach (var canvas in hiddenMriCanvases)
                    if (canvas != null) canvas.enabled = false;
                var pose = camera.transform;
                camera.fieldOfView = 54;
                if (!mriFramed)
                {
                    var matrix = VolumeMatrix();
                    var center = matrix.MultiplyPoint3x4(Vector3.one * .5f);
                    float height = Mathf.Abs(matrix.m10) + Mathf.Abs(matrix.m11) + Mathf.Abs(matrix.m12);
                    var azimuth = Vector3.ProjectOnPlane(pose.position - center, Vector3.up).normalized;
                    var viewpoint = (azimuth + Vector3.up * .33f).normalized;
                    float distance = height * 1.96f;
                    pose.position = center + viewpoint * distance;
                    pose.LookAt(center);
                    mriCameraPivot = center - Vector3.up * (height * .16f) + pose.right * (height * .12f);
                    pose.LookAt(mriCameraPivot);
                    mriCameraPosition = pose.position;
                    mriCameraRotation = pose.rotation;

                    // Retain the workspace disk and rear handles. The nearest
                    // handle crosses the standalone axial rail at this angle.
                    mriForegroundRim = owner.MapBase.GetComponentsInChildren<MeshRenderer>()
                        .Where(renderer => renderer.gameObject.name.StartsWith("Rotate segment ", StringComparison.Ordinal))
                        .OrderBy(renderer => Vector3.Dot(renderer.bounds.center - pose.position, pose.forward))
                        .FirstOrDefault();
                    if (mriForegroundRim != null)
                    {
                        mriForegroundRimWasHidden = mriForegroundRim.forceRenderingOff;
                        mriForegroundRim.forceRenderingOff = true;
                    }

                    mriPanelDepth = distance * .92f;
                    mriPanelPoses = new[]
                    {
                        MriPanelPose(camera, mriPanelMotion, new Vector2(.5f, .145f), .36f,
                            TensorPanelRenderer.SliceRect, mriPanelDepth,
                            camera.transform.rotation * Quaternion.Euler(13, 4, 0)),
                        MriPanelPose(camera, mriAxialDisplay.GetComponent<MotionSystem>(),
                            new Vector2(.755f, .57f), .31f, TensorPanelRenderer.PanelRect, distance * 1.46f,
                            lookToward: owner.MapBase.Center)
                    };
                    mriFramed = true;
                }
                var cameraOffset = mriCameraPosition - mriCameraPivot;
                var cameraArc = Quaternion.AngleAxis(Mathf.Lerp(-2.5f, 3.5f, progress), Vector3.up)
                    * Quaternion.AngleAxis(Mathf.Lerp(.8f, -1.0f, progress), mriCameraRotation * Vector3.right);
                pose.position = mriCameraPivot + cameraArc * cameraOffset;
                pose.LookAt(mriCameraPivot);
                camera.fieldOfView = Mathf.Lerp(54, 52, Mathf.SmoothStep(0, 1, progress));
                foreach (var graphic in mriHiddenRailGraphics)
                    if (graphic != null) graphic.localScale = Vector3.zero;
                mriAxialDisplay.Pixels.rectTransform.sizeDelta = slice.Pixels.rectTransform.sizeDelta;
                foreach (var panel in mriPanelPoses)
                    panel.Motion.SnapPose(panel.Position, panel.Rotation, panel.Scale, true);
                return;
            }
            if (shot != 7) return;
            var menu = owner.ConnectionWizard.transform;
            var menuRect = menu.GetComponent<RectTransform>();
            float menuWidth = menuRect.rect.width * menu.lossyScale.x;
            if (menuWidth < .02f) return;
            camera.fieldOfView = 39;
            float menuHeight = menuRect.rect.height * menu.lossyScale.y;
            float fit = Mathf.Max(menuWidth / camera.aspect, menuHeight);
            float menuDistance = Mathf.Max(.62f, fit / (2 * .84f * Mathf.Tan(camera.fieldOfView * .5f * Mathf.Deg2Rad)));
            var target = menu.TransformPoint(menuRect.rect.center);
            var orbit = Quaternion.AngleAxis(Mathf.Lerp(-4, 4, progress), menu.up);
            camera.transform.position = target - orbit * menu.forward * menuDistance
                + menu.up * (.025f * Mathf.Sin(progress * Mathf.PI));
            camera.transform.LookAt(target, menu.up);
        }

        static (MotionSystem Motion, Vector3 Position, Quaternion Rotation, float Scale) MriPanelPose(
            Camera camera, MotionSystem motion, Vector2 viewport, float width, Rect localBounds,
            float depth, Quaternion rotation = default, Vector3? lookToward = null)
        {
            float frameWidth = 2 * depth * Mathf.Tan(camera.fieldOfView * .5f * Mathf.Deg2Rad) * camera.aspect;
            float worldScale = frameWidth * width / localBounds.width;
            var panelCenter = camera.ViewportToWorldPoint(new Vector3(viewport.x, viewport.y, depth));
            if (lookToward.HasValue)
            {
                // World-space UI presents on its local negative Z side.
                var outward = Vector3.ProjectOnPlane(panelCenter - lookToward.Value, Vector3.up);
                rotation = Quaternion.LookRotation(outward.normalized, Vector3.up);
            }
            var localCenter = new Vector3(localBounds.center.x, localBounds.center.y, 0);
            var position = panelCenter - rotation * localCenter * worldScale;
            return (motion, position, rotation, worldScale / motion.transform.parent.lossyScale.x);
        }

        Matrix4x4 VolumeMatrix() => owner.points.SceneMatrixFor(volume.view_id) *
            VolumeRenderer.Matrix(VolumeParameters.Read(volume.Parameters).world_from_volume);

        internal void Step(int frame)
        {
            switch (shot)
            {
                case 4:
                case 5:
                    ScaleTabletop(frame - 31);
                    break;
                case 6:
                    var fraction = (float)initialLayer / (slice.LayerCount - 1);
                    float current = Mathf.Lerp(fraction, .41f, Mathf.SmoothStep(0, 1, Mathf.InverseLerp(22, 78, frame)));
                    var bounds = TensorPanelRenderer.SliceRect;
                    float x = bounds.x + 10 + (bounds.width - 20) * current;
                    Aim(slice.transform, new Vector2(x, bounds.center.y), frame, 1, 17, 86);
                    capturedSlice |= slice.Captured;
                    if (capturedSlice && initialLayer - slice.LayerIndex >= 12 && !offeredMriRegion)
                    {
                        Debug.Log($"Store MRI region first shown at frame {frame}, after slice {initialLayer} → {slice.LayerIndex}.");
                        AddMriRegion();
                    }
                    if (frame is 33 or 59 or 93 or 128)
                        Debug.Log($"Store MRI action frame {frame}: axis={mriDimension} held={wasPinching} " +
                            $"captured={slice.Captured} layer={slice.LayerIndex} initial={initialLayer}");
                    break;
                case 7:
                    ScrollExamples(frame);
                    break;
            }
        }

        void AddMriRegion()
        {
            offeredMriRegion = true;
            var path = Environment.GetEnvironmentVariable("RERUN_XR_STORE_MRI_REGION");
            if (string.IsNullOrWhiteSpace(path)) return;
            var geometry = JObject.Parse(File.ReadAllText(path));
            Require((string)geometry["package"] == owner.LocalPackageIdentity,
                "MRI annotation was prepared for a different recording package");
            string name = (string)geometry["name"];
            if (geometry["point"] is JArray location)
            {
                var sourcePoint = new Vector3((float)location[0], (float)location[1], (float)location[2]);
                Vector3 WorldPoint() => owner.points.SceneMatrixFor(volume.view_id).MultiplyPoint3x4(sourcePoint);
                var node = new GameObject("MRI region label");
                node.transform.SetParent(owner.transform, false);
                mriRegionPoint = node.AddComponent<FeatureAnnotation>();
                mriRegionPoint.NarrateOnPresentation = false;
                mriRegionPoint.VisualScale = .66f;
                if (geometry["selected_voxel_canonical_ras"] is JArray voxel)
                {
                    int axialIndex = (int)voxel[2 - mriDimension];
                    mriRegionPoint.VisibilityConstraint = () => slice.LayerIndex >= axialIndex;
                }
                mriRegionPoint.Initialize(owner.view, owner.theme, name, "", WorldPoint,
                    mriPanelDepth * .023f, () =>
                    {
                        var camera = owner.view;
                        var point = WorldPoint();
                        float depth = camera.WorldToViewportPoint(point).z;
                        return camera.ViewportToWorldPoint(new Vector3(.60f, .82f, depth)) - point;
                    });
                mriRegionPoint.SetAccent(new Color32(255, 184, 82, 255));
                mriRegionPoint.Show();
                return;
            }
            var points = ((JArray)geometry["vertices"]).Select(v =>
                new Vector3((float)v[0], (float)v[1], (float)v[2])).ToArray();
            var indices = ((JArray)geometry["triangles"]).SelectMany(t => t.Values<int>()).ToArray();
            const string regionReference = "store-mri-anatomy";
            Require(owner.ShowAssistantRegion(regionReference, volume.entity_idx, points,
                indices, new Color32(255, 184, 82, 255), out mriRegionView, name),
                "MRI anatomy surface could not be shown");
            var region = owner.GetComponentsInChildren<AssistantRegionRenderer>()
                .FirstOrDefault(renderer => renderer.RegionRef == regionReference);
            if (region?.Annotation != null)
            {
                region.enabled = false;
                region.Annotation.VisualScale = .72f;
                region.Annotation.NarrateOnPresentation = false;
            }
            var matrix = owner.points.SceneMatrixFor(volume.view_id);
            mriRegionMesh = new Mesh
            {
                name = "Traced cerebral region",
                vertices = points.Select(matrix.MultiplyPoint3x4).ToArray(),
                triangles = indices
            };
            mriRegionMesh.RecalculateNormals();
            var light = new Vector3(-.4f, .8f, -.45f).normalized;
            var t1Signal = geometry["t1_surface_signal"] as JArray;
            Require(t1Signal == null || t1Signal.Count == points.Length,
                "MRI surface intensity does not match its geometry");
            mriRegionMesh.colors = mriRegionMesh.normals.Select((normal, index) =>
            {
                float lit = .44f + .56f * Mathf.Abs(Vector3.Dot(normal, light));
                float intensity = t1Signal == null ? .65f : Mathf.Clamp01((float)t1Signal[index]);
                float shade = lit * Mathf.Lerp(.55f, 1f, intensity);
                return new Color(shade, shade * Mathf.Lerp(.86f, 1f, intensity), shade, Mathf.Lerp(.75f, 1f, intensity));
            }).ToArray();
            mriRegionMesh.RecalculateBounds();
            mriRegionMaterial = new Material(Resources.Load<Shader>("TutorialLine")) { renderQueue = 4020 };
            mriRegionMaterial.SetColor("_Color", new Color(1f, .55f, .18f, .32f));
            mriRegionSurface = new GameObject("Store reel persistent cerebral surface", typeof(MeshFilter), typeof(MeshRenderer));
            mriRegionSurface.GetComponent<MeshFilter>().sharedMesh = mriRegionMesh;
            mriRegionSurface.GetComponent<MeshRenderer>().sharedMaterial = mriRegionMaterial;
        }

        void ScaleTabletop(int frame)
        {
            if (frame < 4 || frame >= 63)
            {
                hand.Hide();
                return;
            }
            var view = owner.view.transform;
            var midpoint = view.position + view.forward * .61f - view.up * .13f;
            float spread = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(22, 43, frame));
            float width = Mathf.Lerp(.112f, .274f, spread);
            float approach = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(4, 18, frame));
            float withdraw = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(50, 63, frame));
            midpoint -= view.up * ((1 - approach) * .16f + withdraw * .18f);
            float pinch = Mathf.InverseLerp(14, 20, frame) * (1 - Mathf.InverseLerp(47, 54, frame));
            float otherPinch = Mathf.InverseLerp(17, 23, frame) * (1 - Mathf.InverseLerp(49, 57, frame));
            var left = midpoint - view.right * width;
            var right = midpoint + view.right * width + view.up * (.016f * spread);
            hand.UpdatePair(left, right, view.forward, pinch, otherPinch);
            var radial = Vector3.ProjectOnPlane(view.position - tabletopCenter, Vector3.up).normalized;
            var edge = tabletopCenter + radial * owner.MapBase.WorldRadius;
            owner.Manipulator.ApplyTrackedHands(left, frame is >= 20 and < 47,
                right, frame is >= 23 and < 49, true, edge);
            var spatial = owner.motion.SpatialPresentation;
            tabletopPeak = Mathf.Max(tabletopPeak, spatial.RadiusMultiplier);
            owner.Manipulator.SettleScaleTo(tabletopScale * spatial.RadiusMultiplier / tabletopRadius);
        }

        void ScrollExamples(int frame)
        {
            var wizard = owner.ConnectionWizard;
            if (frame == 55)
            {
                owner.motion.OpeningHeld = true;
                wizard.CloseMenu();
                return;
            }
            if (frame != 25) return;
            var type = wizard.GetType();
            float offset = (float)type.GetField("carouselOffset", Private).GetValue(wizard);
            type.GetField("carouselFrom", Private).SetValue(wizard, offset);
            type.GetField("carouselStarted", Private).SetValue(wizard, PresentationTime.Now);
            CarouselIndex.SetValue(wizard, 1);
        }

        void Aim(Transform surface, Vector2 local, int frame, int enter, int press, int release)
        {
            var camera = owner.view.transform;
            if (frame < enter)
            {
                hand.Hide();
                return;
            }
            var target = surface.TransformPoint(local);
            float arrival = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(enter, press - 11, frame));
            var fingertip = target - surface.forward * .014f;
            var direction = (surface.forward + camera.up * 1.05f + camera.right * .08f).normalized;
            fingertip -= camera.up * ((1 - arrival) * .11f);
            if (frame >= release + 4)
                fingertip -= camera.up * (.09f * Mathf.InverseLerp(release + 4, release + 18, frame));
            var pinch = Mathf.InverseLerp(press - 3, press, frame) *
                (1 - Mathf.InverseLerp(release, release + 3, frame));
            hand.Update(fingertip, direction, pinch);
            // Target the native capture control explicitly so a wrist or panel
            // affordance cannot steal the gesture as the film camera orbits.
            var ray = new Ray(target - surface.forward * .14f, surface.forward);
            bool pinching = input.IsPinching(hand.Hand, wasPinching);
            slice.Pointer(ray, pinching && !wasPinching, pinching);
            wasPinching = pinching;
        }

        internal void Draw()
        {
            if (shot is 4 or 5 or 6) owner.GetComponent<WristTimeline>()?.HideImmediately();
            hand.Draw();
        }

        internal void Verify()
        {
            if (shot is 4 or 5)
            {
                float radiusRatio = tabletopPeak / tabletopRadius;
                float dataRatio = owner.motion.SpatialPresentation.PresentedContentScale / tabletopScale;
                Require(radiusRatio > 1.25f && Mathf.Abs(radiusRatio - dataRatio) < .04f,
                    $"circle and content scales diverged ({radiusRatio:F2}× versus {dataRatio:F2}×)");
                Debug.Log($"Store tabletop visible expansion: circle {radiusRatio:F2}×, data {dataRatio:F2}×.");
            }
            if (shot == 6)
            {
                Require(capturedSlice && !slice.Captured && initialLayer - slice.LayerIndex >= 12,
                    "tracked drag did not move and release the downward MRI slice");
                Require(owner.VolumeSourceCuts(slice.Entity.Key).Length > 0,
                    "MRI drag did not activate a 3D volume cut");
            }
            if (shot == 7)
                Require(owner.ConnectionWizard.Page == "home" && !owner.ConnectionWizard.PresentationOpen &&
                    (int)CarouselIndex.GetValue(owner.ConnectionWizard) == 1,
                    "the main menu carousel did not advance once to the right");
        }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Store reel: " + message);
        }

        public void Dispose()
        {
            input.CancelCapturedInput();
            hand.Dispose();
            if (mriForegroundRim != null) mriForegroundRim.forceRenderingOff = mriForegroundRimWasHidden;
            if (mriAxialDisplayMaterial != null)
            {
                mriAxialDisplay.Pixels.material = mriAxialDisplayMaterial;
                mriAxialDisplay.Pixels.rectTransform.sizeDelta = mriAxialDisplayImageSize;
            }
            if (mriRegionView != null) owner.RemoveAssistantRegion(mriRegionView);
            if (mriRegionSurface != null) UnityEngine.Object.Destroy(mriRegionSurface);
            if (mriRegionMesh != null) UnityEngine.Object.Destroy(mriRegionMesh);
            if (mriRegionMaterial != null) UnityEngine.Object.Destroy(mriRegionMaterial);
            if (mriRegionPoint != null) UnityEngine.Object.Destroy(mriRegionPoint.gameObject);
            if (shot is 4 or 5) owner.Manipulator.enabled = true;
            if (mriHiddenRailGraphics != null)
                for (int i = 0; i < mriHiddenRailGraphics.Length; i++)
                    if (mriHiddenRailGraphics[i] != null)
                        mriHiddenRailGraphics[i].localScale = mriRailGraphicScales[i];
            if (hiddenMriCanvases != null)
                foreach (var canvas in hiddenMriCanvases)
                    if (canvas != null) canvas.enabled = true;
        }
    }
}
#endif
