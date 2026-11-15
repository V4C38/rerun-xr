Shader "RerunXR/TutorialMask"{SubShader{Tags{"RenderPipeline"="UniversalPipeline"}Pass{Cull Off ZWrite On ZTest LEqual
HLSLPROGRAM
#pragma target 4.5
#pragma vertex Vert
#pragma fragment Frag
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#define RERUN_CIRCLE_WORLD_ONLY
#include "../Shaders/WorkspaceCircleClip.hlsl"
ByteAddressBuffer _Geometry;int _Kind,_Offset,_Count,_IndicesOffset,_UvOffset,_HasTexture;float _Radius;float4x4 _Scene,_ViewProjection,_InverseView;TEXTURE2D(_SurfaceTexture);SAMPLER(sampler_SurfaceTexture);
struct V{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float3 world:TEXCOORD1;};V Vert(uint vertex:SV_VertexID){V v;v.uv=0;float3 p;
if(_Kind==0){uint index=vertex/6;uint b=_Offset;uint2 packed=_Geometry.Load2(b+48+index*8);p=asfloat(_Geometry.Load3(b))+float3(packed.x&65535,packed.x>>16,packed.y&65535)*asfloat(_Geometry.Load3(b+24));float2 corners[6]={float2(-1,-1),float2(1,-1),float2(1,1),float2(-1,-1),float2(1,1),float2(-1,1)};v.uv=corners[vertex%6];float3 world=mul(_Scene,float4(p,1)).xyz;float radius=max(.001,_Radius*length(_Scene._m00_m10_m20));world+=(_InverseView._m00_m10_m20*v.uv.x+_InverseView._m01_m11_m21*v.uv.y)*radius;v.world=world;v.p=mul(_ViewProjection,float4(world,1));}
else{uint index=_Geometry.Load(_IndicesOffset+vertex*4);p=asfloat(_Geometry.Load3(8+index*12));v.world=mul(_Scene,float4(p,1)).xyz;v.p=mul(_ViewProjection,float4(v.world,1));if(_HasTexture!=0)v.uv=asfloat(_Geometry.Load2(_UvOffset+index*8));}return v;}
float4 Frag(V v):SV_Target{RerunClipCircle(v.world);if(_Kind==0)clip(1-dot(v.uv,v.uv));else if(_HasTexture!=0)clip(SAMPLE_TEXTURE2D(_SurfaceTexture,sampler_SurfaceTexture,v.uv).a-.05);return 1;}
ENDHLSL
}}}
