#if UNITY_EDITOR
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
namespace RerunXR.Spikes.Editor
{
    /// <summary>The approved offline-example APK budget is a build gate, not a reporting hint.</summary>
    public sealed class AndroidPackageSizeGuard:IPreprocessBuildWithReport,IPostprocessBuildWithReport
    {
        static long MaximumBytes => (long)JObject.Parse(File.ReadAllText(
            Path.GetFullPath(Path.Combine(Application.dataPath,"../../../preparation/selection-six/catalogue.json"))))["apk_limit_bytes"];
        public int callbackOrder=>1000;
        public void OnPreprocessBuild(BuildReport report)
        {
            if(report.summary.platform!=UnityEditor.BuildTarget.Android)return;
            var root=Path.Combine(Application.streamingAssetsPath,"RerunXRExamples");
            var index=JObject.Parse(File.ReadAllText(Path.Combine(root,"index.json")));
            var expected=((JArray)index["recordings"]).Select(row=>(string)row["archive_file"]).ToHashSet();
            var actual=Directory.GetFiles(root).Where(path=>path.EndsWith(".rxba.zst")||path.EndsWith(".zip")||path.EndsWith(".rxr")).Select(Path.GetFileName).ToHashSet();
            if(!actual.SetEquals(expected))
                throw new BuildFailedException("Bundled recording archives differ from the catalogue. Materialize and retire obsolete generated content before building.");
        }
        public void OnPostprocessBuild(BuildReport report)
        {
            var path=report.summary.outputPath;
            if(path.EndsWith(".apk",System.StringComparison.OrdinalIgnoreCase)&&File.Exists(path)&&new FileInfo(path).Length>MaximumBytes)
                throw new BuildFailedException("APK exceeds the catalogue size cap. Inspect bundled replay archive sizes; do not install or distribute this build.");
        }
    }
}
#endif
