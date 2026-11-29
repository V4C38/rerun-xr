"""Numerical checks for the production hand tip follower."""
from pathlib import Path
import unittest
from csharp_harness import execute
from test_hand_ray_filter import SHIM

ROOT=Path(__file__).resolve().parents[1]
class HandRayEndpointTests(unittest.TestCase):
    def test_world_tip_has_lag_without_overshoot_at_headset_rates(self):
        shim=SHIM.replace('public static Vector3 Cross(', 'public static float Dot(Vector3 a,Vector3 b)=>a.x*b.x+a.y*b.y+a.z*b.z;\n  public static Vector3 Cross(')
        shim=shim.replace('public static Vector3 Cross(', r'''public static float Distance(Vector3 a,Vector3 b)=>(a-b).magnitude;
  // Unity's public SmoothDamp vector algorithm, supplied only as an engine shim.
  public static Vector3 SmoothDamp(Vector3 current,Vector3 target,ref Vector3 velocity,float smoothTime,float maxSpeed,float dt){
   float omega=2/MathF.Max(.0001f,smoothTime),x=omega*dt;
   float decay=1/(1+x+.48f*x*x+.235f*x*x*x);
   var change=current-target;var original=target;
   float maxChange=maxSpeed*smoothTime;
   if(change.sqrMagnitude>maxChange*maxChange)change=change.normalized*maxChange;
   target=current-change;var temp=(velocity+change*omega)*dt;
   velocity=(velocity-temp*omega)*decay;var output=target+(change+temp)*decay;
   if(Dot(original-current,output-original)>0){output=original;velocity=Vector3.zero;}
   return output;
  }
  public static Vector3 Cross(''')
        shim=shim.replace('public struct Ray {', 'public struct Ray {public Vector3 GetPoint(float d)=>origin+direction*d;')
        shim=shim.replace('public static class Mathf {', 'public static class Mathf {public const float Infinity=float.PositiveInfinity;public static float Max(float a,float b)=>MathF.Max(a,b);')
        # The shim already supplies normalized vectors for anatomical frame checks.
        source=(ROOT/'clients/unity/Assets/RerunXRUnityClient/Runtime/HandRayEndpoint.cs').read_text()
        source='\n'.join(line for line in source.splitlines() if not line.startswith('using '))
        checks=r'''
class Program {
 static void Need(bool ok,string message){if(!ok)throw new Exception(message);}
 static void Main(){
  foreach(int hz in new[]{72,90,120}) {
   var tip=new HandRayEndpoint();var initial=new Ray(Vector3.zero,Vector3.forward);
   tip.Advance(initial,1,0);var destination=new Vector3(1,0,3);var aim=new Ray(Vector3.zero,destination.normalized);
   float previous=Vector3.Distance(tip.Position,destination);double now=0;
   for(int i=1;i<=hz;i++) {
    now=i/(double)hz;tip.Advance(aim,destination.magnitude,now);
    var shown=tip.Position;float distance=Vector3.Distance(shown,destination);
    Need(distance<=previous+.000001f,"static tip target overshot");previous=distance;
    Need(aim.origin.sqrMagnitude==0&&(aim.direction-destination.normalized).sqrMagnitude<1e-10f,"visual tip changed input ray");
    if(i==1)Need(distance>1,"tip jumped directly to hand target");
   }
   Need(previous<.001f,"tip did not settle");
   var before=tip.Position;tip.Advance(aim,4,now+1.0/hz);Need(Vector3.Distance(tip.Position,before)<.1f,"depth change snapped tip");
   for(int i=2;i<=hz;i++)tip.Advance(aim,4,now+i/(double)hz);
   Need(MathF.Abs(tip.Position.magnitude-4)<.001f,"depth target not followed");
   // Empty space retains depth, while the smooth tip continues following direction.
   var away=new Ray(Vector3.zero,Vector3.right);tip.Advance(away,float.PositiveInfinity,2+1.0/hz);
   Need(tip.Position.x>0&&tip.Position.z>0,"no-hit transition snapped or stopped tip");
   double jitter=0,raw=0;
   tip.Reset();
   for(int i=0;i<hz*3;i++) {
    float x=.02f*MathF.Sin((float)(i*2*Math.PI*20/hz));var point=new Vector3(x,0,2);
    tip.Advance(new Ray(Vector3.zero,point.normalized),point.magnitude,i/(double)hz);
    if(i>hz){jitter+=tip.Position.x*tip.Position.x;raw+=x*x;}
   }
   Need(Math.Sqrt(jitter/raw)<.1,"tip did not smooth stationary jitter");
   Console.WriteLine($"PASS tip {hz}Hz: smooth angular/depth travel, no overshoot, input unchanged, noise ratio={Math.Sqrt(jitter/raw):F3}");
  }
  var left=new HandRayEndpoint();var right=new HandRayEndpoint();left.Advance(new Ray(Vector3.zero,Vector3.forward),1,0);right.Advance(new Ray(Vector3.zero,Vector3.right),3,0);left.Reset();Need(right.Position.x==3,"hands shared endpoint state");
  left.Advance(new Ray(Vector3.zero,Vector3.forward),2,1);Need(left.Position.z==2,"reset did not seed current target");
  left.Advance(new Ray(Vector3.zero,Vector3.right),3,2);Need(left.Position.x==3,"tracking gap retained delayed tip");
  left.Advance(new Ray(Vector3.zero,Vector3.forward),2,1);Need(left.Position.z==2,"time reversal retained delayed tip");
 }
}
'''
        execute('using System;using UnityEngine;using RerunXR.Presentation;\n'+shim+source+checks)
