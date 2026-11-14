"""Run the actual spatial owner without Unity; only Unity's math ABI is shimmed."""
from pathlib import Path
import unittest
from csharp_harness import execute

SHIM = r'''
namespace UnityEngine {
 public struct Vector3 {
  public float x,y,z; public Vector3(float a,float b,float c){x=a;y=b;z=c;}
  public static Vector3 zero=>new(0,0,0);public static Vector3 up=>new(0,1,0);
  public float sqrMagnitude=>x*x+y*y+z*z;
  public static Vector3 operator+(Vector3 a,Vector3 b)=>new(a.x+b.x,a.y+b.y,a.z+b.z);
  public static Vector3 operator-(Vector3 a,Vector3 b)=>new(a.x-b.x,a.y-b.y,a.z-b.z);
  public static Vector3 operator*(Vector3 a,float b)=>new(a.x*b,a.y*b,a.z*b);
  public static bool operator==(Vector3 a,Vector3 b)=>(a-b).sqrMagnitude<1e-10f;
  public static bool operator!=(Vector3 a,Vector3 b)=>!(a==b);
  public override bool Equals(object o)=>o is Vector3 b&&this==b;public override int GetHashCode()=>System.HashCode.Combine(x,y,z);
  public static Vector3 ProjectOnPlane(Vector3 v,Vector3 n)=>v-n*((v.x*n.x+v.y*n.y+v.z*n.z)/n.sqrMagnitude);
 }
 public struct Quaternion {
  System.Numerics.Quaternion q; Quaternion(System.Numerics.Quaternion v){q=v;}
  public static Quaternion identity=>new(System.Numerics.Quaternion.Identity);
  public static Quaternion Euler(float x,float y,float z)=>new(System.Numerics.Quaternion.CreateFromYawPitchRoll(y*MathF.PI/180,x*MathF.PI/180,z*MathF.PI/180));
  public static Quaternion operator*(Quaternion a,Quaternion b)=>new(a.q*b.q);
  public static Vector3 operator*(Quaternion a,Vector3 v){var p=System.Numerics.Vector3.Transform(new(v.x,v.y,v.z),a.q);return new(p.X,p.Y,p.Z);}
 }
 public static class Mathf {
  public static float Max(float a,float b)=>MathF.Max(a,b);public static float Abs(float a)=>MathF.Abs(a);public static float Exp(float a)=>MathF.Exp(a);
  public static float Clamp(float v,float a,float b)=>Math.Clamp(v,a,b);public static float Lerp(float a,float b,float t)=>a+(b-a)*Clamp(t,0,1);
  public static float MoveTowards(float v,float goal,float step)=>Abs(goal-v)<=step?goal:v+MathF.Sign(goal-v)*step;
 }
}
namespace RerunXR.Presentation { public class MotionSystem {public UnityEngine.Vector3 targetPosition;public float targetYaw,targetScale;public bool manipulating;public WorkspaceSpatialPresentation SpatialPresentation;} }
'''
CHECKS = r'''
class Program {
 static void Need(bool ok,string text){if(!ok)throw new Exception(text);}
 static void Near(UnityEngine.Vector3 a,UnityEngine.Vector3 b,string text)=>Need((a-b).sqrMagnitude<1e-9f,text);
 static void Main(){
  var driver=new RerunXR.Presentation.MotionSystem{targetScale=.02f,SpatialPresentation=new RerunXR.Presentation.WorkspaceSpatialPresentation()};
  var accessor=new ScaleAccessor(driver);Need(accessor.ContentScale==.02f,"uninitialized model replaced fitted content scale");
  driver.SpatialPresentation.Initialize(UnityEngine.Vector3.zero,0,.3f,UnityEngine.Vector3.zero,.02f);
  driver.SpatialPresentation.AcceptInteraction();Need(accessor.ContentScale==.02f&&driver.SpatialPresentation.HasAcceptedInteraction,"accepted grab changed fitted scale");
  driver.SpatialPresentation.SetContentScale(.015f);driver.manipulating=true;var release=new ReleaseAccessor(driver);int releases=0;release.Released+=()=>releases++;release.Release();
  Need(accessor.ContentScale==.015f&&!driver.manipulating&&releases==1,"grab/release without scaling changed fitted content scale or retained capture");
  var s=new RerunXR.Presentation.WorkspaceSpatialPresentation();var c=new UnityEngine.Vector3(2,1,3);var pivot=new UnityEngine.Vector3(.2f,-.4f,.1f);
  s.Initialize(c,35,.3f,pivot,1);var rotation=UnityEngine.Quaternion.Euler(0,35,0);
  s.SetContentPose(new UnityEngine.Vector3(.3f,9,-.2f),45);s.SetContentScale(4);
  s.Evaluate(c,rotation,2,.016f,true,true,.0625f,out var pos,out var yaw,out var size);
  Near(pos+yaw*(pivot*size),c+rotation*s.ContentOffset,"scaled/rotated bottom anchor left platform");
  Need(s.ContentOffset.y==0&&s.ContentScale==4&&s.RadiusMultiplier==1,"data gesture changed circle or left platform plane");
  var revision=s.PresentedClip.Revision;s.Evaluate(c,rotation,2,.016f,true,true,.0625f,out pos,out yaw,out size);
  Need(s.PresentedClip.Revision==revision,"stationary clip invalidates asynchronous picking");
  s.SetRadiusMultiplier(100);s.SetPreview(RerunXR.Presentation.WorkspaceGrabRegion.Edge,.08f);
  s.Evaluate(c,rotation,2,1,true,true,.0625f,out pos,out yaw,out size);
  Need(MathF.Abs(s.PresentedClip.Radius-.75f)<1e-6f&&size==2&&s.ContentScale==4,"circle cap/bump changed data scale");
  Need(s.PresentedClip.ContainsWorldPoint(c+new UnityEngine.Vector3(.7f,100,0))&&!s.PresentedClip.ContainsWorldPoint(c+new UnityEngine.Vector3(.8f,0,0)),"clip is not radial cylinder");
  s.SetPreview(RerunXR.Presentation.WorkspaceGrabRegion.Center,.08f);s.Evaluate(c,rotation,2,1,true,true,.0625f,out pos,out yaw,out size);
  Need(size>2&&MathF.Abs(s.PresentedClip.Radius-.75f)<1e-6f,"content bump changed platform radius");
  Near(s.ContentOriginForScale(size,yaw)+yaw*(pivot*size),c+rotation*s.ContentOffset,"opening/menu scale lost base anchor");
  s.SetRadiusMultiplier(0);Need(MathF.Abs(s.DefaultRadius*s.RadiusMultiplier-.01f)<1e-6f,"existing radius floor changed");
  s.RestoreDefaultSizes();Need(s.RadiusMultiplier==1&&s.ContentScale==1&&s.PlatformCenter==c,"size reset changed room placement");
  s.Evaluate(c,rotation,1,1,true,false,.0625f,out pos,out yaw,out size);Need(!s.PresentedClip.Enabled,"hidden clip enabled");
  s.Reset();Need(!s.Initialized&&!s.PresentedClip.Enabled,"source reset retained spatial state");
  Console.WriteLine("PASS actual workspace spatial owner: independent scales, cap, stable clip revision, bottom anchor, planar data, previews, reset");
 }
}
'''

