Shader "RerunXR/Editor/ResearchVehicleDepth" { SubShader { Tags {"RenderPipeline"="UniversalPipeline"} Pass { Cull Off ZWrite On
HLSLPROGRAM
#pragma vertex Vert
#pragma fragment Frag
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
float4 _DepthRange;
struct V{float4 position:SV_POSITION;float depth:TEXCOORD0;};
V Vert(float3 position:POSITION){V v;float3 world=TransformObjectToWorld(position);v.position=TransformWorldToHClip(world);v.depth=-TransformWorldToView(world).z;return v;}
float Frag(V v):SV_Target{return .10+.68*saturate((v.depth-_DepthRange.x)/max(.000001,_DepthRange.y));}
ENDHLSL
}}}
