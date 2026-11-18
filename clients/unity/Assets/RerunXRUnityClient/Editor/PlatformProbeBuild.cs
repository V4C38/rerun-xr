using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Unity.XR.CoreUtils.Editor;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;
#if ENABLE_PICO_OPENXR_SDK
using ByteDance.PICO.OpenXR;
using ByteDance.PICO.XR;
#endif

namespace RerunXR.Spikes.Editor
{
    public static class PlatformProbeBuild
    {
        const string ScenePath = "Assets/RerunXRUnityClient/Spikes/PlatformProbe.unity";
        const string SettingsPath = "Assets/RerunXRUnityClient/Settings";

        static T Asset<T>(string name) where T : ScriptableObject
        {
            var path = SettingsPath + "/" + name + ".asset";
            var asset = AssetDatabase.LoadAssetAtPath<T>(path);
            if (asset != null) return asset;
            asset = ScriptableObject.CreateInstance<T>();
            AssetDatabase.CreateAsset(asset, path);
            return asset;
        }

        [MenuItem("Rerun XR/M0/Configure platform probe")]
        public static void Configure()
        {
            Directory.CreateDirectory(SettingsPath);
            AssetDatabase.Refresh();
            PlayerSettings.companyName = "Rerun XR";
            PlayerSettings.productName = "Rerun XR M0 Platform Probe";
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, "com.rerunxr.platformprobe");
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel29;
            PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevel35;
            PlayerSettings.Android.optimizedFramePacing = true;
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan });
            PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.enableFrameTimingStats = true;
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.LandscapeLeft;
            PlayerSettings.Android.applicationEntry = AndroidApplicationEntry.Activity;
            PlayerSettings.runInBackground = true;
            PlayerSettings.gpuSkinning = true;
            PlayerSettings.Android.preferredInstallLocation = AndroidPreferredInstallLocation.Auto;
            EditorUserBuildSettings.androidBuildSubtarget = MobileTextureSubtarget.ASTC;
            QualitySettings.pixelLightCount = 1;
            QualitySettings.anisotropicFiltering = AnisotropicFiltering.Enable;
            var inputDefines = PlayerSettings.GetScriptingDefineSymbols(NamedBuildTarget.Android).Split(';').ToList();
            foreach (var symbol in new[] { "USE_INPUT_SYSTEM_POSE_CONTROL", "USE_STICK_CONTROL_THUMBSTICKS" })
                if (!inputDefines.Contains(symbol)) inputDefines.Add(symbol);
            PlayerSettings.SetScriptingDefineSymbols(NamedBuildTarget.Android, inputDefines.ToArray());

            var renderer = Asset<UniversalRendererData>("PlatformProbeRenderer");
            if(!renderer.rendererFeatures.Exists(feature=>feature is RerunXR.Presentation.AdaptiveVolumeFeature)){var feature=ScriptableObject.CreateInstance<RerunXR.Presentation.AdaptiveVolumeFeature>();feature.name="Adaptive volume rendering";AssetDatabase.AddObjectToAsset(feature,renderer);renderer.rendererFeatures.Add(feature);feature.Create();}
            if(!renderer.rendererFeatures.Exists(feature=>feature is RerunXR.Presentation.NarrativeBackdropFeature)){var feature=ScriptableObject.CreateInstance<RerunXR.Presentation.NarrativeBackdropFeature>();feature.name="Narrative scene refraction";AssetDatabase.AddObjectToAsset(feature,renderer);renderer.rendererFeatures.Add(feature);feature.Create();}
            renderer.transparentLayerMask &= ~(1<<RerunXR.Presentation.NarrativeBackdropFeature.Layer);
            renderer.intermediateTextureMode = IntermediateTextureMode.Auto;
            // Transparent volume ray marching reads opaque scene depth. Cameras
            // request depth only while a completed volume is visible.
            renderer.copyDepthMode = CopyDepthMode.AfterOpaques;
            renderer.SetDirty();EditorUtility.SetDirty(renderer);
            var pipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(SettingsPath + "/PlatformProbeURP.asset");
            if (pipeline == null)
            {
                pipeline = UniversalRenderPipelineAsset.Create(renderer);
                AssetDatabase.CreateAsset(pipeline, SettingsPath + "/PlatformProbeURP.asset");
            }
            pipeline.msaaSampleCount = 4;
            pipeline.supportsHDR = false;
            pipeline.supportsCameraOpaqueTexture = false;
            pipeline.supportsCameraDepthTexture = false;
            GraphicsSettings.defaultRenderPipeline = pipeline;
            QualitySettings.renderPipeline = pipeline;
            QualitySettings.antiAliasing = 4;
            EditorUtility.SetDirty(pipeline);

            if (!EditorBuildSettings.TryGetConfigObject<XRGeneralSettingsPerBuildTarget>(XRGeneralSettings.k_SettingsKey, out var perTarget))
            {
                perTarget = Asset<XRGeneralSettingsPerBuildTarget>("XRGeneralSettingsPerBuildTarget");
                EditorBuildSettings.AddConfigObject(XRGeneralSettings.k_SettingsKey, perTarget, true);
            }
            var general = perTarget.SettingsForBuildTarget(BuildTargetGroup.Android);
            if (general == null)
            {
                general = Asset<XRGeneralSettings>("AndroidXRGeneralSettings");
                general.AssignedSettings = Asset<XRManagerSettings>("AndroidXRManagerSettings");
                perTarget.SetSettingsForBuildTarget(BuildTargetGroup.Android, general);
            }
            general.InitManagerOnStart = true;
            foreach (var loader in general.AssignedSettings.activeLoaders.ToArray())
                XRPackageMetadataStore.RemoveLoader(general.AssignedSettings, loader.GetType().FullName, BuildTargetGroup.Android);
            if (!XRPackageMetadataStore.AssignLoader(general.AssignedSettings, typeof(OpenXRLoader).FullName, BuildTargetGroup.Android))
                throw new InvalidOperationException("Could not assign the OpenXR Android loader");
            var xr = OpenXRSettings.GetSettingsForBuildTargetGroup(BuildTargetGroup.Android);
            if (xr == null) throw new InvalidOperationException("OpenXR Android settings were not created");
            xr.renderMode = OpenXRSettings.RenderMode.SinglePassInstanced;

            EditorUtility.SetDirty(general.AssignedSettings);
            EditorUtility.SetDirty(general);
            EditorUtility.SetDirty(perTarget);
            EditorUtility.SetDirty(xr);
            AssetDatabase.SaveAssets();