class WorkspaceSpatialStateTests(unittest.TestCase):
    def test_independent_domains_and_presented_boundary(self):
        production=(Path(__file__).resolve().parents[1]/'clients/unity/Assets/RerunXRUnityClient/Runtime/WorkspaceSpatialPresentation.cs').read_text()
        # Place all using directives before the dependency shim's namespaces.
        manipulator=(Path(__file__).resolve().parents[1]/'clients/unity/Assets/RerunXRUnityClient/Runtime/WorkspaceManipulator.cs').read_text()
        getter=next(line.strip() for line in manipulator.splitlines() if line.strip().startswith('public float ContentScale=>'))
        accessor='class ScaleAccessor { RerunXR.Presentation.MotionSystem motion;public ScaleAccessor(RerunXR.Presentation.MotionSystem m){motion=m;}'+getter+'}'
        from test_connection_dialog_completion import method
        release_method=method(Path(__file__).resolve().parents[1]/'clients/unity/Assets/RerunXRUnityClient/Runtime/WorkspaceManipulator.cs','public void Release(')
        release_accessor='''class ReleaseAccessor {
 RerunXR.Presentation.MotionSystem motion;bool one=true,two=true,activeLeft=true,activeRight=true;
 class Map{public float ScaleGatePreview;}class Panel{public void EndGrab(){}}
 Map mapBase;Panel grabbedPanel;RerunXR.Presentation.WorkspaceGrabRegion capturedRegion;
 public event Action Released;public ReleaseAccessor(RerunXR.Presentation.MotionSystem m){motion=m;}
 void EndPointerWorkspaceGrab(){} /*RELEASE*/
}'''.replace('/*RELEASE*/',release_method)
        execute('using System;\nusing UnityEngine;\n'+SHIM+production.replace('using UnityEngine;','')+accessor+release_accessor+CHECKS)
