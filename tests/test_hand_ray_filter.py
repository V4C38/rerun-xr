"""Run the anatomical ray and adaptive pose filter at headset sampling rates."""
from pathlib import Path
import unittest
from csharp_harness import execute

ROOT=Path(__file__).resolve().parents[1]
RUNTIME=ROOT/'clients/unity/Assets/RerunXRUnityClient/Runtime'
SHIM=r'''
namespace UnityEngine {
 public struct Vector3 {
  public float x,y,z;public Vector3(float x,float y,float z){this.x=x;this.y=y;this.z=z;}
  public static Vector3 zero=>new(0,0,0);public static Vector3 right=>new(1,0,0);public static Vector3 forward=>new(0,0,1);public static Vector3 up=>new(0,1,0);
  public float sqrMagnitude=>x*x+y*y+z*z;public float magnitude=>MathF.Sqrt(sqrMagnitude);public Vector3 normalized=>magnitude>0?this*(1/magnitude):zero;
  public static Vector3 operator+(Vector3 a,Vector3 b)=>new(a.x+b.x,a.y+b.y,a.z+b.z);public static Vector3 operator-(Vector3 a,Vector3 b)=>new(a.x-b.x,a.y-b.y,a.z-b.z);public static Vector3 operator*(Vector3 a,float b)=>new(a.x*b,a.y*b,a.z*b);
  public static Vector3 Cross(Vector3 a,Vector3 b)=>new(a.y*b.z-a.z*b.y,a.z*b.x-a.x*b.z,a.x*b.y-a.y*b.x);
 }
 public struct Quaternion {
  System.Numerics.Quaternion q;Quaternion(System.Numerics.Quaternion q){this.q=q;}
  public static Quaternion identity=>new(System.Numerics.Quaternion.Identity);
  public static Quaternion AngleAxis(float a,Vector3 axis)=>new(System.Numerics.Quaternion.CreateFromAxisAngle(new(axis.x,axis.y,axis.z),a*MathF.PI/180));
  public static Quaternion Slerp(Quaternion a,Quaternion b,float t)=>new(System.Numerics.Quaternion.Slerp(a.q,b.q,t));
  public static float Angle(Quaternion a,Quaternion b)=>2*MathF.Acos(Math.Clamp(MathF.Abs(System.Numerics.Quaternion.Dot(a.q,b.q)),-1,1))*180/MathF.PI;
  public static Quaternion LookRotation(Vector3 f,Vector3 up){var r=Vector3.Cross(up,f).normalized;var u=Vector3.Cross(f,r);return new(System.Numerics.Quaternion.CreateFromRotationMatrix(new System.Numerics.Matrix4x4(r.x,r.y,r.z,0,u.x,u.y,u.z,0,f.x,f.y,f.z,0,0,0,0,1)));}
  public static Quaternion operator*(Quaternion a,Quaternion b)=>new(a.q*b.q);
  public static Vector3 operator*(Quaternion a,Vector3 b){var p=System.Numerics.Vector3.Transform(new(b.x,b.y,b.z),a.q);return new(p.X,p.Y,p.Z);}
 }
 public struct Ray {public Vector3 origin,direction;public Ray(Vector3 p,Vector3 d){origin=p;direction=d.normalized;}}
 public static class Mathf { public static float Lerp(float a,float b,float t)=>a+(b-a)*Math.Clamp(t,0,1); }
}
'''.replace('Vector3','Vector3')
CHECKS=r'''
class Program {
 static void Need(bool ok,string why){if(!ok)throw new Exception(why);}
 static float Yaw(Ray ray)=>MathF.Atan2(ray.direction.x,ray.direction.z)*180/MathF.PI;
 static Quaternion Rot(float angle)=>Quaternion.AngleAxis(angle,Vector3.up);
 static void Main(){
  foreach(bool left in new[]{false,true}) {
   var index=new Vector3(left?.035f:-.035f,0,.09f);var little=new Vector3(left?-.035f:.035f,0,.09f);
   Need(HandRayFilter.TryPalmFrame(Vector3.zero,index,little,left,out var palm),"anatomical palm invalid");
   var ray=new HandRayFilter().Filter(Vector3.zero,palm,0,35);
   Need(MathF.Abs(Yaw(ray))<.01f&&MathF.Abs(ray.direction.y+MathF.Sin(35*MathF.PI/180))<.0001f,"mirrored flat palm lost35degree downward aim");
   // Tips, thumb and provider aim flags are absent from this API: pinch cannot alter rigid palm aim.
   var filter=new HandRayFilter();var before=filter.Filter(Vector3.zero,palm,0,35);
   for(int i=1;i<100;i++){var after=filter.Filter(Vector3.zero,palm,i/90.0,35);Need((after.direction-before.direction).sqrMagnitude<1e-10f&&(after.origin-before.origin).sqrMagnitude<1e-10f,"pinch independent palm drifted");}
  }
  Need(!HandRayFilter.TryPalmFrame(Vector3.zero,Vector3.zero,Vector3.zero,false,out _),"degenerate palm accepted");
  Need(!HandRayFilter.TryPalmFrame(new Vector3(float.NaN,0,0),Vector3.right,Vector3.forward,false,out _),"nonfinite palm accepted");
  foreach(int hz in new[]{72,90,120}) {
   var filter=new HandRayFilter();double angleError=0,originError=0,rawAngle=0,rawOrigin=0;int count=0;
   for(int i=0;i<hz*3;i++) {
    float a=.3f*MathF.Sin((float)(i*2*Math.PI*27/hz)),p=.002f*MathF.Sin((float)(i*2*Math.PI*31/hz));
    var ray=filter.Filter(new Vector3(p,0,0),Rot(a),i/(double)hz,0);
    if(i>hz){count++;angleError+=Yaw(ray)*Yaw(ray);originError+=ray.origin.x*ray.origin.x;rawAngle+=a*a;rawOrigin+=p*p;}
   }
   double angularRatio=Math.Sqrt(angleError/rawAngle),originRatio=Math.Sqrt(originError/rawOrigin);
   Need(angularRatio<=1.0/3&&originRatio<=1.0/3,$"{hz}Hz insufficient jitter reduction angle={angularRatio} origin={originRatio}");
   filter.Reset();Ray last=default;
   for(int i=0;i<hz*2;i++)last=filter.Filter(new Vector3(.5f*i/hz,0,0),Rot(90f*i/hz),i/(double)hz,0);
   float finalAngle=90f*(hz*2-1)/hz;float angularLag=MathF.Abs(finalAngle-Yaw(last))/90;
   float originLag=MathF.Abs(.5f*(hz*2-1)/hz-last.origin.x)/.5f;
   Need(angularLag<=.035f&&originLag<=.035f,$"{hz}Hz ramp lag angular={angularLag} origin={originLag}");
   filter.Reset();for(int i=0;i<hz;i++)filter.Filter(Vector3.zero,Rot(0),i/(double)hz,0);
   double reached=-1;
   for(int i=0;i<hz;i++){last=filter.Filter(Vector3.zero,Rot(10),1+i/(double)hz,0);if(Yaw(last)>=9){reached=(i+1)/(double)hz;break;}}
   Need(reached>0&&reached<=.045,$"{hz}Hz10degree step latency={reached}");
   Console.WriteLine($"PASS {hz}Hz jitter ratio angle={angularRatio:F3} origin={originRatio:F3}; ramp lag={angularLag*1000:F1}/{originLag*1000:F1}ms;step={reached*1000:F1}ms");
  }
  var calibrated=new HandRayFilter();calibrated.Filter(Vector3.zero,Rot(0),0,35,.09f);Need(MathF.Abs(calibrated.BeamStart-.10f)<1e-6f,"beam did not start1cm beyond palm");
  calibrated.Filter(Vector3.zero,Rot(0),.01,35,.14f);Need(MathF.Abs(calibrated.BeamStart-.10f)<1e-6f,"beam start moved during pinch or palm noise");
  calibrated.Reset();calibrated.Filter(Vector3.zero,Rot(0),.02,35,.11f);Need(MathF.Abs(calibrated.BeamStart-.12f)<1e-6f,"tracking acquisition did not recalibrate beam start");
  var first=new HandRayFilter();var second=new HandRayFilter();first.Filter(Vector3.zero,Rot(0),0,0);var independent=second.Filter(new Vector3(2,0,0),Rot(90),0,0);
  first.Filter(Vector3.right,Rot(45),.01,0);var same=second.Filter(new Vector3(2,0,0),Rot(90),.01,0);Need((same.origin-independent.origin).sqrMagnitude<1e-10f&&MathF.Abs(Yaw(same)-90)<.001f,"hand filters shared state");
  var reseed=first.Filter(new Vector3(3,0,0),Rot(-45),1,0);Need(reseed.origin.x==3&&MathF.Abs(Yaw(reseed)+45)<.001f,"long tracking gap did not reseed");
  first.Reset();reseed=first.Filter(new Vector3(4,0,0),Rot(30),1.01,0);Need(reseed.origin.x==4&&MathF.Abs(Yaw(reseed)-30)<.001f,"lifecycle reset retained old pose");
  reseed=first.Filter(new Vector3(5,0,0),Rot(20),.5,0);Need(reseed.origin.x==5&&MathF.Abs(Yaw(reseed)-20)<.001f,"time reversal retained old pose");
  var wrap=new HandRayFilter();wrap.Filter(Vector3.zero,Rot(179),0,0);var wrapped=wrap.Filter(Vector3.zero,Rot(-179),.01,0);Need(MathF.Abs(Yaw(wrapped))>175,"orientation filter crossed long180degree arc");
 }
}
'''

class HandRayFilterTests(unittest.TestCase):
    def test_actual_anatomical_filter_jitter_latency_and_lifecycle(self):
        vector=(ROOT/'clients/unity/Assets/RerunXRUnityClient/Runtime/OneEuroVector3.cs').read_text()
        # Locate the actual shared numeric implementation rather than mirror its math.
        numeric=next(p for p in (ROOT/'clients').rglob('*.cs') if 'class OneEuroVectorFilter' in p.read_text(errors='ignore'))
        sources=[numeric.read_text(),vector,(RUNTIME/'HandRayFilter.cs').read_text()]
        cleaned='\n'.join('\n'.join(line for line in source.splitlines() if not line.startswith('using ')) for source in sources)
        execute('using System;using UnityEngine;using RerunXR.Client;using RerunXR.Presentation;\n'+SHIM+cleaned+CHECKS)
