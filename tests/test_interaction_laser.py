"""Exercise the production beam persistence reducer without a Unity process."""
from pathlib import Path
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]


class InteractionLaserTests(unittest.TestCase):
    def test_visibility_immediate_miss_reacquisition_and_tracking_loss(self):
        source = ROOT / 'clients/unity/Assets/RerunXRUnityClient/Runtime/InteractionLaserState.cs'
        harness = r'''
using System;
using RerunXR.Presentation;
namespace UnityEngine { public static class Mathf { public static float MoveTowards(float a,float b,float d)=>a<b?Math.Min(a+d,b):Math.Max(a-d,b); } }
class Program {
 static void Check(bool ok,string message) { if(!ok)throw new Exception(message); }
 static bool Near(float a,float b)=>Math.Abs(a-b)<.001;
 static void Main() {
  var beam=new InteractionLaserState();
  beam.Advance(0,true,true,2);Check(Near(beam.Visibility,0),"appearance should begin at origin");
  beam.Advance(.0625,true,true,2);Check(Near(beam.Visibility,.5f),"half appearance");
  beam.Advance(.125,true,true,2);Check(Near(beam.Visibility,1),"full appearance");
  beam.Advance(.126,true,false,float.PositiveInfinity);Check(Near(beam.Visibility,0)&&Near(beam.Distance,0),"first missed update must hide and forget depth");
  beam.Advance(1.1,true,true,3);beam.Advance(1.35,true,true,3);Check(Near(beam.Visibility,1)&&Near(beam.Distance,3),"reacquire new target");
  // A valid capture anchor is supplied as the current target, rather than an old hover hit.
  beam.Advance(1.36,true,true,3.1f);Check(Near(beam.Visibility,1)&&Near(beam.Distance,3.1f),"live capture anchor disappears on hover miss");
  beam.Advance(1.37,true,false,0);Check(Near(beam.Visibility,0),"capture release in empty space must hide immediately");
  beam.Advance(2,true,true,4);beam.Advance(2.1,true,true,4);
  beam.Advance(2.11,false,false,0);Check(Near(beam.Visibility,0),"tracking loss must hide immediately");
  beam.Advance(2.2,true,true,1);Check(Near(beam.Visibility,0),"tracking recovery restarts appearance");
  var other=new InteractionLaserState();other.Advance(0,true,true,5);other.Advance(.25,true,true,5);beam.Reset();Check(Near(other.Visibility,1),"hands have independent state");
  var intent=new HandLaserExtensionState();
  Check(!intent.Advance(true,.05f,.65f,false),"resting lap hidden");
  Check(!intent.Advance(true,0,.45f,false),"hand at side hidden");
  Check(!intent.Advance(true,.3f,.65f,false),"forward lap pose hidden");
  Check(intent.Advance(true,.35f,.3f,false),"held forward visible");
  Check(intent.Advance(true,.23f,.53f,false),"forward and vertical hysteresis hold");
  Check(!intent.Advance(true,.19f,.3f,false),"retraction hides");
  Check(!intent.Advance(true,.23f,.3f,false),"threshold chatter stays hidden");
  Check(intent.Advance(true,.25f,.5f,false),"inclusive entry bounds");
  Check(!intent.Advance(true,.3f,.57f,false),"lowering into lap hides");
  Check(intent.Advance(true,0,.7f,true),"active hand ray capture keeps beam");
  Check(!intent.Advance(true,0,.7f,false),"release restores resting gate");
  Check(!intent.Advance(false,.35f,.3f,true),"tracking loss wins over capture");
  Check(!intent.Advance(true,.23f,.3f,false),"tracking recovery resets hysteresis");
  var left=new HandLaserExtensionState();var right=new HandLaserExtensionState();
  Check(left.Advance(true,.35f,.3f,false)&&right.Advance(true,.35f,.3f,false),"left and right symmetric");
  left.Reset();Check(!left.Extended&&right.Extended,"independent hands and reset");
  // Inputs are relative to the head, so lowering the entire seated rig changes neither measure.
  Check(intent.Advance(true,.35f,.3f,false),"seated forward pose visible");
  Console.WriteLine("PASS production hand extension/rest/lap/capture/hysteresis lifecycle");
  Console.WriteLine("PASS production laser immediate miss/live capture/reacquisition/tracking lifecycle");
 }
}
'''
        with tempfile.TemporaryDirectory(prefix='rerun-laser-') as directory:
            folder=Path(directory)
            (folder/'Program.cs').write_text(harness)
            (folder/'InteractionLaserState.cs').write_text(source.read_text())
            (folder/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net9.0</TargetFramework></PropertyGroup></Project>')
            result=subprocess.run(['dotnet','run','--project',str(folder/'Test.csproj')],capture_output=True,text=True,timeout=120)
            self.assertEqual(result.returncode,0,result.stdout+result.stderr)
            print(result.stdout)

    def test_extension_uses_yaw_only_and_only_gates_visuals(self):
        source = (ROOT / 'clients/unity/Assets/RerunXRUnityClient/Runtime/TimelinePointerInput.cs').read_text()
        self.assertIn('Quaternion.Euler(0, head.eulerAngles.y, 0) * Vector3.forward', source)
        self.assertIn('Vector3.Dot(pointer.Position - head.position, yawForward)', source)
        self.assertIn('head.position.y - pointer.Position.y, handRayCaptured', source)
        self.assertIn('pointer.Controller || extended', source)
        self.assertIn('bool handRayCaptured = workspaceLaserCapture || pointerOwner == side && pointer.Held && previousHeld && !ownerEye && previousSource != 2 && HasRoutedCapture;', source)
        self.assertIn('if (tracked && pointer.Hit)\n                    hoverPointers.Add', source)
