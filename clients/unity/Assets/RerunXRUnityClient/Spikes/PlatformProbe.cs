using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.Hands;
#if ENABLE_PICO_OPENXR_SDK
using ByteDance.PICO.OpenXR;
#endif

namespace RerunXR.Spikes
{
    /// <summary>M0/S2 measurements. Unknown capabilities are reported explicitly.</summary>
    public sealed class PlatformProbe : MonoBehaviour
    {
        [Serializable]
        public sealed class Report
        {
            public string utc;
            public string unityVersion;
            public string device;
            public string operatingSystem;
            public string graphicsDevice;
            public string graphicsApi;
            public bool computeShaders;
            public string foveationCapabilities;
            public string xrDisplayState;
            public string stereoRenderingMode;
            public float displayRefreshHz;
            public float[] supportedRefreshRates;
            public string handTrackingState;
            public double dynamicHandUpdatesHz;
            public string passthroughState;
            public double latestCpuFrameMs;
            public double latestGpuFrameMs;
            public string frameTimingState;
            public string mappedBufferWriteState;
            public double mappedBufferWriteMs;
            public string gpuMemoryMappingEvidence = "Direct GPU mapping requires device/driver evidence; a successful Unity API call does not prove it.";
        }

        readonly List<XRDisplaySubsystem> displays = new();
        readonly List<XRHandSubsystem> hands = new();
        readonly FrameTiming[] timings = new FrameTiming[1];
        readonly Report report = new();
        XRHandSubsystem subscribedHands;
        float nextReport;
        float intervalStart;
        int dynamicHandUpdates;
        TextMesh label;

        void Start()
        {
            report.unityVersion = Application.unityVersion;
            report.device = SystemInfo.deviceModel;
            report.operatingSystem = SystemInfo.operatingSystem;
            report.graphicsDevice = SystemInfo.graphicsDeviceName;
            report.graphicsApi = SystemInfo.graphicsDeviceType.ToString();
            report.computeShaders = SystemInfo.supportsComputeShaders;
            report.foveationCapabilities = SystemInfo.foveatedRenderingCaps.ToString();
            label = GetComponentInChildren<TextMesh>();
            ProbeMappedWrite();
            intervalStart = Time.realtimeSinceStartup;
            nextReport = intervalStart + 5;
        }

        void ProbeMappedWrite()
        {
            try
            {
                using var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                    GraphicsBuffer.UsageFlags.LockBufferForWrite, 256, 16);
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var memory = buffer.LockBufferForWrite<Vector4>(0, 256);
                for (var i = 0; i < memory.Length; i++) memory[i] = new Vector4(i, 0, 0, 1);
                buffer.UnlockBufferAfterWrite<Vector4>(256);
                watch.Stop();
                report.mappedBufferWriteMs = watch.Elapsed.TotalMilliseconds;
                report.mappedBufferWriteState = "LockBufferForWrite and UnlockBufferAfterWrite succeeded";
            }
            catch (Exception error) { report.mappedBufferWriteState = error.GetType().Name + ": " + error.Message; }
        }

        void Update()
        {
            FrameTimingManager.CaptureFrameTimings();
            SubsystemManager.GetSubsystems(hands);
            var runningHands = hands.Find(subsystem => subsystem.running);
            if (subscribedHands != runningHands)
            {
                if (subscribedHands != null) subscribedHands.updatedHands -= OnUpdatedHands;
                subscribedHands = runningHands;
                if (subscribedHands != null) subscribedHands.updatedHands += OnUpdatedHands;
            }
            if (Time.realtimeSinceStartup < nextReport) return;
            WriteReport();
            nextReport = Time.realtimeSinceStartup + 5;
        }

        void OnUpdatedHands(XRHandSubsystem subsystem, XRHandSubsystem.UpdateSuccessFlags flags,
            XRHandSubsystem.UpdateType updateType)
        {
            if (updateType == XRHandSubsystem.UpdateType.Dynamic &&
                (flags & (XRHandSubsystem.UpdateSuccessFlags.LeftHandJoints |
                          XRHandSubsystem.UpdateSuccessFlags.RightHandJoints)) != 0)
                dynamicHandUpdates++;
        }

        void WriteReport()
        {
            report.utc = DateTime.UtcNow.ToString("O");
            SubsystemManager.GetSubsystems(displays);
            var display = displays.Find(subsystem => subsystem.running);
            report.xrDisplayState = display == null ? "No running XR display subsystem" : "Running";
            report.stereoRenderingMode = UnityEngine.XR.OpenXR.OpenXRSettings.Instance == null
                ? "OpenXR settings unavailable" : UnityEngine.XR.OpenXR.OpenXRSettings.Instance.renderMode.ToString();
            report.handTrackingState = subscribedHands == null ? "No running XR hand subsystem" :
                $"Running: left tracked={subscribedHands.leftHand.isTracked}, right tracked={subscribedHands.rightHand.isTracked}";
            var elapsed = Time.realtimeSinceStartup - intervalStart;
            report.dynamicHandUpdatesHz = elapsed > 0 ? dynamicHandUpdates / elapsed : 0;
            intervalStart = Time.realtimeSinceStartup;
            dynamicHandUpdates = 0;
            report.displayRefreshHz = 0;
            if (display != null) display.TryGetDisplayRefreshRate(out report.displayRefreshHz);
#if ENABLE_PICO_OPENXR_SDK
            if (display != null && DisplayRefreshRateFeature.isExtensionEnable)
                report.supportedRefreshRates = DisplayRefreshRateFeature.GetDisplayFrequenciesAvailable();
            if (display != null && PassthroughFeature.isExtensionEnable)
            {
                if (PassthroughFeature.IsPassthroughSupported())
                {
                    PassthroughFeature.EnableVideoSeeThrough = true;
                    report.passthroughState = "Supported; enabled=" + PassthroughFeature.EnableVideoSeeThrough;
                }
                else report.passthroughState = "PICO runtime reports passthrough unsupported";
            }
            else report.passthroughState = "PICO passthrough extension/session unavailable";
#else
            report.passthroughState = "PICO OpenXR scripting define is absent";
#endif
            if (FrameTimingManager.GetLatestTimings(1, timings) > 0 && timings[0].gpuFrameTime > 0)
            {
                report.latestCpuFrameMs = timings[0].cpuFrameTime;
                report.latestGpuFrameMs = timings[0].gpuFrameTime;
                report.frameTimingState = "Runtime supplied CPU/GPU timings";
            }
            else report.frameTimingState = "GPU frame timings unavailable from this runtime";
            var json = JsonUtility.ToJson(report, true);
            File.WriteAllText(Path.Combine(Application.persistentDataPath, "m0-platform.json"), json);
            Debug.Log("RERUN_XR_M0_PLATFORM " + json);
            if (label != null) label.text = "Rerun XR — M0/S2\n" + report.xrDisplayState + "\n" +
                report.graphicsApi + " · " + report.stereoRenderingMode + "\n" + report.handTrackingState + "\n" +
                report.passthroughState;
        }

        void OnDestroy()
        {
            if (subscribedHands != null) subscribedHands.updatedHands -= OnUpdatedHands;
        }
    }
}
