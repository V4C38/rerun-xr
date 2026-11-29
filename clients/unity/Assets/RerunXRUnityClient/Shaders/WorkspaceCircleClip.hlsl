#ifndef RERUN_XR_WORKSPACE_CIRCLE_CLIP
#define RERUN_XR_WORKSPACE_CIRCLE_CLIP
// Per draw/request, never a mutable camera-global clip plane.
float4 _WorkspaceCircle; // center.xyz, radius squared
float4 _WorkspaceCircleAxis; // unit normal.xyz, 0 disabled / 1 cylinder / 2 cylinder and floor
float RerunCircleDistanceSquared(float3 world)
{
    float3 delta=world-_WorkspaceCircle.xyz;
    delta-=_WorkspaceCircleAxis.xyz*dot(delta,_WorkspaceCircleAxis.xyz);
    return dot(delta,delta);
}
bool RerunCircleContains(float3 world)
{
    if(_WorkspaceCircleAxis.w<.5)return true;
    if(_WorkspaceCircleAxis.w>1.5){if(world.y<_WorkspaceCircle.y-.0001)return false;}
    return RerunCircleDistanceSquared(world)<=_WorkspaceCircle.w;
}
// Conservative whole-footprint rejection only. Crossing geometry is still
// clipped at its actual fragment surface by the predicate above.
bool RerunCircleMayOverlapSphere(float3 center,float worldRadius)
{
    if(_WorkspaceCircleAxis.w<.5)return true;
    float radius=abs(worldRadius);if(_WorkspaceCircleAxis.w>1.5){if(center.y+radius<_WorkspaceCircle.y-.0001)return false;}float expanded=sqrt(max(0,_WorkspaceCircle.w))+radius+max(1e-6,radius*1e-5);
    return RerunCircleDistanceSquared(center)<=expanded*expanded;
}
// Direction uses the caller's ray parameterization (including volume-local t).
bool RerunCircleRayIntervalFor(float3 origin,float3 direction,float4 circle,float4 axis,inout float start,inout float end)
{
    // A single boolean exit avoids a Metal cross-compiler phi conversion of
    // mixed bool/inout-float early returns when inlined into volume loops.
    if(axis.w>=.5){
        float3 offset=origin-circle.xyz;
        offset-=axis.xyz*dot(offset,axis.xyz);
        float3 tangent=direction-axis.xyz*dot(direction,axis.xyz);
        float a=dot(tangent,tangent),b=dot(offset,tangent),c=dot(offset,offset)-circle.w;
        if(a<1e-12){if(c>0)end=start;}
        else{
            float discriminant=b*b-a*c;
            if(discriminant<0)end=start;
            else{float root=sqrt(max(0,discriminant));start=max(start,(-b-root)/a);end=min(end,(-b+root)/a);}
        }
        if(axis.w>1.5){
            float floor=circle.y-.0001;
            if(abs(direction.y)<1e-12){if(origin.y<floor)end=start;}
            else{float crossing=(floor-origin.y)/direction.y;if(direction.y>0)start=max(start,crossing);else end=min(end,crossing);}
        }
    }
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
