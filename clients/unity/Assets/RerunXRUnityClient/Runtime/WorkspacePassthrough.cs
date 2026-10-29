using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;
#if ENABLE_PICO_OPENXR_SDK
using ByteDance.PICO.OpenXR;
#endif

namespace RerunXR.Presentation
{
    /// <summary>Owns the workspace's real-world background for the Android XR session.</summary>
    public sealed class WorkspacePassthrough : MonoBehaviour
    {
        readonly List<XRDisplaySubsystem> displays = new List<XRDisplaySubsystem>();
        public string State { get; private set; } = "waiting-for-xr";
        public static bool BlackBackground {get=>PlayerPrefs.GetInt("rerunxr.blackBackground",0)!=0;set{PlayerPrefs.SetInt("rerunxr.blackBackground",value?1:0);PlayerPrefs.Save();}}
        public static bool ShowEyeCursor {get=>PlayerPrefs.GetInt("rerunxr.showEyeCursor",0)!=0;set{PlayerPrefs.SetInt("rerunxr.showEyeCursor",value?1:0);PlayerPrefs.Save();}}
        float nextCheck;

        void Update()
        {
            var camera=Camera.main;if(camera!=null){camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=BlackBackground?Color.black:Color.clear;}
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PICO_OPENXR_SDK
            if (Time.realtimeSinceStartup < nextCheck) return;
            nextCheck = Time.realtimeSinceStartup + 1;
            SubsystemManager.GetSubsystems(displays);
            if (!displays.Exists(display => display.running)) { State = "waiting-for-xr"; return; }
            if (!PassthroughFeature.isExtensionEnable) { State = "extension-unavailable"; return; }
            if (!PassthroughFeature.IsPassthroughSupported()) { State = "unsupported"; return; }
            PassthroughFeature.EnableVideoSeeThrough = true;
            State = PassthroughFeature.EnableVideoSeeThrough ? "enabled" : "enable-failed";
#else
            State = "non-android-player";
#endif
        }

        void OnDisable()
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PICO_OPENXR_SDK
            if (State == "enabled" && PassthroughFeature.isExtensionEnable)
                PassthroughFeature.EnableVideoSeeThrough = false;
#endif
            State = "disabled";
        }
    }
}
