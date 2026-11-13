using System.Collections.Generic;
using UnityEngine;

namespace RerunXR.Presentation
{
    /// <summary>World-space narrator travel. The view seeds the first pose; head movement never transports it.</summary>
    public sealed class NarratorPlacement
    {
        public const float ProjectionDepth=1.25f;
        public const float CalmMaximumSpeed=.16f,CalmMaximumAcceleration=.35f;
        const float CalmDeadband=.12f,CalmRetargetDwell=1.4f;
        Vector3 position,velocity,goal,anchor,pendingGoal,heldPosition;
        Vector3 initialRight,initialUp;
        bool initialized,hadSubject,wasFrozen;
        float pendingAge;
        public bool LastPlacementClear{get;private set;}
        public bool AtResolvedTarget{get;private set;}
        public float SafetyScale=>1;
        public bool Relocated=>false;
        public Vector3 WorldVelocity=>velocity;
        public void Reset(){initialized=hadSubject=wasFrozen=false;velocity=Vector3.zero;pendingAge=0;}
        public Vector3 Resolve(Camera camera,Vector3? subject,IReadOnlyList<RectTransform> protectedUi,float footprintRadius,bool frozen,float dt,Bounds? inspectedSubject=null,bool preferExactSubject=false,bool immediateRetarget=false)
        {
            if(!initialized){
                initialRight=camera.transform.right;initialUp=camera.transform.up;
                position=camera.transform.TransformPoint(new Vector3(-.42f,-.13f,ProjectionDepth));
                goal=heldPosition=position;initialized=true;
            }
            dt=Mathf.Clamp(dt,0,.08f);
            if(frozen&&!wasFrozen){heldPosition=position;}wasFrozen=frozen;
            if(frozen){goal=heldPosition;pendingAge=0;}
            else if(subject.HasValue){
                var desired=preferExactSubject?subject.Value:subject.Value+initialRight*.12f+initialUp*.10f;
                if(preferExactSubject||immediateRetarget||!hadSubject){goal=desired;anchor=subject.Value;pendingAge=0;}
                else if(Vector3.Distance(subject.Value,anchor)<=CalmDeadband||Vector3.Distance(desired,goal)<=CalmDeadband)pendingAge=0;
                else{
                    if(pendingAge==0||Vector3.Distance(desired,pendingGoal)>.18f)pendingAge=dt;else pendingAge+=dt;
                    pendingGoal=desired;
                    if(pendingAge>=CalmRetargetDwell){goal=desired;anchor=subject.Value;pendingAge=0;}
                }
            }
            else if(hadSubject){goal=position;pendingAge=0;}
            hadSubject=subject.HasValue;
            float maximumSpeed=preferExactSubject?.65f:CalmMaximumSpeed;
            float maximumAcceleration=preferExactSubject?2.5f:CalmMaximumAcceleration;
            float attraction=preferExactSubject?64:16,damping=preferExactSubject?16:8;
            for(float remaining=dt;remaining>0;){
                float step=Mathf.Min(.01f,remaining);remaining-=step;
                var acceleration=Vector3.ClampMagnitude((goal-position)*attraction-velocity*damping,maximumAcceleration);
                float speed=velocity.magnitude;
                if(!preferExactSubject&&speed>maximumSpeed)acceleration=-velocity.normalized*maximumAcceleration;
                velocity=Vector3.ClampMagnitude(velocity+acceleration*step,Mathf.Max(maximumSpeed,speed));position+=velocity*step;
            }
            // UI/background overlap remains permitted. Visibility never causes a head-following flight.
            LastPlacementClear=!float.IsNaN(position.sqrMagnitude)&&!float.IsInfinity(position.sqrMagnitude);
            AtResolvedTarget=Vector3.Distance(position,goal)<.085f;return position;
        }
    }
}
