using System;
using UnityEditor;
using UnityEditor.Android;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Apply pinned official Rerun branding to every Android launcher icon variant.</summary>
    public sealed class AndroidBrandingBuild : IPreprocessBuildWithReport
    {
        public int callbackOrder=>-1000;
        public void OnPreprocessBuild(BuildReport report)
        {
            if(report.summary.platform!=BuildTarget.Android)return;
            var icon=AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/RerunXRUnityClient/Resources/RerunXR/Brand/AppIcon.png");
            var background=AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/RerunXRUnityClient/Resources/RerunXR/Brand/IconBackground.png");
            if(icon==null||background==null)throw new BuildFailedException("Pinned Rerun Android launcher artwork is missing");
            PlayerSettings.SetIcons(NamedBuildTarget.Android,new[]{icon},IconKind.Any);
            foreach(var kind in new[]{AndroidPlatformIconKind.Adaptive,AndroidPlatformIconKind.Legacy,AndroidPlatformIconKind.Round})
            {
                var slots=PlayerSettings.GetPlatformIcons(NamedBuildTarget.Android,kind);
                foreach(var slot in slots)
                {
                    if(kind==AndroidPlatformIconKind.Adaptive)slot.SetTextures(new[]{background,icon});
                    else slot.SetTexture(icon);
                }
                PlayerSettings.SetPlatformIcons(NamedBuildTarget.Android,kind,slots);
            }
        }
    }
}
