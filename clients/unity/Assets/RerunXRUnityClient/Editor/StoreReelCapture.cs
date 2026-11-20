#if UNITY_EDITOR
using System;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace RerunXR.Spikes.Editor
{
    [InitializeOnLoad]
    public static class StoreReelCapture
    {
        const string Key = "rerunxr.store.reel";
        const int Width = 2160, Height = 1440, Fps = 30;
        static readonly string[] Sources =
            { "nuscenes", "go2-moving", "ur5-hanoi", "ur5-hanoi", "hocap", "go2-moving", "openneuro-mri", "openneuro-mri", "openneuro-mri" };
        static readonly int[] Frames = { 104, 109, 50, 85, 122, 48, 113, 78, 65 };
        static readonly float[] Angles = { -20, -9, -20, 28, -22, -15, 23, 0, 8 };
        static readonly double[] Fractions = { .37, .67, .43775, .43775, .50, .56, .50, .50, .50 };

        static PreferenceVerificationScope preferences;
        static RenderTexture target;
        static Texture2D pixels;
        static ReviewTrackedHandPose hands;
        static StoreReelInteraction interaction;
        static StoreVehicleOpening opening;
        static StoreArmPortrait armHero;
        static Process encoder;
        static ReviewFrameEncoder queue;
        static Task operation;
        static int shot, lastShot, frame, stage, settled;
        static long? replayStartCursor;
        static long? lastCapturedCursor;
        static int replayAdvances;
        static readonly StringBuilder ReplayEvidence = new StringBuilder();
        static float startingScale, largestScale, initialRadius;
        static Vector3 startingContentOffset;
        static RerunTheme captureTheme;
        static StartupArtwork endArtwork;
        static Vector3 initialCenter;
        static DateTime deadline;
        static WorkspacePresenter owner;
        static string StreetPackage => Environment.GetEnvironmentVariable("RERUN_XR_STORE_STREET_PACKAGE");
        static string Output => Environment.GetEnvironmentVariable("RERUN_XR_STORE_CAPTURE");

        static StoreReelCapture()
        {
            if (SessionState.GetBool(Key, false)) preferences = new PreferenceVerificationScope();
            EditorApplication.update += Poll;
        }

        public static void Run()
        {
            if (string.IsNullOrEmpty(StreetPackage))
                throw new InvalidOperationException("Set RERUN_XR_STORE_STREET_PACKAGE to the cleared street replay package.");
            Directory.CreateDirectory(Output ?? throw new InvalidOperationException("Set RERUN_XR_STORE_CAPTURE."));
            Environment.SetEnvironmentVariable("RERUN_XR_VERIFY_ONBOARDING", "1");
            Environment.SetEnvironmentVariable("RERUN_XR_TOKEN", null);
            Environment.SetEnvironmentVariable("RERUN_XR_CONNECT_CODE", null);
            preferences = new PreferenceVerificationScope();
            EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>().endpoint = "ws://127.0.0.1:1/ws";
            SessionState.SetBool(Key, true);
            EditorApplication.isPlaying = true;
        }

        static void Poll()
        {
            if (!SessionState.GetBool(Key, false) || !EditorApplication.isPlaying) return;
            try { Step(); }
            catch (Exception error) { Finish(error); }
        }

        static void Step()
        {
            if (owner == null)
            {
                var presenter = UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();
                if (presenter?.Onboarding == null || presenter.MapBase == null) return;
                owner = presenter;
                shot = ParseShot("RERUN_XR_STORE_FIRST_SHOT", 1) - 1;
                lastShot = ParseShot("RERUN_XR_STORE_LAST_SHOT", Frames.Length) - 1;
                if (lastShot < shot) throw new InvalidOperationException("Store shot range is reversed.");
                deadline = DateTime.UtcNow.AddMinutes(12);
                foreach (var driver in owner.view.GetComponents<Behaviour>().Where(b => b.GetType().Name.Contains("TrackedPoseDriver")))
                    driver.enabled = false;
                owner.view.transform.SetPositionAndRotation(new Vector3(0, 1.3f, -2), Quaternion.identity);
                owner.view.stereoTargetEye = StereoTargetEyeMask.None;
                owner.view.cullingMask &= ~(1 << NarrativeBackdropFeature.OrbLayer);
                owner.view.aspect = (float)Width / Height;
                owner.GetComponent<TimelinePointerInput>().enabled = false;
                WorkspacePassthrough.CaptureGradient = true;
                Shader.SetGlobalFloat("_StoreReelSkyStrength", 1);
                captureTheme = UnityEngine.Object.Instantiate(owner.theme);
                captureTheme.backgroundBottom = new Color(.25f, .25f, .25f);
                captureTheme.backgroundTop = new Color(.52f, .52f, .52f);
                owner.theme = captureTheme;
                target = new RenderTexture(Width, Height, 24);
                target.Create();
                pixels = new Texture2D(Width, Height, TextureFormat.RGB24, false);
                Time.captureDeltaTime = 1f / Fps;
                PresentationTime.CaptureSeconds = 0;
                PresentationTime.Capturing = true;
                ReviewCaptureClock.Install(() =>
                {
                    if (stage == 4 && (queue == null || !queue.CanAcceptFrame)) return false;
                    PresentationTime.CaptureSeconds += 1.0 / Fps;
                    return true;
                });
                owner.Onboarding.SendMessage("PlaceAnchor");
                owner.Onboarding.RestartForLaunch();
            }
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"Store capture stopped at shot {shot}, stage {stage}.");
            if (!string.IsNullOrEmpty(owner.PresentationError)) throw new InvalidOperationException(owner.PresentationError);
            if (operation != null)
            {
                if (!operation.IsCompleted) return;
                operation.GetAwaiter().GetResult();
                operation = null;
            }
            switch (stage)
            {
                case 0:
                    if (owner.Onboarding.Running) { owner.Onboarding.Skip(); return; }
                    if (owner.Onboarding.Closing) return;
                    if (shot == 0)
                        operation = owner.OpenLocalPackageAsync(StreetPackage, CancellationToken.None, allowDiagnostics: true);
                    else if (owner.ActiveExampleId != Sources[shot] || shot is 7 or 8)
                        operation = owner.OpenBundledRecordingAsync(owner.BundledRecordings.Single(entry => entry.Id == Sources[shot]), CancellationToken.None);
                    stage = 1;
                    break;
                case 1:
                    if (!owner.Ready || !owner.motion.ContentReady) return;
                    owner.CancelOpeningAutoplay();
                    owner.DiscardMenuPlaybackResume();
                    owner.Onboarding.CancelSampleIntroduction();
                    owner.ConnectionWizard.CloseMenu();
                    if (shot == 0)
                    {
                        if (string.IsNullOrEmpty(owner.LocalPackageIdentity))
                            throw new InvalidOperationException("The street take has no bound replay package.");
                        File.WriteAllText(Path.Combine(Output, "street-package-identity.txt"), owner.LocalPackageIdentity + "\n");
                    }
                    else SixRecordingProof.RequireBound(owner, Sources[shot]);
                    operation = owner.Session.SetPlayingAsync(false, CancellationToken.None);
                    stage = 2;
                    break;
                case 2:
                    if (!Settled() || ++settled < 16) return;
                    var timeline = owner.Session.ActiveTimeline;
                    operation = owner.Session.SeekAsync(timeline.name, timeline.Bounds.AtFraction(Fractions[shot]), CancellationToken.None, false);
                    settled = 0;
                    stage = 3;
                    break;
                case 3:
                    if (!Settled() || ++settled < 20) return;
                    replayStartCursor = owner.TimelinePresentedCursor;
                    lastCapturedCursor = null;
                    replayAdvances = 0;
                    ReplayEvidence.Clear();
                    if (shot is 1 or 5)
                    {
                        var map = owner.Session.Scene.Representations.FirstOrDefault(entity =>
                            (string)entity.Parameters["entity_path"] == "/world/prior_map");
                        if (map != null) owner.WorkspacePanels.SetSourceVisible(map.entity_idx, true);
                        var wireBox = owner.Session.Scene.Representations.FirstOrDefault(entity =>
                            (string)entity.Parameters["entity_path"] == "/world/go2/authored_wire_box");
                        if (wireBox != null) owner.WorkspacePanels.SetSourceVisible(wireBox.entity_idx, false);
                    }
                    if (shot == 5)
                    {
                        var spatial = owner.motion.SpatialPresentation;
                        spatial.SetRadiusMultiplier(spatial.RadiusMultiplier * 1.55f);
                        spatial.SetContentScale(spatial.ContentScale * .47f);
                        spatial.ApplyRequested(owner.motion);
                        settled = 0;
                    }
                    if (shot == 0) opening = new StoreVehicleOpening(owner);
                    if (shot == 2) armHero = new StoreArmPortrait(owner);
                    if (shot is 7 or 8)
                    {
                        owner.motion.OpeningHeld = true;
                        settled = 0;
                    }
                    stage = 7;
                    break;
                case 7:
                    if (shot is 7 or 8 && ++settled < 34) return;
                    if (shot == 5 && ++settled < 18) return;
                    if (opening != null && !opening.Ready || armHero != null && !armHero.Ready) return;
                    if (IsReplayShot)
                        operation = owner.Session.SetPlayingAsync(true, CancellationToken.None);
                    stage = 6;
                    break;
                case 6:
                    if (IsReplayShot &&
                        (!owner.TimelinePresentedCursor.HasValue ||
                         owner.TimelinePresentedCursor == replayStartCursor))
                        return;
                    BeginShot();
                    stage = 4;
                    break;
                case 4:
                    if (frame < Frames[shot])
                    {
                        RecordFrame();
                    }
                    else
                    {
                        if (IsReplayShot && replayAdvances < 2)
                            throw new InvalidOperationException($"Shot {shot} lacks advancing presented replay samples.");
                        if (IsReplayShot)
                            File.WriteAllText(Path.Combine(Output, $"shot-{shot + 1:D2}-presented.csv"),
                                "frame,cursor\n" + ReplayEvidence);
                        queue.Complete();
                        stage = 5;
                    }
                    break;
                case 5:
                    queue.ThrowIfFailed();
                    if (!encoder.HasExited) return;
                    if (encoder.ExitCode != 0) throw new IOException($"Encoder failed for shot {shot}.");
                    encoder.Dispose();
                    encoder = null;
                    queue = null;
                    interaction?.Verify();
                    interaction?.Dispose();
                    interaction = null;
                    opening?.Dispose();
                    opening = null;
                    if (shot == 2 && lastShot >= 3)
                    {
                        shot++;
                        frame = replayAdvances = 0;
                        ReplayEvidence.Clear();
                        BeginShot();
                        stage = 4;
                        break;
                    }
                    armHero?.Dispose();
                    armHero = null;
                    hands?.Dispose();
                    hands = null;
                    owner.Manipulator.enabled = true;
                    if (shot++ == lastShot) Finish(null);
                    else { stage = frame = settled = 0; }
                    break;
            }
        }

        static int ParseShot(string variable, int fallback)
        {
            var value = Environment.GetEnvironmentVariable(variable);
            if (string.IsNullOrEmpty(value)) return fallback;
            if (int.TryParse(value, out int number) && number >= 1 && number <= Frames.Length && Frames[number - 1] > 0)
                return number;
            throw new InvalidOperationException($"Invalid shot number in {variable}.");
        }

        static bool IsReplayShot => shot is 0 or 1 or 2 or 3 or 4 or 5;

        static bool Settled() => owner.Ready && !owner.Loading && owner.motion.ContentReady &&
            owner.OpeningComplete && owner.motion.MenuVisibility >= .999f &&
            owner.Session.PresentedRevision == owner.Session.SceneRevision && !owner.depths.PendingDepthBlobIds.Any();

        static void BeginShot()
        {
            Debug.Log($"Store reel shot {shot + 1}: capturing {Frames[shot]} frames.");
            string file = Path.Combine(Output, $"shot-{shot+1:D2}.mp4");
            encoder = new Process
            {
                StartInfo = new ProcessStartInfo("/opt/homebrew/bin/ffmpeg",
                    $"-hide_banner -loglevel error -y -f rawvideo -pixel_format rgb24 -video_size {Width}x{Height} -framerate {Fps} -i pipe:0 -vf vflip -c:v h264_videotoolbox -b:v 18000000 -pix_fmt yuv420p \"{file}\"")
                {
                    UseShellExecute = false, RedirectStandardInput = true
                }
            };
            if (!encoder.Start()) throw new IOException("Could not start the shot encoder.");
            queue = new ReviewFrameEncoder(encoder.StandardInput.BaseStream, Width * Height * 3,
                closeInput: encoder.StandardInput.Close);
            initialRadius = owner.MapBase.WorldRadius;
            initialCenter = owner.MapBase.Center;
            if (shot == 8)
            {
                owner.motion.OpeningHeld = true;
                var root = new GameObject("Store reel startup artwork anchor");
                root.transform.SetParent(owner.view.transform, false);
                root.transform.localPosition = new Vector3(0, .04f, .85f);
                endArtwork = new GameObject("Store reel startup artwork").AddComponent<StartupArtwork>();
                endArtwork.Initialize(root.transform, owner.theme);
            }
            if (shot is 4 or 6 or 7) interaction = new StoreReelInteraction(owner, shot);
            if (shot != 1) return;
            owner.Manipulator.enabled = false;
            owner.Manipulator.SettleScaleTo(owner.Manipulator.ContentScale * .70f);
            startingScale = largestScale = owner.Manipulator.ContentScale;
            startingContentOffset = owner.motion.SpatialPresentation.ContentOffset;
            hands = new ReviewTrackedHandPose(owner);
        }

        static void RecordFrame()
        {
            queue.ThrowIfFailed();
            if (!queue.CanAcceptFrame) return;
            float progress = Mathf.Clamp01(frame / (float)(Frames[shot] - 1));
            var camera = owner.view;
            var center = initialCenter;
            float radius = initialRadius;
            if (shot == 2) armHero?.FramePortrait(frame);
            if (shot == 3 && armHero != null)
                armHero.RevealReplay(frame);
            if (shot == 5)
            {
                var orbit = Quaternion.Euler(0, Mathf.Lerp(-14, -8, progress), 0);
                camera.transform.position = center + orbit * new Vector3(0, radius * 2.08f, -radius * 1.7f);
                camera.transform.LookAt(center - Vector3.up * radius * .19f);
                camera.fieldOfView = 41.5f;
            }
            else if (shot is not (0 or 2) && armHero == null)
            {
                float move = Mathf.SmoothStep(0, 1, progress);
                float direction = shot % 2 == 0 ? -1 : 1;
                float azimuth = Angles[shot] + direction * Mathf.Lerp(-6.5f, 6.5f, move);
                float elevation = (shot == 4 ? 2.1f : shot == 1 ? 1.62f : 1.35f) + .12f * Mathf.Sin(progress * Mathf.PI);
                var offset = Quaternion.Euler(0, azimuth, 0) *
                    new Vector3(0, radius * elevation, -radius * (shot == 1 ? Mathf.Lerp(3.02f, 2.75f, Mathf.InverseLerp(.56f, 1, progress)) : 3.4f));
                camera.transform.position = center + offset;
                float aimHeight = shot switch
                {
                    1 => Mathf.Lerp(-.37f, -.49f, Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.56f, 1, progress))),
                    6 => .65f,
                    _ => .2f
                };
                camera.transform.LookAt(center + Vector3.up * radius * aimHeight);
                camera.fieldOfView = shot switch
                {
                    1 => Mathf.Lerp(42, 39, Mathf.InverseLerp(.55f, 1, progress)),
                    2 or 3 => 33,
                    4 or 5 => 40,
                    _ => 45
                };
            }
            if (shot == 1)
            {
                float gestureProgress = Mathf.Clamp01(frame / 90f);
                float reach = Mathf.Clamp(radius * 1.65f, .64f, .98f);
                var midpoint = camera.transform.position + camera.transform.forward * reach - camera.transform.up * .10f;
                float gather = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(0f, .49f, gestureProgress));
                float halfSpan = Mathf.Lerp(.173f, .19f, gather);
                float travel = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.10f, .53f, gestureProgress));
                midpoint += camera.transform.right * (-.105f * travel) - camera.transform.forward * (.095f * travel);
                if (frame == 0)
                {
                    var preRollSpan = camera.transform.right * .148f;
                    owner.Manipulator.ApplyTrackedHands(midpoint - preRollSpan, true,
                        midpoint + preRollSpan, true, false, center);
                }
                var left = midpoint - camera.transform.right * halfSpan;
                var right = midpoint + camera.transform.right * (halfSpan + .012f * Mathf.Sin(gestureProgress * Mathf.PI))
                    + camera.transform.up * (.018f * Mathf.Sin(gestureProgress * Mathf.PI));
                bool held = gestureProgress < .58f;
                float pinch = 1f - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.55f, .74f, gestureProgress));
                hands.UpdatePair(left, right, camera.transform.forward + camera.transform.up * .14f, pinch,
                    1f - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.62f, .81f, gestureProgress)));
                owner.Manipulator.ApplyTrackedHands(left, held, right, held, false, center);
                largestScale = Mathf.Max(largestScale, owner.Manipulator.ContentScale);
                if (frame == Frames[shot] - 1)
                {
                    if (largestScale < startingScale * 1.08f || largestScale > startingScale * 1.70f)
                        throw new InvalidOperationException($"Two-hand shot did not moderately grow data ({startingScale} → {largestScale}).");
                    var offset = owner.motion.SpatialPresentation.ContentOffset - startingContentOffset;
                    if (offset.magnitude < .04f)
                        throw new InvalidOperationException("Two-hand shot did not translate the Go2 data.");
                    File.WriteAllText(Path.Combine(Output, "translation-proof.txt"), FormattableString.Invariant(
                        $"{offset.x:R} {offset.y:R} {offset.z:R}\n"));
                    File.WriteAllText(Path.Combine(Output, "scale-proof.txt"), FormattableString.Invariant($"{startingScale:R} {largestScale:R}\n"));
                }
            }
            opening?.Tick(frame);
            if (endArtwork != null)
            {
                endArtwork.transform.parent.localRotation = Quaternion.Euler(
                    Mathf.Lerp(-1f, .75f, progress), Mathf.Lerp(-3f, 3f, progress), 0);
                endArtwork.Boot(Mathf.Lerp(.22f, 2.27f, progress));
            }
            interaction?.Frame(camera, progress);
            interaction?.Step(frame);
            if (frame < 0)
            {
                frame++;
                return;
            }
            if (IsReplayShot)
            {
                if (!owner.TimelinePlayingIntent || !owner.TimelinePresentedCursor.HasValue)
                    throw new InvalidOperationException($"Replay stopped during shot {shot}, frame {frame}.");
                long cursor = owner.TimelinePresentedCursor.Value;
                if (lastCapturedCursor.HasValue && cursor < lastCapturedCursor.Value)
                    throw new InvalidOperationException($"Replay wrapped during shot {shot}, frame {frame}.");
                if (lastCapturedCursor.HasValue && cursor > lastCapturedCursor.Value)
                    replayAdvances++;
                lastCapturedCursor = cursor;
                ReplayEvidence.Append(frame.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .AppendLine(cursor.ToString(CultureInfo.InvariantCulture));
            }
            int start = shot switch
            {
                2 or 3 => Frames.Take(shot).Sum() + Frames[5] - 6,
                4 => Frames.Take(4).Sum() + Frames[5] + Frames[6] - 6,
                5 => Frames.Take(2).Sum() - 6,
                6 => Frames.Take(4).Sum() + Frames[5] - 6,
                7 => Frames.Take(shot).Sum() - 24,
                8 => Frames.Take(shot).Sum() - 34,
                1 => Frames[0] - 6,
                _ => Frames.Take(shot).Sum()
            };
            Shader.SetGlobalFloat("_StoreReelSkyTime", (start + frame) / (float)Fps);
            var previous = camera.targetTexture;
            var active = RenderTexture.active;
            var mapRoot = owner.MapBase.gameObject;
            bool hideWorkspace = shot is 7 or 8;
            var workspacePanels = hideWorkspace || shot is 1 or 5
                ? PanelWindowController.Windows.Where(window => !window.Standalone && window.Target != null)
                    .Select(window => window.Target.GetComponent<Canvas>())
                    .Where(canvas => canvas != null && canvas.enabled).Distinct().ToArray()
                : Array.Empty<Canvas>();
            var timelineCanvas = shot == 1 ? owner.Timeline.GetComponent<Canvas>() : null;
            bool timelineWasEnabled = timelineCanvas != null && timelineCanvas.enabled;
            try
            {
                Canvas.ForceUpdateCanvases();
                camera.targetTexture = target;
                owner.RenderForReview();
                if (shot == 1)
                {
                    owner.GetComponent<WristTimeline>()?.HideImmediately();
                    foreach (var panel in workspacePanels) panel.enabled = false;
                    owner.RenderCircleTimelineForReview();
                    Canvas.ForceUpdateCanvases();
                }
                if (shot == 5)
                {
                    owner.GetComponent<WristTimeline>()?.HideImmediately();
                    foreach (var panel in workspacePanels) panel.enabled = false;
                }
                hands?.Draw();
                interaction?.Draw();
                if (shot == 7 && frame >= 55)
                {
                    var menu = owner.ConnectionWizard.gameObject;
                    var opacity = menu.GetComponent<CanvasGroup>() ?? menu.AddComponent<CanvasGroup>();
                    opacity.alpha = 1f - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(55, 72, frame));
                }
                if (hideWorkspace)
                {
                    foreach (var panel in workspacePanels) panel.enabled = false;
                    mapRoot.SetActive(false);
                    Canvas.ForceUpdateCanvases();
                }
                foreach (var annotation in UnityEngine.Object.FindObjectsByType<FeatureAnnotation>(
                    FindObjectsSortMode.None))
                    annotation.enabled = false;
                camera.Render();
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
                pixels.Apply();
                if (!queue.TryEnqueue(frame, pixels.GetRawTextureData<byte>().ToArray()))
                    throw new IOException("Encoder lost an admitted frame.");
                frame++;
            }
            finally
            {
                if (hideWorkspace) mapRoot.SetActive(true);
                foreach (var panel in workspacePanels) panel.enabled = true;
                if (timelineCanvas != null) timelineCanvas.enabled = timelineWasEnabled;
                camera.targetTexture = previous;
                RenderTexture.active = active;
            }
        }

        static void Finish(Exception error)
        {
            SessionState.SetBool(Key, false);
            Time.captureDeltaTime = 0;
            ReviewCaptureClock.Uninstall();
            PresentationTime.Capturing = false;
            WorkspacePassthrough.CaptureGradient = false;
            Shader.SetGlobalFloat("_StoreReelSkyStrength", 0);
            if (encoder != null)
            {
                if (!encoder.HasExited) encoder.Kill();
                encoder.Dispose();
            }
            hands?.Dispose();
            interaction?.Dispose();
            opening?.Dispose();
            armHero?.Dispose();
            preferences?.Dispose();
            if (error == null) Debug.Log("RERUN_XR_STORE_REEL_CAPTURE_PASS");
            else Debug.LogException(error);
            EditorApplication.Exit(error == null ? 0 : 1);
        }
    }
}
#endif
