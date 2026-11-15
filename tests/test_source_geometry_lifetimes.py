"""Run production pose-lifetime admission without Unity or altering source visibility."""
import subprocess
import tempfile
from pathlib import Path
import unittest
from test_connection_dialog_completion import ROOT, RUNTIME


class SourceGeometryLifetimeTests(unittest.TestCase):
    def test_original_pose_boundary_and_loop_rebuild(self):
        program = r'''
using System;using Newtonsoft.Json.Linq;using RerunXR.Client;using RerunXR.Presentation;
namespace RerunXR.Presentation {
 class FakeScene {public string Timeline="recording";public long? Cursor;}
 class FakeSession {public FakeScene Scene=new FakeScene();public long SourceGeneration=1;}
 class FakeManifest {public JObject Metadata=new JObject();}
 class FakeStore {public FakeManifest Manifest=new FakeManifest();}
 public sealed partial class WorkspacePresenter {
  internal FakeSession Session=new FakeSession();internal RecordingPresentationProfile ActivePresentationProfile;
  internal FakeStore localPackageStore=new FakeStore();bool dirty,meshMembershipDirty;long rendererChangeRevision=123,selectionRevision=123;
  internal int PickCancels;void CancelPickInput(){PickCancels++;}
  internal void Observe(){ObserveSourceGeometryLifetimes();}
  internal bool Rebuild=>dirty&&meshMembershipDirty&&rendererChangeRevision==-1&&selectionRevision==-1;
  internal void ResetObservation(){dirty=meshMembershipDirty=false;rendererChangeRevision=selectionRevision=123;}
 }
}
class Program {
 static void Need(bool value,string message){if(!value)throw new Exception(message);}
 static void Main(){
  const long first=1778055579617328896,last=1778055639578562560;
  string sha=new string('a',64);
  var profile=RecordingPresentationProfile.Read(new JObject{["schema"]=1,["source_sha256"]=sha,["geometry_lifetimes"]=new JArray(
   new JObject{["path"]="/world/go2/authored_wire_box",["timeline"]="recording",["start"]=first.ToString(),["end"]=last.ToString()},
   new JObject{["path"]="/world/go2/body_axes",["timeline"]="recording",["start"]=first.ToString(),["end"]=last.ToString()})},sha);
  var p=new WorkspacePresenter{ActivePresentationProfile=profile};p.localPackageStore.Manifest.Metadata["source_sha256"]=sha;
  var proxy=new SceneEntity{Parameters=new JObject{["entity_path"]="/world/go2/authored_wire_box"}};
  var axes=new SceneEntity{Parameters=new JObject{["entity_path"]="/world/go2/body_axes"}};
  var map=new SceneEntity{Parameters=new JObject{["entity_path"]="/world/prior_map"}};
  p.Session.Scene.Cursor=first-1;Need(!p.SourceGeometryAvailable(proxy)&&!p.SourceGeometryAvailable(axes),"identity-pose geometry admitted before original pose");Need(p.SourceGeometryAvailable(map),"unrelated prior map gated");
  p.Observe();Need(p.Rebuild&&p.PickCancels==1,"initial eligibility not installed");p.ResetObservation();p.Session.Scene.Cursor=first-2;p.Observe();Need(!p.Rebuild&&p.PickCancels==1,"same hidden interval churned membership");
  p.Session.Scene.Cursor=first;Need(p.SourceGeometryAvailable(proxy),"first original pose boundary excluded");p.Observe();Need(p.Rebuild&&p.PickCancels==2,"first-pose crossing did not rebuild unchanged payload membership");
  p.ResetObservation();p.Session.Scene.Cursor=last;Need(p.SourceGeometryAvailable(proxy),"last original pose boundary excluded");p.Observe();Need(!p.Rebuild,"same admitted interval churned membership");
  p.Session.Scene.Cursor=first-33096704;p.Observe();Need(!p.SourceGeometryAvailable(proxy)&&p.Rebuild&&p.PickCancels==3,"loop to crop start retained proxy or stale picks");
  p.Session.Scene.Cursor=last+1;Need(!p.SourceGeometryAvailable(proxy),"out-of-range pose admitted");
  p.Session.Scene.Cursor=first;p.Session.Scene.Timeline="log_time";Need(!p.SourceGeometryAvailable(proxy),"unqualified timeline admitted");
  p.Session.Scene.Cursor=null;Need(!p.SourceGeometryAvailable(proxy),"missing source cursor admitted");
  p.localPackageStore.Manifest.Metadata["source_sha256"]=new string('b',64);Need(p.SourceGeometryAvailable(proxy),"old profile affected a different source");
  p.Session.SourceGeneration++;p.ResetObservation();p.Observe();Need(p.Rebuild,"source replacement did not invalidate eligibility front");
  Need(p.Session.Scene.Cursor==null,"admission policy changed playback cursor");
  Console.WriteLine("PASS source-bound pose lifetime: exact boundaries, loop/seek reversal, timeline/source fencing, stable fronts and stale-pick cancellation");
 }
}
'''
        with tempfile.TemporaryDirectory(prefix='rerun-xr-source-lifetime-') as directory:
            folder = Path(directory)
            (folder/'Program.cs').write_text(program)
            project = ROOT/'clients/dotnet/RerunXRClient/RerunXRClient.csproj'
            (folder/'Harness.csproj').write_text(
                '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType>'
                '<TargetFramework>net9.0</TargetFramework></PropertyGroup><ItemGroup>'
                f'<ProjectReference Include="{project}" />'
                f'<Compile Include="{RUNTIME / "RecordingPresentationProfile.cs"}" />'
                f'<Compile Include="{RUNTIME / "WorkspacePresenter.SourceLifetimes.cs"}" />'
                '</ItemGroup></Project>')
            result = subprocess.run(['dotnet','run','--project',str(folder/'Harness.csproj'),
                                     '--artifacts-path',str(folder/'artifacts')],
                                    capture_output=True,text=True,timeout=120)
            self.assertEqual(result.returncode,0,result.stdout+result.stderr)
            print(result.stdout)
