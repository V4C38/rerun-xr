"""Production hand roll visibility uses an anatomical, unpitched rigid palm frame."""
from pathlib import Path
import unittest
from csharp_harness import execute
from test_hand_ray_filter import SHIM
ROOT=Path(__file__).resolve().parents[1]

class HandLaserRollTests(unittest.TestCase):
    def test_mirrored_range_reentry_and_gravity_frame(self):
        shim=SHIM.replace('public static Vector3 Cross(', 'public static float Dot(Vector3 a,Vector3 b)=>a.x*b.x+a.y*b.y+a.z*b.z;public static Vector3 Cross(')
        source=(ROOT/'clients/unity/Assets/RerunXRUnityClient/Runtime/HandLaserRollState.cs').read_text()
        source='\n'.join(line for line in source.splitlines() if not line.startswith('using '))
        checks=r'''
class Program {
 static void Need(bool b,string why){if(!b)throw new Exception(why);}
 static Vector3 D(float angle,bool left,Quaternion yaw)=>yaw*(Quaternion.AngleAxis(angle*(left?1:-1),Vector3.forward)*Vector3.up);
 static void Main(){
  foreach(bool left in new[]{false,true})foreach(float yawAngle in new[]{0f,70f,180f,-120f}){
   var yaw=Quaternion.AngleAxis(yawAngle,Vector3.up);var f=yaw*Vector3.forward;
   foreach(float angle in new[]{-25f,0f,45f,90f}){
    var gate=new HandLaserRollState();Need(gate.Advance(true,f,D(angle,left,yaw),left),"inclusive range failed");
    Need(HandLaserRollState.TryDegrees(f,D(angle,left,yaw),left,out var measured)&&MathF.Abs(measured-angle)<.001f,"handed roll sign or world yaw wrong");
   }
   foreach(float angle in new[]{-25.1f,90.1f,135f,180f}){var gate=new HandLaserRollState();Need(!gate.Advance(true,f,D(angle,left,yaw),left),"outside range accepted");}
   var state=new HandLaserRollState();Need(state.Advance(true,f,D(0,left,yaw),left),"palm down failed");
   Need(!state.Advance(true,f,D(-26,left,yaw),left),"lower exit failed");Need(!state.Advance(true,f,D(-24,left,yaw),left),"lower threshold chattered");Need(state.Advance(true,f,D(-23,left,yaw),left),"lower inset reentry failed");
   Need(!state.Advance(true,f,D(91,left,yaw),left),"upper exit failed");Need(!state.Advance(true,f,D(89,left,yaw),left),"upper threshold chattered");Need(state.Advance(true,f,D(88,left,yaw),left),"upper inset reentry failed");
   Need(!state.Advance(false,f,D(0,left,yaw),left),"tracking loss remained visible");Need(state.Advance(true,f,D(90,left,yaw),left),"fresh tracking acquisition lost inclusive edge");
   Need(!state.Advance(true,Vector3.up,Vector3.right,left),"undefined gravity roll accepted");
  }
  var a=new HandLaserRollState();var b=new HandLaserRollState();a.Advance(true,Vector3.forward,Vector3.up,true);b.Advance(true,Vector3.forward,Vector3.up,false);a.Reset();Need(!a.Visible&&b.Visible,"hands share state");
  Console.WriteLine("PASS production laser mirrored raw palm range, gravity/yaw, inclusive endpoints, 2degree reentry and tracking resets");
 }
}
'''
        execute('using System;using UnityEngine;using RerunXR.Presentation;\n'+shim+source+checks)