#if ENABLE_PICO_OPENXR_SDK
            UnityEditor.XR.OpenXR.Features.FeatureHelpers.RefreshFeatures(BuildTargetGroup.Android);
            EnableFeature<PICOFeature>(xr);
            EnableFeature<RerunXR.Presentation.CameraCaptureFeature>(xr);
            EnableFeature<OpenXRExtensions>(xr);
            EnableFeature<PassthroughFeature>(xr);
            EnableFeature<DisplayRefreshRateFeature>(xr);
            EnableFeature<UnityEngine.XR.OpenXR.Features.FoveatedRenderingFeature>(xr);
            xr.foveatedRenderingApi=OpenXRSettings.BackendFovationApi.SRPFoveation;
            EnableFeature<UnityEngine.XR.OpenXR.Features.CompositionLayers.OpenXRCompositionLayersFeature>(xr);
            EnableFeature<ByteDance.PICO.OpenXR.Interactions.PICO4UltraControllerProfile>(xr);
            EnableFeature<ByteDance.PICO.OpenXR.Interactions.PICO4ControllerProfile>(xr);
            EnableFeature<ByteDance.PICO.OpenXR.Interactions.PICONeo3ControllerProfile>(xr);
            var handFeature = xr.GetFeatures<OpenXRFeature>().SingleOrDefault(feature =>
                feature.GetType().FullName == "UnityEngine.XR.Hands.OpenXR.HandTracking");
            if (handFeature == null) throw new InvalidOperationException("Unity XR Hands OpenXR feature is missing");
            handFeature.enabled = true;
            EditorUtility.SetDirty(handFeature);
            EnableFeature<UnityEngine.XR.OpenXR.Features.Interactions.HandInteractionProfile>(xr);
            var pico = PXR_OpenXRProjectSetting.GetProjectConfig();
            pico.isHandTracking = true;
            pico.handTrackingSupportType = HandTrackingSupport.ControllersAndHands;
            pico.isEyeTracking = true;
            pico.isEyeTrackingCalibration = true;
            EnableFeature<UnityEngine.XR.OpenXR.Features.Interactions.EyeGazeInteraction>(xr);
            pico.highFrequencyHand = true;
            // Unity SRP owns fixed foveation; keep the separate PICO legacy hook disabled.
            pico.foveationEnable = false;
            // Keep the application above 60 Hz with a stable native 72 Hz frame budget.
            pico.displayFrequency = SystemDisplayFrequency.RefreshRate72;
            EditorUtility.SetDirty(pico);
            var picoSettings = Asset<PXR_Settings>("PICOFullSpaceSettings");
            picoSettings.appMode = PXR_Settings.AppMode.XR;
            picoSettings.optimizeBufferDiscards = true;
            EditorBuildSettings.AddConfigObject("ByteDance.PICO.XR.Settings", picoSettings, true);
            EditorUtility.SetDirty(picoSettings);
