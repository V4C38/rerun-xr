#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Production opens, measured through loader dismissal. Legacy mode changes only authentication policy.</summary>
    [InitializeOnLoad]
    public static class ExampleLoadingVerification
    {
        const string Active = "rerunxr.example.loading.active";
        static Task operation;
        static readonly JArray samples = new JArray();
        static readonly JArray switches = new JArray();
        static string Output => Environment.GetEnvironmentVariable("RERUN_XR_LOADING_OUTPUT");
        static ExampleLoadingVerification() { EditorApplication.update += Update; }
        public static void Run()
        {
            if (string.IsNullOrEmpty(Output)) throw new InvalidOperationException("Set RERUN_XR_LOADING_OUTPUT");
            Directory.CreateDirectory(Output); File.Delete(Path.Combine(Output, "loading.json"));
            samples.Clear(); switches.Clear(); operation = null;
            Environment.SetEnvironmentVariable("RERUN_XR_VERIFY_ONBOARDING", "1");
            EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            var presenter = UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();
            presenter.endpoint = "ws://127.0.0.1:1/ws"; VerificationRenderPump.Install(presenter);
            SessionState.SetString(Active + ".deadline", DateTime.UtcNow.AddMinutes(35).Ticks.ToString());
            SessionState.SetBool(Active, true); EditorApplication.isPlaying = true;
        }
        static void Update()
        {
            if (!SessionState.GetBool(Active, false) || !EditorApplication.isPlaying) return;
            try
            {
                Need(DateTime.UtcNow.Ticks < long.Parse(SessionState.GetString(Active + ".deadline", "0")), "overall deadline");
                var p = UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();
                if (p?.points?.Residency == null || p.Onboarding == null || p.ConnectionWizard == null || p.motion == null) return;
                if (operation == null) operation = Check(p);
                if (!operation.IsCompleted) return;
                operation.GetAwaiter().GetResult(); Write("passed");
                SessionState.SetBool(Active, false); EditorApplication.Exit(0);
            }
            catch (Exception error)
            {
                Write("failed", error.ToString()); SessionState.SetBool(Active, false);
                Debug.LogException(error); EditorApplication.Exit(1);
            }
        }
        static void Write(string result, string error = null)
        {
            File.WriteAllText(Path.Combine(Output, "loading.json"), new JObject {
                ["schema"] = 1, ["result"] = result, ["error"] = error,
                ["comparison"] = "Controlled authentication-policy comparison on original content, then final content; not historical APK timings",
                ["capture"] = "Unity production rendering", ["hardware_verified"] = false, ["samples"] = samples,
                ["switch_samples"] = switches
            }.ToString());
        }
        static void Need(bool condition, string reason) { if (!condition) throw new InvalidOperationException("Example loading: " + reason); }
        static async Task Until(Func<bool> ready, string reason)
        {
            var deadline = DateTime.UtcNow.AddSeconds(180);
            while (!ready()) { Need(DateTime.UtcNow < deadline, reason); await Task.Delay(10); }
        }
        static async Task Check(WorkspacePresenter p)
        {
            Need(!MotionGeometry.CompanionMatchesSource("go2-moving", "historical", "current", "RerunXR/Examples/go2-moving-motion"), "historical package must not use the current motion companion");
            Need(MotionGeometry.CompanionMatchesSource("go2-moving", "current", "current", "RerunXR/Examples/go2-moving-motion"), "matching package must retain its motion companion");
            bool rejectedInvalidBinding = false;
            try { MotionGeometry.CompanionMatchesSource("go2-moving", "current", "current", "RerunXR/Examples/other-motion"); }
            catch (InvalidDataException) { rejectedInvalidBinding = true; }
            Need(rejectedInvalidBinding, "matching package must reject an invalid companion binding");
            if (p.Onboarding.Running) p.Onboarding.Skip();
            await Until(() => !p.Onboarding.Running && !p.Onboarding.Closing, "onboarding did not close");
            var original = Environment.GetEnvironmentVariable("RERUN_XR_LOADING_BASELINE_ROOT");
            var final = Environment.GetEnvironmentVariable("RERUN_XR_SELECTION_ROOT");
            Need(!string.IsNullOrEmpty(original) && !string.IsNullOrEmpty(final), "set original and final selection roots");
            string originalIndex = Path.Combine(original, "materialization.json");
            Need(File.Exists(originalIndex), "original materialization receipt is missing");
            foreach (string mode in new[] { "original_full", "original_demand", "final_demand" })
            {
                bool baseline = mode != "final_demand";
                string cache = Path.Combine(Output, "cache", mode);
                Need(!Directory.Exists(cache), "benchmark cache already exists; use a fresh output directory");
                p.EditorConfigureExampleLoading(baseline ? originalIndex : null,
                    Path.Combine(baseline ? original : final, "archives"), cache, mode == "original_full");
                foreach (var id in new[] { "go2-moving", "nuscenes", "hocap", "ur5-hanoi", "openneuro-mri", "mast3r-slam" })
                {
                    var entry = p.BundledRecordings.Single(e => e.Id == id);
                    for (int attempt = 0; attempt < 6; attempt++)
                    {
                        p.CancelOpeningAutoplay(); p.DiscardMenuPlaybackResume(); p.Onboarding.CancelSampleIntroduction();
                        await p.OpenBundledRecordingAsync(entry, CancellationToken.None);
                        await Until(() => (string)p.LastExampleLoadMetrics?["result"] == "ready" && p.Ready && p.motion.ContentReady, "loader did not dismiss for " + id);
                        var metric = p.LastExampleLoadMetrics;
                        Need((string)metric["metadata"]?["manifest_sha256"] == entry.ManifestIdentity, "metric belongs to another source");
                        Need((bool)metric["metadata"]["installed_cache"] == (attempt != 0), "cold/warm cache classification differs");
                        var ids = p.Session.Scene.Representations.SelectMany(e => e.blob_ids.Concat(e.resource_blob_ids)).Distinct().OrderBy(value => value).Select(value => value.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        samples.Add(new JObject { ["mode"] = mode, ["example_id"] = id, ["attempt"] = attempt,
                            ["cache"] = attempt == 0 ? "fresh_extraction" : "installed", ["metrics"] = metric,
                            ["resource_ids"] = new JArray(ids) });
                        Write("running");
                        p.CancelOpeningAutoplay(); p.DiscardMenuPlaybackResume(); p.Onboarding.CancelSampleIntroduction();
                        await p.Session.SetPlayingAsync(false, CancellationToken.None);
                        if (attempt == 5)
                        {
                            p.ConnectionWizard.CloseMenu();
                            await Until(() => p.Ready && !p.Loading && p.OpeningComplete && p.motion.ContentReady, "review frame did not settle");
                            Go2ReplayVerification.Capture(p, Path.Combine(Output, mode + "-" + id + ".png"));
                        }
                    }
                }
            }
            foreach (string id in new[] { "go2-moving", "nuscenes", "hocap", "ur5-hanoi", "openneuro-mri", "mast3r-slam" })
            {
                for (int attempt = 0; attempt < 6; attempt++) {
                    var full = (JArray)((JObject)samples.First(row => (string)row["mode"] == "original_full" && (string)row["example_id"] == id && (int)row["attempt"] == attempt))["resource_ids"];
                    var demand = (JArray)((JObject)samples.First(row => (string)row["mode"] == "original_demand" && (string)row["example_id"] == id && (int)row["attempt"] == attempt))["resource_ids"];
                    Need(JToken.DeepEquals(full, demand), "authentication policy changed initial resources for " + id);
                }
            }
            foreach (string id in new[] { "hocap", "ur5-hanoi", "go2-moving" })
            {
                p.CancelOpeningAutoplay(); p.DiscardMenuPlaybackResume(); p.Onboarding.CancelSampleIntroduction();
                await p.OpenBundledRecordingAsync(p.BundledRecordings.Single(e => e.Id == id), CancellationToken.None);
                await Until(() => (string)p.LastExampleLoadMetrics?["result"] == "ready" && p.Ready && p.motion.ContentReady, "source switch did not dismiss loader");
                switches.Add(new JObject { ["example_id"] = id, ["metrics"] = p.LastExampleLoadMetrics });
                Write("running");
            }
        }
    }
}
#endif
