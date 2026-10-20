using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    public sealed class OneEuroVector3
    {
        readonly OneEuroVectorFilter filter=new OneEuroVectorFilter();
        public void Reset()=>filter.Reset();
        public Vector3 Filter(Vector3 value,double now,float minCutoff,float beta,float derivativeCutoff)
        {
            var result=filter.Filter(value.x,value.y,value.z,now,minCutoff,beta,derivativeCutoff);
            return new Vector3((float)result.X,(float)result.Y,(float)result.Z);
        }
    }
}
