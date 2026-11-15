#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Shares one Editor startup while retaining each synchronous gate and result.</summary>
    public static class UiSynchronousVerificationBatch
    {
        static bool running;
        static int requestedExitCode;

        // Existing public verification entry points still exit when run individually.
        // Within this runner their finally blocks complete before the next scene starts.
        public static void Exit(int code)
        {
            if (!running) { EditorApplication.Exit(code); return; }
            requestedExitCode = Math.Max(requestedExitCode, code);
        }

        static readonly Dictionary<string, Action> Checks = new Dictionary<string, Action>(StringComparer.Ordinal)
        {
            ["localization"] = UiLocalizationVerification.Run,
            ["renders"] = UiAuditVerification.Run,
            ["windows"] = PanelWindowVerification.Run,
            ["menu-depth"] = MenuDepthVerification.Run,
            ["usability"] = UsabilityLayoutVerification.Run,
        };

        public static void Run()
        {
            var output = Environment.GetEnvironmentVariable("RERUN_XR_UI_BATCH_OUTPUT");
            if (string.IsNullOrEmpty(output)) throw new InvalidOperationException("RERUN_XR_UI_BATCH_OUTPUT is required");
            var selected = (Environment.GetEnvironmentVariable("RERUN_XR_UI_BATCH_CHECKS") ?? "")
                .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(value => value.Trim()).ToArray();
            if (selected.Length == 0 || selected.Distinct().Count() != selected.Length || selected.Any(name => !Checks.ContainsKey(name)))
                throw new InvalidOperationException("Batch checks must be a nonempty unique subset of localization,renders,windows,menu-depth,usability");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
            var rows = new JArray();
            bool failed = false;
            var originalActive = RenderTexture.active;
            try
            {
                running = true;
                foreach (var name in selected)
                {
                    requestedExitCode = 0;
                    var clock = Stopwatch.StartNew();
                    string error = null;
                    var loggedErrors = new List<string>();
                    Application.LogCallback capture = (message, stack, type) =>
                    {
                        if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                            loggedErrors.Add(message + (string.IsNullOrEmpty(stack) ? "" : "\n" + stack));
                    };
                    try
                    {
                        // Destroy all prior scene objects and lifecycle subscriptions first;
                        // each fixture also uses its existing isolated preference scope.
                        RenderTexture.active = null;
                        Selection.activeObject = null;
                        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                        Application.logMessageReceived += capture;
                        Checks[name]();
                        if (requestedExitCode != 0)
                            throw new InvalidOperationException("Verification requested exit code " + requestedExitCode);
                        if (loggedErrors.Count != 0)
                            throw new InvalidOperationException("Verification logged an error: " + string.Join("\n", loggedErrors));
                    }
                    catch (Exception exception) { error = exception.ToString(); failed = true; }
                    finally
                    {
                        Application.logMessageReceived -= capture;
                        // Match process isolation for scene objects, active targets and
                        // unused native assets. No later gate sees the prior fixture scene.
                        RenderTexture.active = null;
                        Selection.activeObject = null;
                        try
                        {
                            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                            EditorUtility.UnloadUnusedAssetsImmediate();
                        }
                        catch (Exception cleanup)
                        {
                            error = (error == null ? "" : error + "\n") + "Cleanup failed: " + cleanup;
                            failed = true;
                        }
                    }
                    clock.Stop();
                    rows.Add(new JObject
                    {
                        ["name"] = name,
                        ["result"] = error == null ? "passed" : "failed",
                        ["error"] = error,
                        ["seconds"] = Math.Round(clock.Elapsed.TotalSeconds, 3),
                    });
                    File.WriteAllText(output, new JObject
                    {
                        ["schema"] = 1, ["result"] = failed ? "failed" : "running", ["checks"] = rows,
                    }.ToString());
                    Debug.Log("RERUN_XR_UI_BATCH_CHECK " + name + " " + (error == null ? "passed" : "failed"));
                }
                File.WriteAllText(output, new JObject
                {
                    ["schema"] = 1, ["result"] = failed ? "failed" : "passed", ["checks"] = rows,
                }.ToString());
            }
            finally { running = false; RenderTexture.active = originalActive; }
            Debug.Log("RERUN_XR_UI_BATCH_" + (failed ? "FAIL" : "PASS"));
            EditorApplication.Exit(failed ? 1 : 0);
        }
    }
}
#endif