#else
            var defines = PlayerSettings.GetScriptingDefineSymbols(NamedBuildTarget.Android)
                .Split(';').Where(value => !string.IsNullOrEmpty(value) && value != "ENABLE_PICO_XR_SDK").ToList();
            if (!defines.Contains("ENABLE_PICO_OPENXR_SDK")) defines.Add("ENABLE_PICO_OPENXR_SDK");
            PlayerSettings.SetScriptingDefineSymbols(NamedBuildTarget.Android, defines.ToArray());
            AssetDatabase.SaveAssets();
            Debug.Log("RERUN_XR_M0_RELOAD_REQUIRED: OpenXR loader and scripting define saved. Run Configure again after compilation.");
            return;
#endif
            EditorUtility.SetDirty(general.AssignedSettings);
            EditorUtility.SetDirty(general);
            EditorUtility.SetDirty(perTarget);
            EditorUtility.SetDirty(xr);
            CreateScene();
            AssetDatabase.SaveAssets();
        }

        static void EnableFeature<T>(OpenXRSettings settings) where T : OpenXRFeature
        {
            var feature = settings.GetFeature<T>();
            if (feature == null) throw new InvalidOperationException("OpenXR feature is missing: " + typeof(T).FullName);
            feature.enabled = true;
            EditorUtility.SetDirty(feature);
        }

        static void CreateScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
            var origin = new GameObject("XR Origin");
            var xrOrigin = origin.AddComponent<Unity.XR.CoreUtils.XROrigin>();
            xrOrigin.RequestedTrackingOriginMode = Unity.XR.CoreUtils.XROrigin.TrackingOriginMode.Floor;
#if ENABLE_PICO_OPENXR_SDK
            origin.AddComponent<PXR_Manager>();
