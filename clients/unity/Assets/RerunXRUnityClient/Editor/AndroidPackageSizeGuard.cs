#if UNITY_EDITOR
using System.IO;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
namespace RerunXR.Spikes.Editor
{
    /// <summary>The approved offline-example APK budget is a build gate, not a reporting hint.</summary>
    public sealed class AndroidPackageSizeGuard:IPostprocessBuildWithReport
    {
        public const long MaximumBytes=500L*1024*1024;
        public int callbackOrder=>1000;
        public void OnPostprocessBuild(BuildReport report)
        {
            var path=report.summary.outputPath;
            if(path.EndsWith(".apk",System.StringComparison.OrdinalIgnoreCase)&&File.Exists(path)&&new FileInfo(path).Length>MaximumBytes)
                throw new BuildFailedException("APK exceeds the agreed 500 MiB cap. Inspect bundled replay archive sizes; do not install or distribute this build.");
        }
    }
}
#endif
