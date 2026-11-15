"""Run the production batch diagnostic classifier without launching Unity."""
import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]


class EditModeDiagnostics(unittest.TestCase):
    @unittest.skipUnless(shutil.which('dotnet'), 'dotnet SDK required')
    def test_only_known_renders_editmode_diagnostics_are_admitted(self):
        source = (ROOT/'clients/unity/Assets/RerunXRUnityClient/Editor/UiSynchronousVerificationBatch.cs').read_text()
        helper = source.split('        internal static bool ExpectedEditModeDiagnostic', 1)[1].split('        static readonly Dictionary', 1)[0]
        helper = 'internal static bool ExpectedEditModeDiagnostic' + helper
        program = r'''
using System;
enum LogType { Error, Assert, Warning, Log, Exception }
static class Probe {
HELPER
static void Need(bool value,string message) { if(!value) throw new Exception(message); }
static void Main() {
const string destroy="Destroy may not be called from edit mode! Use DestroyImmediate instead.\nDestroying an object in edit mode destroys it permanently.";
const string material="Instantiating material due to calling renderer.material during edit mode. This will leak materials into the scene. You most likely want to use renderer.sharedMaterial instead.";
const string audit="\nRerunXR.Spikes.Editor.UiAuditVerification:Run ()";
string Doc()=>"UnityEngine.Object:Destroy ()\nRerunXR.Presentation.IllustratedDocument:SetContent ()"+audit;
string Hero()=>"UnityEngine.Object:Destroy ()\nRerunXR.Presentation.ExampleHero:HideImmediately ()"+audit;
string Aim()=>"UnityEngine.Renderer:get_material ()\nRerunXR.Presentation.TimelinePointerInput:ShowAim ()"+audit;
Need(ExpectedEditModeDiagnostic("renders",destroy,Doc(),LogType.Error,false),"known document diagnostic rejected");
Need(ExpectedEditModeDiagnostic("renders",destroy,Hero(),LogType.Error,false),"known hero diagnostic rejected");
Need(ExpectedEditModeDiagnostic("renders",material,Aim(),LogType.Error,false),"known aim diagnostic rejected");
Need(!ExpectedEditModeDiagnostic("renders",destroy,Doc(),LogType.Error,true),"runtime error admitted");
Need(!ExpectedEditModeDiagnostic("windows",destroy,Doc(),LogType.Error,false),"other check error admitted");
Need(!ExpectedEditModeDiagnostic("renders",destroy,Doc(),LogType.Exception,false),"exception admitted");
Need(!ExpectedEditModeDiagnostic("renders",destroy,Doc(),LogType.Assert,false),"assertion admitted");
Need(!ExpectedEditModeDiagnostic("renders",destroy,Doc().Replace("IllustratedDocument:SetContent", "Other:SetContent"),LogType.Error,false),"unknown producer admitted");
Need(!ExpectedEditModeDiagnostic("renders",destroy,Doc().Replace(audit,""),LogType.Error,false),"nonfixture origin admitted");
Need(!ExpectedEditModeDiagnostic("renders","Unknown rendering failure",Doc(),LogType.Error,false),"unknown diagnostic admitted");
Need(!ExpectedEditModeDiagnostic("renders",material,Doc(),LogType.Error,false),"material error from wrong producer admitted");
Need(!ExpectedEditModeDiagnostic("renders",null,Doc(),LogType.Error,false),"missing message admitted");
Need(!ExpectedEditModeDiagnostic("renders",destroy,null,LogType.Error,false),"missing stack admitted");
Console.WriteLine("PASS 13 production diagnostic classifier cases");
}
}
'''.replace('HELPER', helper)
        with tempfile.TemporaryDirectory(prefix='rerun-xr-editmode-diagnostics-') as directory:
            folder = Path(directory)
            (folder/'Program.cs').write_text(program)
            (folder/'Probe.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net9.0</TargetFramework></PropertyGroup></Project>')
            result = subprocess.run(['dotnet','run','--project',str(folder/'Probe.csproj'),'--artifacts-path',str(folder/'artifacts')],capture_output=True,text=True,timeout=120)
            self.assertEqual(result.returncode,0,result.stdout+result.stderr)


if __name__ == '__main__':
    unittest.main()
