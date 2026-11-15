using UnityEngine;
using RerunXR.Client;

namespace RerunXR.Presentation
{
    /// <summary>One world pose owner: travel is relative to a live presented anchor; manual placement overrides it.</summary>
    public sealed class NarratorPlacement
    {
        public const float ProjectionDepth=1.25f;
        public const float CalmMaximumSpeed=.16f,CalmMaximumAcceleration=.35f;
        public const float MaximumAttachmentDelta=.35f;
        Vector3 position,velocity,anchor,initialRight,initialUp,manualTarget;
        readonly Spring manualX=new Spring(),manualY=new Spring(),manualZ=new Spring();
        bool initialized,hadSubject,manual;
        long identity=-1;
        public bool LastPlacementClear=>float.IsFinite(position.sqrMagnitude);
        public bool AtResolvedTarget=>manual||!hadSubject||Vector3.Distance(position,anchor)<.085f;
        public float SafetyScale=>1;
        public bool Relocated=>false;
        public Vector3 TravelVelocity=>velocity;
        public void Reset(){initialized=hadSubject=manual=false;velocity=Vector3.zero;identity=-1;}
        public bool ManuallyPlaced=>manual;
        public void BeginManualPlacement(){manual=true;manualTarget=position;velocity=Vector3.zero;manualX.Value=manualX.Target=position.x;manualY.Value=manualY.Target=position.y;manualZ.Value=manualZ.Target=position.z;manualX.Velocity=manualY.Velocity=manualZ.Velocity=0;}
        public void MoveManualPlacement(Vector3 world){if(manual&&float.IsFinite(world.sqrMagnitude))manualTarget=world;}
        public void EndManualPlacement(){}
        Vector3 Desired(Vector3 subject,bool exact)=>exact?subject:subject+initialRight*.12f+initialUp*.10f;
        public Vector3 Recompose(Vector3? subject,bool exact,long targetIdentity)
        {
            if(!initialized)return position;
            if(identity!=targetIdentity){identity=targetIdentity;hadSubject=false;}
            if(manual)return position;
            if(subject.HasValue&&!float.IsFinite(subject.Value.sqrMagnitude))subject=null;
            if(subject.HasValue){var next=Desired(subject.Value,exact);var delta=next-anchor;
                // A changed/revealing target may jump. Rebase that transition instead of
                // transporting the sphere by an unbounded transform delta before smoothing.
                if(hadSubject&&delta.sqrMagnitude<=MaximumAttachmentDelta*MaximumAttachmentDelta)position+=delta;
                else if(hadSubject)velocity=Vector3.zero;
                anchor=next;}
            else if(hadSubject)velocity=Vector3.zero;
            hadSubject=subject.HasValue;return position;
        }
        public Vector3 Resolve(Camera camera,Vector3? subject,float dt,bool exact=false,long targetIdentity=0)
        {
            if(!initialized){initialRight=camera.transform.right;initialUp=Vector3.up;position=camera.transform.TransformPoint(new Vector3(-.42f,-.13f,ProjectionDepth));initialized=true;}
            Recompose(subject,exact,targetIdentity);
            if(manual){manualX.Target=manualTarget.x;manualY.Target=manualTarget.y;manualZ.Target=manualTarget.z;manualX.Step(dt,.12);manualY.Step(dt,.12);manualZ.Step(dt,.12);position=new Vector3((float)manualX.Value,(float)manualY.Value,(float)manualZ.Value);velocity=new Vector3((float)manualX.Velocity,(float)manualY.Velocity,(float)manualZ.Velocity);return position;}
            if(!hadSubject)return position;
            float maximumSpeed=exact?.65f:CalmMaximumSpeed,maximumAcceleration=exact?2.5f:CalmMaximumAcceleration;
            for(float remaining=Mathf.Clamp(dt,0,.08f);remaining>0;){float step=Mathf.Min(.01f,remaining);remaining-=step;
                var acceleration=Vector3.ClampMagnitude((anchor-position)*(exact?64:16)-velocity*(exact?16:8),maximumAcceleration);
                velocity=Vector3.ClampMagnitude(velocity+acceleration*step,maximumSpeed);position+=velocity*step;
            }
            return position;
        }
    }
}
