using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    [InitializeOnLoad]
    public static class HandDepthInterpolationVerification
    {
        const string Active = "rerunxr.hand-depth-comparison";
        static Task comparison;
        static double step = 1d / 30;
        static string Output => Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"), "hand-depth-interpolation");

        static HandDepthInterpolationVerification() => EditorApplication.update += Update;

        public static void Run()
        {
            Directory.CreateDirectory(Output);
            Environment.SetEnvironmentVariable("RERUN_XR_CONNECT_CODE", null);
            EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            var presenter = UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();
            presenter.endpoint = "ws://127.0.0.1:1/ws";
            VerificationRenderPump.Install(presenter);
            SessionState.SetBool(Active, true);
            EditorApplication.isPlaying = true;
        }

        static void Update()
        {
            if (!SessionState.GetBool(Active, false) || !EditorApplication.isPlaying) return;
            try
            {
                var presenter = UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();
                if (presenter == null || presenter.BundledRecordings.Count == 0) return;
                PresentationTime.Capturing = true;
                PresentationTime.CaptureFrameDeltaTime = 1f / 60;
                if (presenter.Session?.LocalBuffering != true) PresentationTime.CaptureSeconds += step;
                comparison ??= Compare(presenter);
                if (!comparison.IsCompleted) return;
                comparison.GetAwaiter().GetResult();
                Finish(0);
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                Finish(1);
            }
        }

        static void Finish(int code)
        {
            PresentationTime.Capturing = false;
            SessionState.SetBool(Active, false);
            EditorApplication.Exit(code);
        }

        static void Need(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Hand depth comparison: " + message);
        }

        static async Task Until(Func<bool> predicate, string description)
        {
            var deadline = DateTime.UtcNow.AddSeconds(90);
            while (!predicate())
            {
                Need(DateTime.UtcNow < deadline, description);
                await Task.Delay(5);
            }
        }

        static PickDraw[] Draws(WorkspacePresenter presenter) => presenter.depths.Visible.Select(cloud => cloud.Entity.ViewId)
            .Distinct().SelectMany(presenter.depths.PickDraws).ToArray();

        static async Task Compare(WorkspacePresenter presenter)
        {
            if (presenter.Onboarding?.Running == true) presenter.Onboarding.Skip();
            await Until(() => presenter.Onboarding?.Closing != true, "tutorial did not close");
            var example = presenter.BundledRecordings.Single(row => row.Id == "hocap");
            string root = Environment.GetEnvironmentVariable("RERUN_XR_UI_EXAMPLE_ROOT");
            await presenter.OpenLocalPackageAsync(Path.Combine(root, "hocap"), CancellationToken.None, true, example);
            presenter.Onboarding?.CancelSampleIntroduction();
            presenter.CancelOpeningAutoplay();
            presenter.DiscardMenuPlaybackResume();
            presenter.ConnectionWizard?.CloseMenu();
            await Until(() => presenter.Ready && presenter.OpeningComplete && presenter.depths.Visible.Count > 0,
                "Hand replay did not become visible");
            presenter.CancelOpeningAutoplay();
            var session = presenter.Session;
            var captures = new List<object>();
            object gpuTiming = null;
            bool benchmarked = false;
            foreach (long start in new[] { 240L, 300L, 315L, 330L })
            {
                step = 0;
                presenter.depths.InterpolationEnabled = true;
                await session.SeekAsync("frame_index", start, CancellationToken.None, false);
                await Until(() => !session.LocalBuffering && session.LocalPresentationCoversCursor && presenter.depths.Visible.Count > 0,
                    "seek did not present an exact frame");
                presenter.RenderForReview();
                var exact = Draws(presenter);
                Need(exact.Length > 0 && exact.All(draw => draw.NextDepthResource == null), "paused seek activated interpolation");

                await session.SetPlayingAsync(true, CancellationToken.None);
                step = .001;
                await Until(() =>
                {
                    if (session.LocalPresentationCursor < start + .75m || session.LocalInterpolationCandidate == null) return false;
                    return Draws(presenter).Any(draw => draw.NextDepthResource != null);
                }, "normal staging supplied no resident neighbour");
                step = 0;
                var cursor = session.LocalPresentationCursor;
                var replayState = (session.QueryGeneration, session.PresentedRevision, session.LocalBuffering);
                var blended = Draws(presenter).Where(draw => draw.NextDepthResource != null).ToArray();
                Need(blended.Length > 0, "capture lost its staged neighbour");
                var sourceHashes = blended.Select(draw => (draw.BlobId, Hash(draw.DepthResource.Tile.Frame))).ToArray();

                presenter.depths.InterpolationEnabled = false;
                Go2ReplayVerification.Capture(presenter, Path.Combine(Output, start + "-off.png"), true);
                Need(Draws(presenter).All(draw => draw.NextDepthResource == null), "disabled capture still blended");
                presenter.depths.InterpolationEnabled = true;
                Go2ReplayVerification.Capture(presenter, Path.Combine(Output, start + "-on.png"), true);
                Need(Draws(presenter).Any(draw => draw.NextDepthResource != null), "enabled capture lost its blend");
                Need(session.LocalPresentationCursor == cursor &&
                    replayState == (session.QueryGeneration, session.PresentedRevision, session.LocalBuffering),
                    "render-only toggle changed presented replay state");
                Need(blended.Select(draw => (draw.BlobId, Hash(draw.DepthResource.Tile.Frame))).SequenceEqual(sourceHashes),
                    "interpolation changed the source samples");
                captures.Add(new { start, cursor, views = blended.Length, fraction = blended[0].DepthInterpolationFraction,
                    sample_id = blended[0].BlobId.ToString(), next_sample_id = blended[0].NextDepthResource.Tile.Header.BlobId.ToString() });

                if (!benchmarked)
                {
                    gpuTiming = await MeasureGpu(presenter);
                    benchmarked = true;
                }
                await session.SetPlayingAsync(false, CancellationToken.None);
                await Until(() => !session.LocalBuffering && session.Timeline.Current.mode == "paused", "pause did not settle");
                presenter.RenderForReview();
                Need(Draws(presenter).All(draw => draw.NextDepthResource == null), "pause retained derived geometry");
            }
            File.WriteAllText(Path.Combine(Output, "verification.json"), JsonConvert.SerializeObject(new
            {
                result = "passed", captures, gpu_timing = gpuTiming, replay_state_unchanged_by_toggle = true,
                exact_paused_seek = true, scope = "Controlled Unity software test"
            }, Formatting.Indented));
        }

        static string Hash(byte[] bytes)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            return Convert.ToBase64String(sha.ComputeHash(bytes));
        }

        static async Task<object> MeasureGpu(WorkspacePresenter presenter)
        {
            if (!FrameTimingManager.IsFeatureEnabled()) return new { available = false, reason = "Frame timing statistics disabled" };
            var samples = new FrameTiming[32];
            var collected = new HashSet<ulong>();
            var off = new List<double>();
            var on = new List<double>();
            for (int block = 0; block < 4; block++)
            {
                bool active = block % 2 == 1;
                presenter.depths.InterpolationEnabled = active;
                var target = active ? on : off;
                // Let each mode settle, then collect distinct completed GPU frames.
                var started = EditorApplication.timeSinceStartup;
                while (EditorApplication.timeSinceStartup - started < 2)
                {
                    FrameTimingManager.CaptureFrameTimings();
                    await Task.Delay(16);
                    uint count = FrameTimingManager.GetLatestTimings((uint)samples.Length, samples);
                    for (int i = 0; i < count; i++)
                    {
                        var sample = samples[i];
                        bool fresh = collected.Add(sample.frameStartTimestamp);
                        if (fresh && EditorApplication.timeSinceStartup - started >= .5 && sample.gpuFrameTime > 0)
                            target.Add(sample.gpuFrameTime);
                    }
                }
            }
            presenter.depths.InterpolationEnabled = true;
            return new { available = off.Count > 0 && on.Count > 0, enough_samples = off.Count >= 10 && on.Count >= 10,
                off_ms = off, on_ms = on };
        }
    }
}
