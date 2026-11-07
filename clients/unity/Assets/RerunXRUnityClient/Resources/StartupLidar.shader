Shader "RerunXR/StartupLidar"{Properties{_MainTex("Lidar",2D)="black"{}}SubShader{Tags{"Queue"="Overlay+209" "RenderPipeline"="UniversalPipeline"}Pass{ZTest Always ZWrite Off Cull Off Blend SrcAlpha OneMinusSrcAlpha
HLSLPROGRAM
#pragma vertex Vert
#pragma fragment Frag
#pragma multi_compile_instancing
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
TEXTURE2D(_MainTex);SAMPLER(sampler_MainTex);float _TimeProgress;
struct A{float3 p:POSITION;float2 uv:TEXCOORD0;float4 c:COLOR;UNITY_VERTEX_INPUT_INSTANCE_ID};struct V{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float4 c:COLOR;UNITY_VERTEX_OUTPUT_STEREO};V Vert(A a){V v;UNITY_SETUP_INSTANCE_ID(a);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(v);v.p=TransformObjectToHClip(a.p);v.uv=a.uv;v.c=a.c;return v;}float4 Frag(V v):SV_Target{UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);float dots=SAMPLE_TEXTURE2D(_MainTex,sampler_MainTex,v.uv).r;float hash=frac(sin(dot(floor(v.uv*80),float2(12.9898,78.233)))*43758.5453);float reveal=smoothstep(hash,hash+.2,_TimeProgress*2);return float4(lerp(float3(.3,.5,.65),float3(.6,.55,.42),v.uv.y),dots*reveal*v.c.a*.45);}
ENDHLSL
}}}