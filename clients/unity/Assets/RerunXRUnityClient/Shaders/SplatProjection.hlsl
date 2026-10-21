#ifndef RERUN_XR_SPLAT_PROJECTION_INCLUDED
#define RERUN_XR_SPLAT_PROJECTION_INCLUDED
#include "SplatData.hlsl"
// EWA/SH port of pinned gaussian_splat.wgsl da3164f. The independent
// original-WGSL Metal oracle verifies this SAME function used by graphics.
struct SplatProjection{float4 clip;float4 color;float3 conic;float2 offset;};
SplatProjection SplatProject(SplatData s,float4x4 worldFromObject,float4x4 objectFromWorld,float4x4 viewFromWorld,float4x4 projectionFromWorld,float2 resolution,float2 focal,float2 tanHalfFov,float3 cameraWorld,uint vertex)
{
 SplatProjection o=(SplatProjection)0;o.clip=float4(0,0,2,1);
 float3 world=mul(worldFromObject,float4(s.center,1)).xyz;
 float3 cam=mul(viewFromWorld,float4(world,1)).xyz;cam.z=-cam.z;
 if(cam.z<=0||!all(isfinite(cam)))return o;
 float3x3 rotation=SplatRotation(normalize(s.quaternion));
 float3x3 rs=mul(rotation,float3x3(s.scale.x,0,0,0,s.scale.y,0,0,0,s.scale.z));
 float3x3 m=mul((float3x3)worldFromObject,rs);float3x3 covariance=mul(m,transpose(m));
 float3x3 view=(float3x3)viewFromWorld;view[2]=-view[2];
 float2 limit=1.3*tanHalfFov;float2 xy=clamp(cam.xy/cam.z,-limit,limit)*cam.z;
 float3x3 jacobian=float3x3(focal.x/cam.z,0,-focal.x*xy.x/(cam.z*cam.z),0,focal.y/cam.z,-focal.y*xy.y/(cam.z*cam.z),0,0,0);
 float3x3 jw=mul(jacobian,view);float3x3 full=mul(mul(jw,covariance),transpose(jw));float3 cov=float3(full[0][0]+.3,full[0][1],full[1][1]+.3);
 float determinant=cov.x*cov.z-cov.y*cov.y;if(determinant<=0||!all(isfinite(cov)))return o;
 float mid=.5*(cov.x+cov.z),disc=sqrt(max(.01,mid*mid-determinant));float major=mid+disc,minor=max(.01,mid-disc);float2 axis=float2(1,0);if(abs(cov.y)>1e-8)axis=normalize(float2(cov.y,major-cov.x));else if(cov.z>cov.x)axis=float2(0,1);
 const float2 corners[6]={float2(-1,-1),float2(1,-1),float2(1,1),float2(-1,-1),float2(1,1),float2(-1,1)};float2 corner=corners[vertex%6];float2 offset=corner.x*3.5*sqrt(major)*axis+corner.y*3.5*sqrt(minor)*float2(-axis.y,axis.x);
 float4 clip=mul(projectionFromWorld,float4(world,1));clip.xy+=offset*2/resolution*clip.w;o.clip=clip;o.offset=offset;o.conic=float3(cov.z,-cov.y,cov.x)/determinant;
 float3 rgb=s.rgba.rgb;if(s.coefficients>0){float3 cameraObject=mul(objectFromWorld,float4(cameraWorld,1)).xyz;rgb=saturate(SplatSrgb(SplatLinear(rgb))+SplatSH(s,normalize(s.center-cameraObject)));}o.color=float4(SplatLinear(rgb),s.rgba.a);return o;
}
float SplatAlpha(float4 color,float3 conic,float2 d){float power=-.5*(conic.x*d.x*d.x+conic.z*d.y*d.y)-conic.y*d.x*d.y;return min(.999,color.a*exp(min(0,power)));}
#endif
