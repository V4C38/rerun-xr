using UnityEngine.XR.OpenXR.Features;
namespace RerunXR.Presentation
{
#if UNITY_EDITOR
    [UnityEditor.XR.OpenXR.Features.OpenXRFeature(UiName="Rerun XR Camera Capture",Desc="Requests camera image and asynchronous camera lifecycle extensions.",Company="Rerun XR",Version="1.0.0",BuildTargetGroups=new[]{UnityEditor.BuildTargetGroup.Android},OpenxrExtensionStrings="XR_PICO_camera_image XR_EXT_future",FeatureId="com.rerunxr.camera")]
#endif
    public sealed class CameraCaptureFeature:OpenXRFeature {}
}
