using UnityEngine;

namespace RerunXR.Presentation
{
    /// <summary>One bounded world-space integrator. Presentation callbacks only update its destination.</summary>
    public sealed class NarratorPlacement
    {
        public const float ProjectionDepth=1.25f;
        public const float CalmMaximumSpeed=.22f,CalmMaximumAcceleration=.45f;
        public const float MaximumAttachmentDelta=.35f;
        Vector3 position,velocity,anchor,initialRight,initialUp,manualTarget,initialPosition;
        bool initialized,hadSubject,manual;
        long identity=-1;
        public bool LastPlacementClear=>float.IsFinite(position.sqrMagnitude);
        public bool AtResolvedTarget=>Vector3.Distance(position,DesiredTarget)<.085f;
        public float SafetyScale=>1;
        public bool Relocated=>false;
        public Vector3 TravelVelocity=>velocity;
        public Vector3 CurrentPosition=>position;
        public Vector3 InitialPosition=>initialPosition;
        public Vector3 DesiredTarget=>manual?manualTarget:anchor;
        public void Reset(){initialized=hadSubject=manual=false;velocity=Vector3.zero;identity=-1;}
        public bool ManuallyPlaced=>manual;
        public void BeginManualPlacement(){manual=true;manualTarget=position;}
        public void MoveManualPlacement(Vector3 world){if(manual&&float.IsFinite(world.sqrMagnitude))manualTarget=world;}
        public void EndManualPlacement(){}
        public void UseAutomaticPlacement(){manual=false;}
        public void HoldWorldPosition(){manual=false;anchor=position;hadSubject=false;}
        Vector3 Desired(Vector3 subject,bool exact)=>exact?subject:subject+initialRight*.12f+initialUp*.10f;
        public Vector3 Recompose(Vector3? subject,bool exact,long targetIdentity)
        {
            if(!initialized)return position;
            identity=targetIdentity;
            if(manual)return position;
            if(subject.HasValue&&!float.IsFinite(subject.Value.sqrMagnitude))subject=null;
            if(subject.HasValue)anchor=Desired(subject.Value,exact);
            hadSubject=subject.HasValue;return position;
        }
        public Vector3 Resolve(Camera camera,Vector3? subject,float dt,bool exact=false,long targetIdentity=0,Vector3? safeTarget=null)
        {
            if(!initialized){initialRight=camera.transform.right;initialUp=Vector3.up;position=camera.transform.TransformPoint(new Vector3(-.42f,-.13f,ProjectionDepth));anchor=initialPosition=position;initialized=true;}
            Recompose(subject,exact,targetIdentity);
            var goal=safeTarget??DesiredTarget;if(!float.IsFinite(goal.sqrMagnitude))goal=position;
            for(float remaining=Mathf.Clamp(dt,0,.08f);remaining>0;){float step=Mathf.Min(.01f,remaining);remaining-=step;
                var acceleration=Vector3.ClampMagnitude((goal-position)*16-velocity*8,CalmMaximumAcceleration);
                velocity=Vector3.ClampMagnitude(velocity+acceleration*step,CalmMaximumSpeed);position+=velocity*step;
            }
            return position;
        }
    }
}
