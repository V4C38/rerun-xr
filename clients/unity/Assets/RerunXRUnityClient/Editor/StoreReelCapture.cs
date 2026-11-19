#if UNITY_EDITOR
using System;
using System.Diagnostics;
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
        const int Width = 1920, Height = 1080, Fps = 30;
        static readonly string[] Sources =
            { "go2-moving", "go2-moving", "ur5-hanoi", "hocap", "openneuro-mri", "go2-moving", "go2-moving" };
        static readonly int[] Frames = { 150, 120, 90, 90, 90, 120, 75 };
        static readonly float[] Angles = { 0, -22, 16, -15, 23, 33, 0 };
        static readonly double[] Fractions = { .38, .52, .42, .50, .50, .72, .72 };

        static PreferenceVerificationScope preferences;
        static RenderTexture target;
        static Texture2D pixels;
        static ReviewTrackedHandPose hands;
        static Process encoder;
        static ReviewFrameEncoder queue;
        static Task operation;
        static int shot, frame, stage, settled;
        static float startingScale, largestScale;
        static DateTime deadline;
        static WorkspacePresenter owner;
        static string Output => Environment.GetEnvironmentVariable("RERUN_XR_STORE_CAPTURE");

        static StoreReelCapture()
        {
            if (SessionState.GetBool(Key, false)) preferences = new PreferenceVerificationScope();
            EditorApplication.update += Poll;
        }

        public static void Run()
        {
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
                deadline = DateTime.UtcNow.AddMinutes(12);
                foreach (var driver in owner.view.GetComponents<Behaviour>().Where(b => b.GetType().Name.Contains("TrackedPoseDriver")))
                    driver.enabled = false;
                owner.view.transform.SetPositionAndRotation(new Vector3(0, 1.3f, -2), Quaternion.identity);
                owner.view.stereoTargetEye = StereoTargetEyeMask.None;
                owner.view.aspect = (float)Width / Height;
                owner.GetComponent<TimelinePointerInput>().enabled = false;
                WorkspacePassthrough.CaptureGradient = true;
                target = new RenderTexture(Width, Height, 24);
                target.Create();
                pixels = new Texture2D(Width, Height, TextureFormat.RGB24, false);
                Time.captureDeltaTime = 1f / Fps;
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
                    if (owner.ActiveExampleId != Sources[shot])
                        operation = owner.OpenBundledRecordingAsync(owner.BundledRecordings.Single(entry => entry.Id == Sources[shot]), CancellationToken.None);
                    stage = 1;
                    break;
                case 1:
                    if (!owner.Ready || !owner.motion.ContentReady) return;
                    owner.CancelOpeningAutoplay();
                    owner.DiscardMenuPlaybackResume();
                    owner.Onboarding.CancelSampleIntroduction();
                    owner.ConnectionWizard.CloseMenu();
                    SixRecordingProof.RequireBound(owner, Sources[shot]);
                    operation = owner.Session.SetPlayingAsync(false, CancellationToken.None);
                    stage = 2;
                    break;
                case 2:
                    if (!Settled() || ++settled < 16) return;
                    if (shot == 6)
                    {
                        BeginShot();
                        stage = 4;
                        break;
                    }
                    var timeline = owner.Session.ActiveTimeline;
                    operation = owner.Session.SeekAsync(timeline.name, timeline.Bounds.AtFraction(Fractions[shot]), CancellationToken.None, false);
                    settled = 0;
                    stage = 3;
                    break;
                case 3:
                    if (!Settled() || ++settled < 20) return;
                    if (shot == 5)
                    {
                        var prior = owner.Session.Scene.Representations.First(entity =>
                            (string)entity.Parameters["entity_path"] == "/world/prior_map");
                        owner.WorkspacePanels.SetSourceVisible(prior.entity_idx, true);
                    }
                    BeginShot();
                    if (shot > 0 && shot < 5 && shot != 4)
                        operation = owner.Session.SetPlayingAsync(true, CancellationToken.None);
                    stage = 4;
                    break;
                case 4:
                    if (frame < Frames[shot]) RecordFrame();
                    else { queue.Complete(); stage = 5; }
                    break;
                case 5:
                    queue.ThrowIfFailed();
                    if (!encoder.HasExited) return;
                    if (encoder.ExitCode != 0) throw new IOException($"Encoder failed for shot {shot}.");
                    encoder.Dispose();
                    encoder = null;
                    queue = null;
                    hands?.Dispose();
                    hands = null;
                    owner.Manipulator.enabled = true;
                    if (++shot == Frames.Length) Finish(null);
                    else { stage = frame = settled = 0; }
                    break;
            }
        }

        static bool Settled() => owner.Ready && !owner.Loading && owner.motion.ContentReady &&
            owner.OpeningComplete && owner.motion.MenuVisibility >= .999f &&
            owner.Session.PresentedRevision == owner.Session.SceneRevision && !owner.depths.PendingDepthBlobIds.Any();

        static void BeginShot()
        {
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
            if (shot != 0) return;
            owner.Manipulator.enabled = false;
            startingScale = largestScale = owner.Manipulator.ContentScale;
            hands = new ReviewTrackedHandPose(owner);
        }

        static void RecordFrame()
        {
            queue.ThrowIfFailed();
            if (!queue.CanAcceptFrame) return;
            float progress = frame / (float)(Frames[shot] - 1);
            var camera = owner.view;
            var center = owner.MapBase.Center;
            float radius = owner.MapBase.WorldRadius;
            float azimuth = Angles[shot] + Mathf.Lerp(-3, 3, progress);
            var offset = Quaternion.Euler(0, azimuth, 0) * new Vector3(0, radius * 2.25f, -radius * 3.3f);
            camera.transform.position = center + offset;
            float elevation = shot == 1 ? 1.0f : shot == 4 ? .72f : .18f;
            camera.transform.LookAt(center + Vector3.up * radius * elevation);
            camera.fieldOfView = shot == 0 ? 48 : shot == 1 ? 55 : shot == 2 || shot == 3 ? 33 : 45;
            camera.transform.position += camera.transform.right * (shot == 6 ? radius * .55f : 0);
            if (shot == 0)
            {
                float reach = Mathf.Clamp(radius * 1.5f, .52f, .95f);
                var midpoint = camera.transform.position + camera.transform.forward * reach - camera.transform.up * .10f;
                float halfSpan = Mathf.Lerp(.075f, .226f, Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.23f, .78f, progress)));
                var left = midpoint - camera.transform.right * halfSpan;
                var right = midpoint + camera.transform.right * halfSpan;
                float pinch = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.06f, .20f, progress)) *
                    (1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.82f, .96f, progress)));
                hands.UpdatePair(left, right, camera.transform.forward + camera.transform.up * .14f, pinch);
                bool held = progress >= .21f && progress < .87f;
                owner.Manipulator.ApplyTrackedHands(left, held, right, held, false, center);
                largestScale = Mathf.Max(largestScale, owner.Manipulator.ContentScale);
                if (frame == Frames[shot] - 1)
                {
                    if (largestScale < startingScale * 1.20f)
                        throw new InvalidOperationException($"Two-hand shot did not scale data ({startingScale} → {largestScale}).");
                    File.WriteAllText(Path.Combine(Output, "scale-proof.txt"), FormattableString.Invariant($"{startingScale:R} {largestScale:R}\n"));
                }
            }
            if (shot == 4 && owner.TensorPanels.FirstOrDefault() is TensorPanelRenderer layer)
                layer.SelectLayer(Mathf.Lerp(.87f, .42f, progress));
            var previous = camera.targetTexture;
            var active = RenderTexture.active;
            var panels = shot == 1 ? Array.Empty<Canvas>() :
                owner.GetComponentsInChildren<Canvas>().Where(canvas => canvas.enabled).ToArray();
            try
            {
                foreach (var panel in panels) panel.enabled = false;
                Canvas.ForceUpdateCanvases();
                camera.targetTexture = target;
                owner.RenderForReview();
                hands?.Draw();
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
                foreach (var panel in panels) panel.enabled = true;
                camera.targetTexture = previous;
                RenderTexture.active = active;
            }
        }

        static void Finish(Exception error)
        {
            SessionState.SetBool(Key, false);
            Time.captureDeltaTime = 0;
            WorkspacePassthrough.CaptureGradient = false;
            if (encoder != null)
            {
                if (!encoder.HasExited) encoder.Kill();
                encoder.Dispose();
            }
            hands?.Dispose();
            preferences?.Dispose();
            if (error == null) Debug.Log("RERUN_XR_STORE_REEL_CAPTURE_PASS");
            else Debug.LogException(error);
            EditorApplication.Exit(error == null ? 0 : 1);
        }
    }
}
#endif
