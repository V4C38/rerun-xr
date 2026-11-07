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
        public static float StartupOpacity;
        GameObject sky;Material skyMaterial;
        void EnsureSky(Camera camera)
        {
            if(sky!=null)return;
            sky=GameObject.CreatePrimitive(PrimitiveType.Sphere);sky.name="Workspace gradient sky";Destroy(sky.GetComponent<Collider>());sky.transform.SetParent(transform,false);sky.transform.localScale=Vector3.one*100;
            skyMaterial=new Material(Resources.Load<Shader>("WorkspaceGradient"));sky.GetComponent<Renderer>().sharedMaterial=skyMaterial;
            sky.GetComponent<Renderer>().shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
        }
        void OnDestroy(){StartupOpacity=0;if(skyMaterial!=null)Destroy(skyMaterial);if(sky!=null)Destroy(sky);}

        void Update()
        {
            var camera=Camera.main;if(camera!=null){camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.clear;EnsureSky(camera);sky.transform.position=camera.transform.position;var opacity=BlackBackground?1:StartupOpacity;sky.GetComponent<Renderer>().enabled=opacity>.0001f;skyMaterial.SetFloat("_Opacity",opacity);var theme=FindFirstObjectByType<WorkspacePresenter>()?.theme;if(theme!=null){skyMaterial.SetColor("_Bottom",theme.backgroundBottom);skyMaterial.SetColor("_Top",theme.backgroundTop);}}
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
