#ifndef RERUN_XR_SPATIAL_RAY_BOUNDS
#define RERUN_XR_SPATIAL_RAY_BOUNDS
// Preserves the caller's ray parameterization under arbitrary affine transforms.
float2 RerunUnitBoxInterval(float3 origin,float3 direction)
{
    float3 safe=float3(abs(direction.x)>1e-20?direction.x:1e-20,abs(direction.y)>1e-20?direction.y:1e-20,abs(direction.z)>1e-20?direction.z:1e-20);
    float3 a=-origin/safe,b=(1-origin)/safe,low=min(a,b),high=max(a,b);
    return float2(max(max(low.x,low.y),low.z),min(min(high.x,high.y),high.z));
}
#endif
