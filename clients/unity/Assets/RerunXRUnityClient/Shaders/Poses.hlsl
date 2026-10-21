#ifndef RERUN_XR_POSES_INCLUDED
#define RERUN_XR_POSES_INCLUDED
ByteAddressBuffer _Poses;
uint _PoseCount,_PoseAffine,_PoseValuesOffset;
float4x4 RerunPose(uint index)
{
    if (_PoseCount==0) return float4x4(1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1);
    index=min(index,_PoseCount-1);
    uint b=_PoseValuesOffset+index*(_PoseAffine!=0?48:40);
    if(_PoseAffine!=0){
        float3 x=asfloat(_Poses.Load3(b)),y=asfloat(_Poses.Load3(b+12)),z=asfloat(_Poses.Load3(b+24)),p=asfloat(_Poses.Load3(b+36));
        return float4x4(x.x,y.x,z.x,p.x, x.y,y.y,z.y,p.y, x.z,y.z,z.z,p.z, 0,0,0,1);
    }
    float3 p=asfloat(_Poses.Load3(b));float4 q=asfloat(_Poses.Load4(b+12));float3 s=asfloat(_Poses.Load3(b+28));
    q*=rsqrt(dot(q,q));float x=q.x,y=q.y,z=q.z,w=q.w;
    return float4x4((1-2*(y*y+z*z))*s.x,2*(x*y-z*w)*s.y,2*(x*z+y*w)*s.z,p.x,
                   2*(x*y+z*w)*s.x,(1-2*(x*x+z*z))*s.y,2*(y*z-x*w)*s.z,p.y,
                   2*(x*z-y*w)*s.x,2*(y*z+x*w)*s.y,(1-2*(x*x+y*y))*s.z,p.z,0,0,0,1);
}
float RerunRadiusScale(float4x4 m)
{
    float3 x=float3(m._m00,m._m10,m._m20),y=float3(m._m01,m._m11,m._m21),z=float3(m._m02,m._m12,m._m22);
    return pow(max(0.,length(x)*length(y)*length(z)),1./3.);
}
#endif
