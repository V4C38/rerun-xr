"""Exercise the production Android build guard against generated package inputs."""
from pathlib import Path
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]


class AndroidBuildAdmission(unittest.TestCase):
    def test_catalogue_budget_and_exact_archive_inventory(self):
        guard = ROOT/'clients/unity/Assets/RerunXRUnityClient/Editor/AndroidPackageSizeGuard.cs'
        shim = r'''
namespace UnityEngine { public static class Application { public static string dataPath,streamingAssetsPath; } }
namespace UnityEditor { public enum BuildTarget { Android,StandaloneOSX } }
namespace UnityEditor.Build.Reporting {
 public class BuildReport { public Summary summary=new(); }
 public class Summary { public UnityEditor.BuildTarget platform;public string outputPath; }
}
namespace UnityEditor.Build {
 public interface IPreprocessBuildWithReport { int callbackOrder {get;} void OnPreprocessBuild(UnityEditor.Build.Reporting.BuildReport r); }
 public interface IPostprocessBuildWithReport { int callbackOrder {get;} void OnPostprocessBuild(UnityEditor.Build.Reporting.BuildReport r); }
 public class BuildFailedException:Exception { public BuildFailedException(string s):base(s){} }
}
class Program {
 static void Reject(Action action){try{action();}catch(UnityEditor.Build.BuildFailedException){return;}throw new Exception("Invalid package admitted");}
 static void Main(){
  var root=Path.Combine(Path.GetTempPath(),"apk-admission-"+Guid.NewGuid());
  try {
   UnityEngine.Application.dataPath=Path.Combine(root,"clients/unity/Assets");
   UnityEngine.Application.streamingAssetsPath=Path.Combine(UnityEngine.Application.dataPath,"StreamingAssets");
   var assets=Path.Combine(UnityEngine.Application.streamingAssetsPath,"RerunXRExamples");Directory.CreateDirectory(assets);
   var config=Path.Combine(root,"preparation/selection-six/catalogue.json");Directory.CreateDirectory(Path.GetDirectoryName(config));File.WriteAllText(config,"{\"apk_limit_bytes\":32}");
   File.WriteAllText(Path.Combine(assets,"index.json"),"{\"recordings\":[{\"archive_file\":\"current.rxba.zst\"}]}");
   var report=new UnityEditor.Build.Reporting.BuildReport();report.summary.platform=UnityEditor.BuildTarget.Android;
   var guard=new RerunXR.Spikes.Editor.AndroidPackageSizeGuard();
   Reject(()=>guard.OnPreprocessBuild(report));
   File.WriteAllText(Path.Combine(assets,"current.rxba.zst"),"fixture");File.WriteAllText(Path.Combine(assets,"current.rxba.zst.meta"),"metadata");guard.OnPreprocessBuild(report);
   foreach(var suffix in new[]{".rxba.zst",".zip",".rxr"}){var stale=Path.Combine(assets,"retired"+suffix);File.WriteAllText(stale,"retired");Reject(()=>guard.OnPreprocessBuild(report));File.Delete(stale);}
   report.summary.outputPath=Path.Combine(root,"app.apk");File.WriteAllBytes(report.summary.outputPath,new byte[32]);guard.OnPostprocessBuild(report);
   File.WriteAllBytes(report.summary.outputPath,new byte[33]);Reject(()=>guard.OnPostprocessBuild(report));
   File.WriteAllText(config,"{\"apk_limit_bytes\":33}");guard.OnPostprocessBuild(report);
   report.summary.platform=UnityEditor.BuildTarget.StandaloneOSX;Directory.Delete(assets,true);guard.OnPreprocessBuild(report);
   Console.WriteLine("PASS Android package admission: missing/retired archives rejected before build, metadata allowed, exact catalogue budget enforced");
  }finally{Directory.Delete(root,true);}
 }
}
'''
        with tempfile.TemporaryDirectory(prefix='rerun-xr-apk-admission-') as directory:
            root = Path(directory)
            (root/'Program.cs').write_text(guard.read_text()+'\n'+shim)
            reference = ROOT/'clients/dotnet/RerunXRClient/RerunXRClient.csproj'
            (root/'Harness.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net9.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><DefineConstants>UNITY_EDITOR</DefineConstants></PropertyGroup><ItemGroup><ProjectReference Include="{reference}" /></ItemGroup></Project>')
            result = subprocess.run(['dotnet','run','--project',str(root/'Harness.csproj'),'--artifacts-path',str(root/'artifacts')],capture_output=True,text=True,timeout=120)
            self.assertEqual(result.returncode,0,result.stdout+result.stderr)
            print(result.stdout,end='')
