"""Run the actual spatial owner without Unity; only Unity's math ABI is shimmed."""
from pathlib import Path
import unittest
from csharp_harness import execute

SHIM = r'''
namespace UnityEngine {
 public struct Vector3 {
  public float x,y,z; public Vector3(float a,float b,float c){x=a;y=b;z=c;}
  public static Vector3 zero=>new(0,0,0);public static Vector3 up=>new(0,1,0);public static Vector3 forward=>new(0,0,1);public static Vector3 right=>new(1,0,0);public static Vector3 left=>new(-1,0,0);
  public float sqrMagnitude=>x*x+y*y+z*z;
  public float magnitude=>MathF.Sqrt(sqrMagnitude);
  public static float Distance(Vector3 a,Vector3 b)=>(a-b).magnitude;public static Vector3 MoveTowards(Vector3 a,Vector3 b,float d){var v=b-a;return v.magnitude<=d?b:a+v.normalized*d;}
  public static float SignedAngle(Vector3 a,Vector3 b,Vector3 axis){var cross=new Vector3(a.y*b.z-a.z*b.y,a.z*b.x-a.x*b.z,a.x*b.y-a.y*b.x);return MathF.Atan2(Dot(cross,axis),Dot(a,b))*180/MathF.PI;}
  public Vector3 normalized {get{var n=MathF.Sqrt(sqrMagnitude);return n>1e-10f?new(x/n,y/n,z/n):zero;}}
  public static float Dot(Vector3 a,Vector3 b)=>a.x*b.x+a.y*b.y+a.z*b.z;
  public static Vector3 operator+(Vector3 a,Vector3 b)=>new(a.x+b.x,a.y+b.y,a.z+b.z);
  public static Vector3 operator-(Vector3 a)=>new(-a.x,-a.y,-a.z);
  public static Vector3 Lerp(Vector3 a,Vector3 b,float t)=>a+(b-a)*Math.Clamp(t,0,1);
  public static Vector3 operator-(Vector3 a,Vector3 b)=>new(a.x-b.x,a.y-b.y,a.z-b.z);
  public static Vector3 operator*(Vector3 a,float b)=>new(a.x*b,a.y*b,a.z*b);
  public static bool operator==(Vector3 a,Vector3 b)=>(a-b).sqrMagnitude<1e-10f;
  public static bool operator!=(Vector3 a,Vector3 b)=>!(a==b);
  public override bool Equals(object o)=>o is Vector3 b&&this==b;public override int GetHashCode()=>System.HashCode.Combine(x,y,z);
  public static Vector3 ProjectOnPlane(Vector3 v,Vector3 n)=>v-n*((v.x*n.x+v.y*n.y+v.z*n.z)/n.sqrMagnitude);
 }
 public struct Matrix4x4 {
  System.Numerics.Matrix4x4 m;Matrix4x4(System.Numerics.Matrix4x4 value){m=value;}
  public static Matrix4x4 identity=>new(System.Numerics.Matrix4x4.Identity);
  public static Matrix4x4 RFU=>new(new System.Numerics.Matrix4x4(1,0,0,0,0,0,1,0,0,1,0,0,17,23,-8,1));
  public Matrix4x4 inverse {get{System.Numerics.Matrix4x4.Invert(m,out var value);return new(value);}}
  public Matrix4x4 transpose=>new(System.Numerics.Matrix4x4.Transpose(m));
  public Vector3 MultiplyVector(Vector3 value){var v=System.Numerics.Vector3.TransformNormal(new(value.x,value.y,value.z),m);return new(v.X,v.Y,v.Z);}
  public Vector3 MultiplyPoint3x4(Vector3 value){var v=System.Numerics.Vector3.Transform(new(value.x,value.y,value.z),m);return new(v.X,v.Y,v.Z);}
 }
 public struct Quaternion {
  System.Numerics.Quaternion q; Quaternion(System.Numerics.Quaternion v){q=v;}
  public static Quaternion Inverse(Quaternion a)=>new(System.Numerics.Quaternion.Inverse(a.q));
  public static Quaternion identity=>new(System.Numerics.Quaternion.Identity);
  public static Quaternion Euler(float x,float y,float z)=>new(System.Numerics.Quaternion.CreateFromYawPitchRoll(y*MathF.PI/180,x*MathF.PI/180,z*MathF.PI/180));
  public static Quaternion operator*(Quaternion a,Quaternion b)=>new(a.q*b.q);
  public static Vector3 operator*(Quaternion a,Vector3 v){var p=System.Numerics.Vector3.Transform(new(v.x,v.y,v.z),a.q);return new(p.X,p.Y,p.Z);}
 }
 public static class Mathf {
  public static float Max(float a,float b)=>MathF.Max(a,b);public static float Abs(float a)=>MathF.Abs(a);public static float Exp(float a)=>MathF.Exp(a);
  public static float Clamp(float v,float a,float b)=>Math.Clamp(v,a,b);public static float Lerp(float a,float b,float t)=>a+(b-a)*Clamp(t,0,1);
  public static float LerpAngle(float a,float b,float t)=>a+((b-a+540)%360-180)*Clamp(t,0,1);
  public static float Sign(float a)=>MathF.Sign(a);public static float Clamp01(float a)=>Clamp(a,0,1);
  public static float SmoothStep(float a,float b,float t){t=Clamp01(t);return a+(b-a)*t*t*(3-2*t);}
  public static float DeltaAngle(float a,float b){float d=(b-a)%360;if(d>180)d-=360;if(d< -180)d+=360;return d;}
  public static float MoveTowards(float v,float goal,float step)=>Abs(goal-v)<=step?goal:v+MathF.Sign(goal-v)*step;
 }
}
namespace RerunXR.Presentation { public sealed class RecordingSourceFloorPlane {public float NormalX,NormalY,NormalZ,Height;} public class MotionSystem {public UnityEngine.Vector3 targetPosition;public float targetYaw,targetScale;public bool manipulating,ContentReady=true,requested=true,MenuSuspended;public WorkspaceSpatialPresentation SpatialPresentation;public void AcquirePresentedWorkspacePose(){} } }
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
  s.SetContentScale(.0000000001f);Need(s.ContentScale==.0000000001f,"positive small scale clamped");
  s.SetContentScale(1000000);Need(s.ContentScale==1000000,"positive large scale clamped");
  s.SetContentScale(float.NaN);s.SetContentScale(float.PositiveInfinity);s.SetContentScale(0);s.SetContentScale(-2);
  Need(s.ContentScale==1000000,"invalid scale corrupted current value");
  s.SetSubjectAnchor(new Vector3(4,0,0),false);s.SetContentScale(float.MaxValue);Need(s.ContentScale==1000000,"overflowing transform accepted");
  s.Initialize(c,0,.3f,pivot,1);s.SetSubjectAnchor(new UnityEngine.Vector3(.4f,.1f,.2f),true);
  s.SetContentScale(8);s.Evaluate(c,Quaternion.identity,2,.016f,false,true,0,out pos,out yaw,out size);
  var subject=pos+yaw*(new UnityEngine.Vector3(.4f,.1f,.2f)*size);
  Near(Vector3.ProjectOnPlane(subject-c,Vector3.up),Vector3.zero,"subject pin drifted during scale smoothing");
  s.SetSubjectPin(false);s.SetContentPose(new Vector3(1,0,0),90);
  s.Evaluate(c,Quaternion.identity,2,.016f,false,true,0,out pos,out yaw,out size);
  var smoothed=pos+yaw*(pivot*size)-c;
  Need(smoothed.x<1&&smoothed.x>-.4f,"data offset did not smooth");
  var tilted=new RerunXR.Presentation.WorkspaceCircleClipSnapshot(c,Quaternion.Euler(60,0,0)*Vector3.up,.3f,true,1);
  Need(tilted.ContainsWorldPoint(c+new Vector3(.2f,100,0))&&!tilted.ContainsWorldPoint(c+new Vector3(.4f,0,0)),"tilted platform changed world-up cylinder");
  var extreme=new RerunXR.Presentation.WorkspaceSpatialPresentation();
  extreme.Initialize(Vector3.zero,0,.3f,new Vector3(.9f,0,.9f),1);
  extreme.SetContentScale(float.MaxValue*.8f);var acceptedExtreme=extreme.ContentScale;
  extreme.SetContentPose(Vector3.zero,45);
  Need(extreme.ContentYaw==0,"rotated bottom overflow mutated yaw");
  extreme.SetContentPose(new Vector3(float.MaxValue,0,0),0);
  var acceptedOffset=extreme.ContentOffset;extreme.SetPlatformPose(new Vector3(float.MaxValue,0,0),0);
  Need(extreme.PlatformCenter==Vector3.zero&&extreme.ContentOffset==acceptedOffset,"combined world origin overflow mutated pose");
  extreme.Initialize(Vector3.zero,0,.3f,Vector3.zero,1);
  extreme.SetSubjectAnchor(new Vector3(.9f,0,.9f),true);extreme.SetContentPose(Vector3.zero,45);
  extreme.SetContentScale(float.MaxValue);
  Need(extreme.ContentScale==1&&extreme.SubjectPinned,"rotated pin overflow partially accepted scale");
  var pinnedOffset=extreme.ContentOffset;var pinnedYaw=extreme.ContentYaw;
  Need(!extreme.TrySetContentPoseAndPin(new Vector3(float.PositiveInfinity,0,0),90,false)&&extreme.SubjectPinned&&extreme.ContentOffset==pinnedOffset&&extreme.ContentYaw==pinnedYaw,"rejected atomic move released pin or changed pose");

  extreme.SetSubjectAnchor(new Vector3(float.MaxValue,0,float.MaxValue),true);
  Need(extreme.ContentScale==1&&extreme.SubjectPinned,"invalid pin update corrupted scale");
  extreme.Initialize(Vector3.zero,0,.3f,Vector3.zero,float.MaxValue);
  extreme.SetPreview(RerunXR.Presentation.WorkspaceGrabRegion.Center,.08f);
  extreme.Evaluate(Vector3.zero,Quaternion.identity,float.MaxValue,1,true,true,1,out pos,out yaw,out size);
  Need(!float.IsInfinity(size)&&size==float.MaxValue&&!float.IsNaN(pos.x),"preview overflow corrupted presentation");
  // The owner must reject the whole gesture, including PIN, if compensating the
  // grabbed point would overflow after an otherwise finite scale change.
  var tx=new RerunXR.Presentation.WorkspaceSpatialPresentation();tx.Initialize(Vector3.zero,0,.3f,new Vector3(-1,0,0),1);
  tx.SetSubjectAnchor(Vector3.zero,true);var oldTxOffset=tx.ContentOffset;
  Need(!tx.CanSetContentState(new Vector3(float.MaxValue,0,0),0,float.MaxValue*.5f,false),"pure admission accepted overflowing final origin");
  Need(!tx.TrySetContentState(new Vector3(float.MaxValue,0,0),0,float.MaxValue*.5f,false)&&tx.ContentScale==1&&tx.SubjectPinned&&tx.ContentOffset==oldTxOffset,"rejected scale+offset update changed requested state");
  Need(tx.CanSetContentState(new Vector3(.2f,0,.1f),25,2,false)&&tx.ContentScale==1&&tx.SubjectPinned,"pure content admission mutated state");
  Need(tx.TrySetContentState(new Vector3(.2f,0,.1f),25,2,false)&&tx.ContentScale==2&&!tx.SubjectPinned&&tx.ContentYaw==25,"accepted content transaction did not commit together");
  // No captured local coordinate is divided by the tiny initial data scale.
  Need(GestureMathProof.TryAnchoredContentOffset(new Vector3(.2f,0,.1f),new Vector3(.1f,0,.05f),0,float.Epsilon,float.Epsilon,out var tinyOffset),"tiny valid scale rejected anchored translation");
  Near(tinyOffset,new Vector3(.1f,0,.05f),"tiny scale changed anchored translation");
  Need(GestureMathProof.TryAnchoredContentOffset(new Vector3(.1f,0,.05f),new Vector3(.1f,0,.05f),0,float.Epsilon,float.Epsilon*2,out tinyOffset),"tiny valid scale rejected anchored scaling");
  Near(tinyOffset,new Vector3(-.1f,0,-.05f),"tiny scale lost captured point");
  Need(!GestureMathProof.TryAnchoredContentOffset(Vector3.zero,new Vector3(1,0,0),0,float.Epsilon,float.MaxValue,out _),"overflowing captured point compensation accepted");
  // Freeze the successfully presented subject snapshot, not the live requested anchor.
  var frozen=new RerunXR.Presentation.WorkspaceSpatialPresentation();frozen.Initialize(c,35,.3f,pivot,2);
  var oldSubject=new Vector3(.4f,.1f,.2f);frozen.SetSubjectAnchor(oldSubject,true);frozen.SetContentPose(Vector3.zero,25);
  frozen.Evaluate(c,rotation,2,.1f,true,true,0,out pos,out yaw,out size);var oldOrigin=pos;var oldSize=size;var oldRadius=frozen.PresentedClip.Radius;var oldRotation=yaw;
  frozen.FreezePresentation(true);frozen.SetSubjectAnchor(new Vector3(1.2f,.3f,.8f),true);frozen.SetContentScale(4);frozen.SetContentPose(Vector3.zero,90);frozen.SetRadiusMultiplier(2);
  frozen.Evaluate(c+Vector3.up,Quaternion.identity,4,1,true,true,1,out pos,out yaw,out size);
  Near(pos,oldOrigin,"advancing pinned source moved frozen recording");Need(size==oldSize&&frozen.PresentedClip.Radius==oldRadius&&frozen.PresentedClip.Center==c,"frozen size/radius/platform changed");
  var collapsedOrigin=frozen.ContentOriginForScale(.5f,yaw);var collapsedSubject=collapsedOrigin+yaw*(oldSubject*.5f);
  Near(Vector3.ProjectOnPlane(collapsedSubject-c,Vector3.up),Vector3.zero,"collapse used live subject anchor instead of frozen snapshot");
  frozen.SetSubjectPin(false);frozen.SetContentPose(new Vector3(1,0,0),90);
  Near(frozen.ContentOriginForScale(.5f,yaw),collapsedOrigin,"requested PIN toggle changed frozen presentation");
  frozen.FreezePresentation(false);frozen.Evaluate(c,rotation,4,1,true,true,0,out pos,out yaw,out size);
  Need(!frozen.SubjectPinned&&size==4&&(pos-oldOrigin).sqrMagnitude>.1f,"resume discarded requested content state");
  var early=new RerunXR.Presentation.WorkspaceSpatialPresentation();early.Initialize(c,0,.3f,Vector3.zero,1);early.FreezePresentation(true);
  early.Evaluate(c,Quaternion.identity,1,.1f,true,true,0,out pos,out yaw,out size);early.SetContentPose(new Vector3(1,0,0),0);
  early.Evaluate(c,Quaternion.identity,1,.1f,true,true,0,out pos,out yaw,out size);Near(pos,c,"freeze before first frame captured a default stale snapshot");
  // Source changes clear presentation fallback, and reset sizes obeys the same admission transaction.
  tx.Initialize(c,0,.3f,Vector3.zero,1);tx.Evaluate(c,Quaternion.identity,1,.1f,true,true,0,out pos,out yaw,out size);
  tx.Initialize(Vector3.zero,45,.3f,new Vector3(.9f,0,.9f),float.MaxValue*.8f);Need(!tx.Initialized,"invalid rotated source initialization accepted");
  tx.Evaluate(Vector3.zero,Quaternion.identity,float.NaN,.1f,true,false,0,out pos,out yaw,out size);Near(pos,Vector3.zero,"invalid new source reused previous recording fallback");
  tx.Initialize(Vector3.zero,0,.3f,new Vector3(-1,0,0),float.MaxValue*.8f);tx.SetContentScale(1);tx.SetContentPose(new Vector3(float.MaxValue*.5f,0,0),0);tx.SetRadiusMultiplier(2);tx.RestoreDefaultSizes();
  Need(tx.ContentScale==1&&tx.RadiusMultiplier==2,"failed size reset partially changed requested state");
  // RFU Go2 uses source Z as Unity Y. The authored floor, not below-floor
  // bounds outliers, must land on the circle after fit, magnification and PIN.
  var plane=new RerunXR.Presentation.RecordingSourceFloorPlane{NormalZ=1,Height=-.1f};
  var rfu=Matrix4x4.RFU;var recordingCenter=new Vector3(-2.975f,12.425f,.35f);
  Need(RerunXR.Presentation.FloorProof.TryCenteredSourceFloor(plane,rfu,recordingCenter,out var floor),"Go2 RFU floor did not map to horizontal Unity plane");
  Need(MathF.Abs(floor+.45f)<.00001f,"Go2 floor lost recorded view/centering transform");
  Need(!RerunXR.Presentation.FloorProof.TryCenteredSourceFloor(plane,Matrix4x4.identity,recordingCenter,out _),"nonhorizontal root floor silently admitted");
  var floorOwner=new RerunXR.Presentation.WorkspaceSpatialPresentation();var circle=new Vector3(1,1.2f,2);var rootPoint=new Vector3(-3,13,-.1f);
  var localFloor=rfu.MultiplyPoint3x4(rootPoint)-rfu.MultiplyPoint3x4(recordingCenter);
  foreach(float contentScale in new[]{.6f/30.1f*4,.6f/30.1f*8,.001f,1f,100f}){
   floorOwner.Initialize(circle,35,.33f,new Vector3(0,floor,0),contentScale,true);floorOwner.SetSubjectAnchor(new Vector3(.1f,.65f,.2f),true);
   floorOwner.Evaluate(circle,rotation,contentScale,.1f,true,true,0,out pos,out yaw,out size);
   var worldFloor=pos+yaw*(localFloor*size);
   Need(MathF.Abs(worldFloor.y-circle.y)<.0001f&&floorOwner.PresentedClip.Radius==.33f,"pinned/scaled Go2 floor lifted off unchanged circle");
   Need(floorOwner.PresentedClip.FloorEnabled&&floorOwner.PresentedClip.ContainsWorldPoint(circle+Vector3.up*.01f)&&!floorOwner.PresentedClip.ContainsWorldPoint(circle-Vector3.up*.01f),"source floor picking leaked below the presented platform after scaling");
  }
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
 RerunXR.Presentation.MotionSystem motion;bool handCaptureUsesEye,handContentFull3D,handLaser;bool one=true,two=true,activeLeft=true,activeRight=true,scaleSoundPlayed;
 class Map{public float ScaleGatePreview;}class Panel{public void EndGrab(){}}
 Map mapBase;Panel grabbedPanel;RerunXR.Presentation.WorkspaceGrabRegion capturedRegion;
 public event Action Released;public ReleaseAccessor(RerunXR.Presentation.MotionSystem m){motion=m;}
 void EndPointerWorkspaceGrab(){} /*RELEASE*/
}'''.replace('/*RELEASE*/',release_method)
        floor_method=method(Path(__file__).resolve().parents[1]/'clients/unity/Assets/RerunXRUnityClient/Runtime/SpatialViewPresentation.cs','public static bool TryCenteredSourceFloor(')
        floor_accessor='namespace RerunXR.Presentation {class FloorProof {'+floor_method+'}}'
        geometry=manipulator[manipulator.index('        public static bool TryAnchoredContentOffset('):manipulator.index('        void RaiseScaleStarted(')]
        math_accessor='class GestureMathProof {static bool Finite(float v)=>!float.IsNaN(v)&&!float.IsInfinity(v);static bool Finite(Vector3 v)=>Finite(v.x)&&Finite(v.y)&&Finite(v.z);'+geometry+'}'
        execute('using System;\nusing UnityEngine;\nusing RerunXR.Presentation;\n'+SHIM+production.replace('using UnityEngine;','')+accessor+release_accessor+math_accessor+floor_accessor+CHECKS)
