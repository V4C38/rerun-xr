"""Execute production hand gesture admission and presented transform owners together."""
from pathlib import Path
import unittest
from csharp_harness import execute
from test_connection_dialog_completion import method, RUNTIME
from test_workspace_spatial_state import SHIM

ACTOR = r'''
namespace UnityEngine {public static class Time {public static float unscaledDeltaTime=.016f;public static double realtimeSinceStartupAsDouble;} }
namespace RerunXR.Presentation {
static class UiSound {public static int Scales;public static void PlayScale(){Scales++;}}
class FakeSession {public long SourceGeneration;}
class FakeOnboarding {public bool AllowsWorkspace=true,Running;}
class FakeNarrator {public void UserInteraction(){}}
class FakePresenter {public FakeOnboarding Onboarding;public bool Ready=true;public FakeSession Session;public long SourcePresentationRequest;public FakeNarrator AssistantNarrator;}
class FakeMap {public float ScaleGatePreview;public void SetInteraction(bool a,bool b){}}
class GrabActor {
 public bool EyeGestureCaptured=>one&&handCaptureUsesEye;
 public void EyeHands(Vector3 l,bool a,Vector3 r,bool b,Vector3 point){ObserveGripRelease(true,a,true,b);ApplyAcceptedHands(l,a,r,b,false,point,true);}
 public MotionSystem motion;FakePresenter presenter;FakeMap mapBase=new();public bool Hovered;
 bool handCaptureUsesEye,handContentFull3D,handLaser;
 Vector3 laserGestureOrigin,laserGestureAccepted,laserRawBase,laserRawCurrent;double laserGestureTime;
 bool one,two,activeLeft,activeRight,primaryLeft,rejectedHeldLeft,rejectedHeldRight;
 bool previousHeldLeft,previousHeldRight,freshLeft,freshRight,scaleSoundPlayed,scaleUnlocked,detentReady;
 Vector3 anchor,rootStart,pairStart,grabRelative,grabWorld,lastGrabWorld,platformGrabRelative,contentOffsetStart;
 float contentYawStart,platformYawStart,radiusStart,grabRadiusStart,crossedGate,lastPairAngle,rotationVelocity,filteredRotation,scaleStart;
 object capturedSession;long capturedGeneration,capturedRequest;
 WorkspaceGrabRegion leftRegion,rightRegion,capturedRegion;
 WorkspaceSpatialPresentation Spatial=>motion.SpatialPresentation;
 bool CaptureCurrent=>true;
 WorkspaceGrabRegion RegionAt(Vector3 point,bool? selected)=>selected==true?WorkspaceGrabRegion.Edge:WorkspaceGrabRegion.Center;
 public event Action Released,GrabStarted,ScaleStarted;
 public GrabActor(WorkspaceSpatialPresentation owner){motion=new MotionSystem{SpatialPresentation=owner};}
 public void Release(){handCaptureUsesEye=false;one=two=activeLeft=activeRight=motion.manipulating=false;scaleSoundPlayed=false;Released?.Invoke();}
 void InvalidateSourceCapture()=>Release();
 static bool Finite(float v)=>!float.IsNaN(v)&&!float.IsInfinity(v);
 static bool Finite(Vector3 v)=>Finite(v.x)&&Finite(v.y)&&Finite(v.z);
 public static Vector3 LaserDisplacement(Vector3 value)=>value;
 /*METHODS*/
}
}
'''
CHECKS = r'''
class Program {
 static void Need(bool ok,string why){if(!ok)throw new Exception(why);}
 static void Horizontal(Vector3 actual,Vector3 wanted,string why)=>Need(Vector3.ProjectOnPlane(actual-wanted,Vector3.up).sqrMagnitude<1e-8f,why+" actual="+actual.x+","+actual.z+" wanted="+wanted.x+","+wanted.z);
 static void Frame(WorkspaceSpatialPresentation owner,float scale,float platformYaw,bool immediate,out Vector3 origin,out Quaternion rotation,out float size)=>owner.Evaluate(owner.PlatformCenter,Quaternion.Euler(0,platformYaw,0),scale,.016f,immediate,true,0,out origin,out rotation,out size);
 static void Main(){
  var c=new Vector3(1,1,2);var pivot=new Vector3(.2f,-.4f,.1f);var p=c+new Vector3(.12f,0,.08f);
  var owner=new WorkspaceSpatialPresentation();owner.Initialize(c,25,.3f,pivot,4);owner.SetSubjectAnchor(new Vector3(.1f,.3f,.2f),true);
  Frame(owner,4,25,true,out var origin,out var rotation,out var size);
  Need(owner.TryCaptureContentGrab(p,out var materialRelative,out var reference),"actual material anchor not captured");
  var material=pivot+materialRelative*(1/reference);var actor=new GrabActor(owner);
  var l=p;var r=p+Vector3.right*.3f;var midpoint=(l+r)*.5f;
  actor.ApplyTrackedHands(l,true,r,false,false,p);
  actor.ApplyTrackedHands(l,true,r,true,false);
  var q=Quaternion.Euler(0,90,0);r=l+q*(Vector3.right*.3f);
  actor.ApplyTrackedHands(l,true,r,true,false);
  Need(!owner.SubjectPinned&&MathF.Abs(owner.ContentYaw)>20,"actual data rotation retained centered PIN pivot");
  for(int i=0;i<12;i++){Frame(owner,4,25,false,out origin,out rotation,out size);Horizontal(origin+rotation*(material*size),p,"presented off-center rotation lost initial grabbed point after second hand joined");}
  r=l+q*(Vector3.right*.65f);
  actor.ApplyTrackedHands(l,true,r,true,false);Need(MathF.Abs(owner.ContentScale-8)<1e-4f,"4x gesture did not grow relatively to8x");
  for(int i=1;i<=10;i++){Frame(owner,4+i*.4f,25,false,out origin,out rotation,out size);Horizontal(origin+rotation*(material*size),p,"combined presented yaw+scale moved actual grabbed point");Need(MathF.Abs((origin+rotation*(pivot*size)).y-c.y)<1e-5f,"grab pivot discarded vertical base anchoring");}
  actor.ApplyTrackedHands(l,false,r,true,false);Frame(owner,8,25,true,out origin,out rotation,out size);
  Horizontal(origin+rotation*(material*size),p,"remaining hand rebase replaced material anchor with hand position");actor.Release();
  // Consecutive independent gestures have the same gain at the current size.
  foreach(float expected in new[]{16f,32f,64f}){
   Frame(owner,owner.ContentScale,25,true,out origin,out rotation,out size);
   actor.ApplyTrackedHands(p,false,p+Vector3.right*.3f,false,false);
   actor.ApplyTrackedHands(p,true,p+Vector3.right*.3f,true,false,p);
   actor.ApplyTrackedHands(p,true,p+Vector3.right*.65f,true,false);
   Need(MathF.Abs(owner.ContentScale-expected)<expected*.00001f,"successive gesture did not double its starting scale: "+expected);actor.Release();
  }
  foreach(float start in new[]{1f,4f,32f}){
   var equalGain=new WorkspaceSpatialPresentation();equalGain.Initialize(Vector3.zero,0,.3f,Vector3.zero,start);var gainActor=new GrabActor(equalGain);
   gainActor.ApplyTrackedHands(Vector3.left*.15f,true,Vector3.right*.15f,true,false,Vector3.zero);gainActor.ApplyTrackedHands(Vector3.left*.15f,true,Vector3.right*.5f,true,false);
   Need(MathF.Abs(equalGain.ContentScale/start-2)<.00001f,"same hand spread has size-dependent relative gain");
  }
  // Presented8x with an outstanding16x target starts from8x, not the old target/base.
  var pending=new WorkspaceSpatialPresentation();pending.Initialize(Vector3.zero,0,.3f,Vector3.zero,16);Frame(pending,8,0,true,out origin,out rotation,out size);
  var pendingActor=new GrabActor(pending);pendingActor.ApplyTrackedHands(Vector3.left*.15f,true,Vector3.right*.15f,true,false,Vector3.zero);pendingActor.ApplyTrackedHands(Vector3.left*.15f,true,Vector3.right*.5f,true,false);
  Need(MathF.Abs(pending.ContentScale-16)<.0001f,"gesture acquired requested size rather than currently presented size");
  // Circle radius and yaw compensate the exact grabbed rim point, including the
  // fixed-width handle's radial offset, while data scale/PIN stay independent.
  var circle=new WorkspaceSpatialPresentation();circle.Initialize(c,0,.3f,pivot,4);circle.SetSubjectAnchor(new Vector3(.1f,.2f,.3f),true);Frame(circle,4,0,true,out origin,out rotation,out size);
  var circleActor=new GrabActor(circle);var rim=p=c+Vector3.forward*.34f;l=rim;r=rim+Vector3.right*.3f;midpoint=(l+r)*.5f;
  circleActor.ApplyTrackedHands(l,true,r,false,true,rim);circleActor.ApplyTrackedHands(l,true,r,true,true);
  circleActor.ApplyTrackedHands(l,true,l+q*(Vector3.right*.65f),true,true);
  Need(MathF.Abs(circle.RadiusMultiplier-2)<.0001f&&circle.ContentScale==4&&circle.SubjectPinned,"circle gesture changed content or failed relative radius growth");
  for(int i=1;i<=12;i++){
   float shownYaw=circle.PlatformYaw*i/12;
   Frame(circle,4,shownYaw,false,out origin,out rotation,out size);
   var shownRim=circle.PresentedClip.Center+Quaternion.Euler(0,shownYaw,0)*(Vector3.forward*(circle.PresentedClip.Radius+.04f));
   Horizontal(shownRim,rim,"presented circle radius/yaw orbited around center instead of actual rim grab");
  }
  // Tiny positive scales still support relative scaling without local-coordinate overflow.
  var tiny=new WorkspaceSpatialPresentation();tiny.Initialize(Vector3.zero,0,.3f,Vector3.zero,float.Epsilon);var tinyActor=new GrabActor(tiny);
  tinyActor.ApplyTrackedHands(new Vector3(.1f,0,0),true,new Vector3(.4f,0,0),true,false,new Vector3(.1f,0,0));
  tinyActor.ApplyTrackedHands(new Vector3(.1f,0,0),true,new Vector3(.75f,0,0),true,false);
  Need(tiny.ContentScale==float.Epsilon*2&&!float.IsNaN(tiny.ContentOffset.x),"smallest-positive relative scale lost finite grab state");
  var eyeOwner=new WorkspaceSpatialPresentation();eyeOwner.Initialize(c,0,.3f,pivot,4);Frame(eyeOwner,4,0,true,out origin,out rotation,out size);
  var eyeActor=new GrabActor(eyeOwner);eyeActor.EyeHands(p,true,p+Vector3.right*.3f,false,p);Need(eyeActor.EyeGestureCaptured,"eye admission lost provenance");
  eyeActor.ApplyTrackedHands(p,true,p+Vector3.right*.3f,true,false);Need(eyeActor.EyeGestureCaptured,"joining second hand lost eye provenance");
  eyeActor.ApplyTrackedHands(p,false,p+Vector3.right*.3f,false);Need(!eyeActor.EyeGestureCaptured,"released eye gesture retained provenance");
  Console.WriteLine("PASS actual hand+spatial owners: off-center yaw/scale, PIN admission, join/leave anchor, presented interpolation, consecutive4→8→16→32→64, shown-scale acquisition, circle rim pivot, tiny positive scale");
 }
}
'''

class WorkspaceGrabPivotTests(unittest.TestCase):
    def test_actual_gesture_and_presented_anchor(self):
        path=RUNTIME/'WorkspaceManipulator.cs'
        signatures=['void ObserveGripRelease(','public void ApplyTrackedHands(','void ApplyAcceptedHands(','void RaiseScaleStarted(','public static float ScaleCurve(']
        methods='\n'.join(method(path,signature) for signature in signatures)
        methods+='\npublic static bool TryAnchoredContentOffset(Vector3 p,Vector3 r,float y,float a,float b,out Vector3 o,bool full3D=false)=>WorkspaceSpatialPresentation.TryGrabContentOffset(p,r,y,a,b,out o,full3D);'
        spatial=(RUNTIME/'WorkspaceSpatialPresentation.cs').read_text().replace('using UnityEngine;','')
        execute('using System;\nusing UnityEngine;\nusing RerunXR.Presentation;\n'+SHIM+spatial+ACTOR.replace('/*METHODS*/',methods)+CHECKS)
