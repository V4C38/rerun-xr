#if UNITY_EDITOR
using System;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    // Batch entry only; the qualification fixtures remain byte-identical to the
    // previous qualified APK's source manifest.
    public static class RollbackLaserVerification
    {
        public static void Run()
        {
            string folder = Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS") ?? Path.GetTempPath(), "laser-rollback");
            Directory.CreateDirectory(folder);
            string previousOutput = Environment.GetEnvironmentVariable("RERUN_XR_WINDOW_OUTPUT");
            Environment.SetEnvironmentVariable("RERUN_XR_WINDOW_OUTPUT", folder);
            int exit = 1;
            var receipt = new JObject { ["scope"] = "restored previous qualified hand render and pointer routing fixtures", ["native_xr_verified"] = false, ["physical_headset_verified"] = false };
            try
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                PlatformProbeBuild.Configure();
                HandOcclusionVerification.Check();
                receipt["hand_render"] = true;
                MultiPointerVerification.Check();
                receipt["pointer_routing_modes"] = true;
                receipt["passed"] = true;
                exit = 0;
                Debug.Log("RERUN_XR_LASER_ROLLBACK_PASS previous qualified source fixtures");
            }
            catch (Exception error)
            {
                receipt["passed"] = false; receipt["error"] = error.ToString();
                Debug.LogException(error);
            }
            finally
            {
                File.WriteAllText(Path.Combine(folder,"verification.json"),receipt.ToString());
                Environment.SetEnvironmentVariable("RERUN_XR_WINDOW_OUTPUT", previousOutput);
                EditorApplication.Exit(exit);
            }
        }
    }
}
#endif
