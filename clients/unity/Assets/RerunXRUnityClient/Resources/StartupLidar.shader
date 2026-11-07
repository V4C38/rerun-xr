Shader "RerunXR/StartupLidar"{SubShader{Tags{"Queue"="Overlay+209" "RenderPipeline"="UniversalPipeline"}Pass{ZTest Always ZWrite Off Cull Off Blend SrcAlpha OneMinusSrcAlpha
HLSLPROGRAM
#pragma vertex Vert
#pragma fragment Frag
#pragma multi_compile_instancing
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
float _TimeProgress,_Opacity;
struct A{float3 p:POSITION;float2 uv:TEXCOORD0;float2 seed:TEXCOORD1;float4 c:COLOR;UNITY_VERTEX_INPUT_INSTANCE_ID};struct V{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float seed:TEXCOORD1;float4 c:COLOR;UNITY_VERTEX_OUTPUT_STEREO};V Vert(A a){V v;UNITY_SETUP_INSTANCE_ID(a);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(v);v.p=TransformObjectToHClip(a.p);v.uv=a.uv;v.seed=a.seed.x;v.c=a.c;return v;}float4 Frag(V v):SV_Target{UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);float soft=exp(-dot(v.uv,v.uv)*4)*smoothstep(1,.6,length(v.uv));float reveal=smoothstep(v.seed,v.seed+.025,_TimeProgress*1.7);return float4(v.c.rgb,soft*reveal*_Opacity*.38);}
ENDHLSL
}}}