#endif
            var cameraObject = new GameObject("Main Camera", typeof(Camera), typeof(AudioListener),
                typeof(UnityEngine.InputSystem.XR.TrackedPoseDriver));
            cameraObject.tag = "MainCamera";
            cameraObject.transform.SetParent(origin.transform, false);
            cameraObject.transform.localPosition = new Vector3(0, 1.3f, 0);
            var camera = cameraObject.GetComponent<Camera>();
            xrOrigin.Camera = camera;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.clear;
            camera.nearClipPlane = 0.05f;
            camera.farClipPlane = 50;
            camera.allowHDR = false;
            var driver = cameraObject.GetComponent<UnityEngine.InputSystem.XR.TrackedPoseDriver>();
            driver.positionInput = new UnityEngine.InputSystem.InputActionProperty(
                new UnityEngine.InputSystem.InputAction("Head position", binding: "<XRHMD>/centerEyePosition"));
            driver.rotationInput = new UnityEngine.InputSystem.InputActionProperty(
                new UnityEngine.InputSystem.InputAction("Head rotation", binding: "<XRHMD>/centerEyeRotation"));
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = "Stereo reference cube";
            cube.transform.position = new Vector3(0, 1.3f, 2);
            cube.transform.localScale = Vector3.one * 0.25f;
            var material = AssetDatabase.LoadAssetAtPath<Material>(SettingsPath + "/ProbeMaterial.mat");
            if (material == null)
            {
                material = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
                material.color = new Color(0.25f, 0.7f, 1f);
                AssetDatabase.CreateAsset(material, SettingsPath + "/ProbeMaterial.mat");
            }
            cube.GetComponent<MeshRenderer>().sharedMaterial = material;
            var probe = new GameObject("Platform measurements", typeof(PlatformProbe));
            var textObject = new GameObject("Measurement status", typeof(TextMesh));
            textObject.transform.SetParent(probe.transform, false);
            textObject.transform.position = new Vector3(-0.6f, 1.6f, 1.5f);
            var text = textObject.GetComponent<TextMesh>();
            text.text = "Rerun XR — M0/S2\nWaiting for runtime measurements…";
            text.fontSize = 32;
            text.characterSize = 0.01f;
            EditorSceneManager.SaveScene(scene, ScenePath);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
        }

        static HashSet<BuildValidationRule> ValidationFailures()
        {
            // Core Utils 2.x exposes registration publicly, but keeps evaluation internal.
            // Fail explicitly if the pinned package changes this API.
            var method = typeof(BuildValidator).GetMethod("GetCurrentValidationIssues", BindingFlags.NonPublic | BindingFlags.Static);
            if (method == null) throw new MissingMethodException("Core Utils project-validation API changed");
            var failures = new HashSet<BuildValidationRule>();
            method.Invoke(null, new object[] { failures, BuildTargetGroup.Android });
            return failures;
        }

        [MenuItem("Rerun XR/M0/Validate platform probe")]
        public static void Validate()
        {
            EditorSceneManager.OpenScene(ScenePath);
            var failures = ValidationFailures();
            var openxr = new List<OpenXRFeature.ValidationRule>();
            UnityEditor.XR.OpenXR.OpenXRProjectValidation.GetCurrentValidationIssues(openxr, BuildTargetGroup.Android);
            foreach (var rule in openxr) Debug.LogWarning("M0 OpenXR validation: " + rule.message);
            if (openxr.Any(rule => rule.error))
                throw new InvalidOperationException("OpenXR project validation failed: " +
                    string.Join("; ", openxr.Where(rule => rule.error).Select(rule => rule.message)));
            var errors = failures.Where(rule => rule.Error).ToList();
            foreach (var rule in failures) Debug.LogWarning($"M0 validation: {rule.Category}: {rule.Message}");
            if (errors.Count > 0) throw new InvalidOperationException("PICO/XR project validation failed: " +
                string.Join("; ", errors.Select(rule => rule.Category + ": " + rule.Message)));
            var settings = OpenXRSettings.GetSettingsForBuildTargetGroup(BuildTargetGroup.Android);
            if (settings == null || !settings.GetFeatures<OpenXRFeature>().Any(feature =>
                    feature.enabled && feature.GetType().FullName == "UnityEngine.XR.Hands.OpenXR.HandTracking") ||
                settings.GetFeature<UnityEngine.XR.OpenXR.Features.Interactions.HandInteractionProfile>()?.enabled != true ||
                settings.GetFeature<UnityEngine.XR.OpenXR.Features.Interactions.EyeGazeInteraction>()?.enabled != true)
                throw new InvalidOperationException("The Android OpenXR build must configure hand joints, hand interaction and eye gaze");
#if ENABLE_PICO_OPENXR_SDK
            var pico = PXR_OpenXRProjectSetting.GetProjectConfig();
            if (!pico.isHandTracking || !pico.isEyeTracking ||
                pico.handTrackingSupportType != HandTrackingSupport.ControllersAndHands)
                throw new InvalidOperationException("The PICO Android build must configure hands, controllers and eye tracking");
#endif
            Debug.Log("RERUN_XR_ANDROID_INPUT_CONFIG hand_joints=true hand_interaction=true eye_gaze=true");
            Debug.Log($"RERUN_XR_M0_VALIDATION errors={errors.Count}, warnings={failures.Count - errors.Count}");
        }

        [MenuItem("Rerun XR/M0/Build Android platform probe")]
        public static void Android()
        {
            var oldKeystore = PlayerSettings.Android.keystoreName;
            var oldAlias = PlayerSettings.Android.keyaliasName;
            var oldKeystorePass = PlayerSettings.Android.keystorePass;
            var oldAliasPass = PlayerSettings.Android.keyaliasPass;
            try
            {
            // PICO validation requires explicit signing fields even for development.
            // Unity's existing local debug key stays outside portable project settings.
            var debugKey = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".android/debug.keystore");
            if (!File.Exists(debugKey)) throw new FileNotFoundException("Create a local Android debug keystore before building", debugKey);
            PlayerSettings.Android.keystoreName = debugKey;
            PlayerSettings.Android.keystorePass = "android";
            PlayerSettings.Android.keyaliasName = "androiddebugkey";
            PlayerSettings.Android.keyaliasPass = "android";
            Validate();
            var root = Environment.GetEnvironmentVariable("RERUN_XR_BUILDS");
            if (string.IsNullOrEmpty(root)) throw new InvalidOperationException("Run through scripts/dev build unity");
            Directory.CreateDirectory(Path.Combine(root, "m0"));
            var result = BuildPipeline.BuildPlayer(new[] { ScenePath }, Path.Combine(root, "m0/rerun-xr-platform-probe.apk"),
                BuildTarget.Android, BuildOptions.Development);
            if (result.summary.result != BuildResult.Succeeded) throw new InvalidOperationException("M0 platform APK build failed");
            }
            finally
            {
                PlayerSettings.Android.keystoreName = oldKeystore;
                PlayerSettings.Android.keyaliasName = oldAlias;
                PlayerSettings.Android.keystorePass = oldKeystorePass;
                PlayerSettings.Android.keyaliasPass = oldAliasPass;
                AssetDatabase.SaveAssets();
            }
        }
    }
}
