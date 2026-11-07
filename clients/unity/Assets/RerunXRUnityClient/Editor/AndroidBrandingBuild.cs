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
            PlayerSettings.SplashScreen.show=false;PlayerSettings.SplashScreen.showUnityLogo=false;
            if(report.summary.platform!=BuildTarget.Android)return;
            foreach(var asset in new[]{"RerunWordmark.png","XRWordmark.png","Startup.wav","go2-moving-intro.bytes","arkit-scenes-intro.bytes"})
                if(!System.IO.File.Exists("Assets/RerunXRUnityClient/Resources/RerunXR/Brand/"+asset))throw new BuildFailedException("Missing onboarding asset: "+asset);
            var startup=AssetDatabase.LoadAssetAtPath<AudioClip>("Assets/RerunXRUnityClient/Resources/RerunXR/Brand/Startup.wav");
            if(startup==null||Math.Abs(startup.length-3.5f)>.01f)throw new BuildFailedException("Startup audio must be 3.5 seconds");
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
