using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    /// <summary>Critically damped shortest-arc quaternion motion with world angular velocity.</summary>
    public sealed class QuaternionSpring
    {
        public Quaternion Value=Quaternion.identity;
        public Vector3 Velocity;
        readonly Spring x=new Spring(),y=new Spring(),z=new Spring();
        public bool AtRest {get;private set;}=true;
        public void Reset(Quaternion value){Value=value.normalized;Velocity=Vector3.zero;AtRest=true;}
        public void Step(Quaternion target,double seconds,double response)
        {
            if(seconds<=0)return;
            target=target.normalized;
            var error=Quaternion.Inverse(target)*Value;
            if(error.w<0)error=new Quaternion(-error.x,-error.y,-error.z,-error.w);
            var xyz=new Vector3(error.x,error.y,error.z);var magnitude=xyz.magnitude;
            var offset=magnitude>.000001f?xyz*(2*Mathf.Atan2(magnitude,error.w)/magnitude):xyz*2;
            var velocity=Quaternion.Inverse(target)*Velocity;
            x.Value=offset.x;y.Value=offset.y;z.Value=offset.z;x.Velocity=velocity.x;y.Velocity=velocity.y;z.Velocity=velocity.z;
            x.Step(seconds,response);y.Step(seconds,response);z.Step(seconds,response);
            var vector=new Vector3((float)x.Value,(float)y.Value,(float)z.Value);var angle=vector.magnitude;
            var delta=angle>.000001f?Quaternion.AngleAxis(angle*Mathf.Rad2Deg,vector/angle):new Quaternion(vector.x*.5f,vector.y*.5f,vector.z*.5f,1).normalized;
            Value=(target*delta).normalized;Velocity=target*new Vector3((float)x.Velocity,(float)y.Velocity,(float)z.Velocity);
            AtRest=angle<.001f && Velocity.sqrMagnitude<.000001f;
        }
    }
}
