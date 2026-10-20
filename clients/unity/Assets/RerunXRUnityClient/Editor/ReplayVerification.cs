using System;
using System.IO;
using System.Linq;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    [InitializeOnLoad]
    public static class ReplayVerification
    {
        const string Active = "rerunxr.verification.active", Deadline = "rerunxr.verification.deadline";
        static int frames;
        static ReplayVerification() { EditorApplication.update += Update; }
        public static void Run()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RERUN_XR_TOKEN"))) throw new InvalidOperationException("RERUN_XR_TOKEN is required");
            EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            var shader = Shader.Find("RerunXR/Points");
            if (ShaderUtil.GetShaderMessages(shader).Any(m => m.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error))
                throw new InvalidOperationException("Point shader has compile errors");
            var axes = WorkspacePresenter.Axes("RFU");
            if (axes.MultiplyVector(new Vector3(1, 2, 3)) != new Vector3(1, 3, 2)) throw new InvalidOperationException("RFU conversion failed");
            SessionState.SetBool(Active, true); SessionState.SetString(Deadline, DateTime.UtcNow.AddSeconds(120).ToString("O"));
            EditorApplication.isPlaying = true;
        }
        static void Update()
        {
            if (!SessionState.GetBool(Active, false)) return;
            try
            {
                if (DateTime.UtcNow > DateTime.Parse(SessionState.GetString(Deadline, ""))) throw new TimeoutException("Unity replay verification timed out");
                if (!EditorApplication.isPlaying) return;
                var presenter = UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();
                if (presenter == null || !presenter.Ready || presenter.points.Residency == null || presenter.points.Residency.Count != 3) return;
                if (++frames < 30) return;
                if (presenter.Session.Scene.Entities.Count != 3) throw new InvalidOperationException("Unexpected fixture scene");
                var commands = new uint[presenter.points.Residency.Count * 4];
                presenter.points.IndirectArguments.GetData(commands);
                var vertices = commands[0] + commands[4] + commands[8];
                if (vertices == 0 || vertices > 36) throw new InvalidOperationException("GPU LOD produced invalid indirect point counts: " + vertices);
                var path = Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"), "m1/unity-replay-verification.json");
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, "{\"result\":\"passed\",\"entities\":3,\"resident_tiles\":3,\"axis_conversion\":\"RFU\",\"frames_after_upload\":30}");
                Debug.Log("RERUN_XR_M1_REPLAY_PASS: Rust fixture → WebSocket → Unity scene → 3 resident GPU tiles");
                SessionState.SetBool(Active, false); EditorApplication.Exit(0);
            }
            catch (Exception error) { SessionState.SetBool(Active, false); Debug.LogException(error); EditorApplication.Exit(1); }
        }
    }
}
