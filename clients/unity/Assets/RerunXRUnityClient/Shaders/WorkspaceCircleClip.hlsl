#ifndef RERUN_XR_WORKSPACE_CIRCLE_CLIP
#define RERUN_XR_WORKSPACE_CIRCLE_CLIP
// Per draw/request, never a mutable camera-global clip plane.
float4 _WorkspaceCircle; // center.xyz, radius squared
float4 _WorkspaceCircleAxis; // unit normal.xyz, enabled
float RerunCircleDistanceSquared(float3 world)
{
    float3 delta=world-_WorkspaceCircle.xyz;
    delta-=_WorkspaceCircleAxis.xyz*dot(delta,_WorkspaceCircleAxis.xyz);
    return dot(delta,delta);
}
bool RerunCircleContains(float3 world)
{
    return _WorkspaceCircleAxis.w<.5||RerunCircleDistanceSquared(world)<=_WorkspaceCircle.w;
}
// Conservative whole-footprint rejection only. Crossing geometry is still
// clipped at its actual fragment surface by the predicate above.
bool RerunCircleMayOverlapSphere(float3 center,float worldRadius)
{
    if(_WorkspaceCircleAxis.w<.5)return true;
    float radius=abs(worldRadius);float expanded=sqrt(max(0,_WorkspaceCircle.w))+radius+max(1e-6,radius*1e-5);
    return RerunCircleDistanceSquared(center)<=expanded*expanded;
}
// Direction uses the caller's ray parameterization (including volume-local t).
bool RerunCircleRayIntervalFor(float3 origin,float3 direction,float4 circle,float4 axis,inout float start,inout float end)
{
    if(axis.w<.5)return end>start;
    float3 offset=origin-circle.xyz;
    offset-=axis.xyz*dot(offset,axis.xyz);
    float3 tangent=direction-axis.xyz*dot(direction,axis.xyz);
    float a=dot(tangent,tangent),b=dot(offset,tangent),c=dot(offset,offset)-circle.w;
    if(a<1e-12)return c<=0&&end>start;
    float discriminant=b*b-a*c;if(discriminant<0)return false;
    float root=sqrt(max(0,discriminant));start=max(start,(-b-root)/a);end=min(end,(-b+root)/a);
    return end>start;
}
bool RerunCircleRayInterval(float3 origin,float3 direction,inout float start,inout float end)
{return RerunCircleRayIntervalFor(origin,direction,_WorkspaceCircle,_WorkspaceCircleAxis,start,end);}
#if !defined(SHADER_STAGE_COMPUTE) && !defined(RERUN_CIRCLE_COMPUTE)
void RerunClipCircle(float3 world){if(!RerunCircleContains(world))clip(-1);}
// Expand screen-sized primitives in the vertex stage, then interpolate their
// actual world positions. Fragment SV_POSITION is a raster pixel, not a
// projection coordinate: XR viewport/render scaling must not affect clipping.
#ifndef RERUN_CIRCLE_WORLD_ONLY
float3 RerunProjectedVertexWorld(float4 positionCS)
{
    float4 world=mul(UNITY_MATRIX_I_VP,positionCS);
    return world.xyz/world.w;
}
#endif
#endif
#endif
