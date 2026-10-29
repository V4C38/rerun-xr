Shader "RerunXR/WristOverlay" { Properties { [PerRendererData] _MainTex("Texture",2D)="white"{} } SubShader {Tags {"Queue"="Overlay+200" "RenderPipeline"="UniversalPipeline"} Pass {ZTest Always ZWrite Off Cull Off Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
HLSLPROGRAM
#pragma vertex Vert
#pragma fragment Frag
#pragma multi_compile_instancing
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
float4 _TextureSampleAdd;TEXTURE2D(_MainTex);SAMPLER(sampler_MainTex);
struct A {float3 vertex:POSITION;float2 uv:TEXCOORD0;float4 color:COLOR;UNITY_VERTEX_INPUT_INSTANCE_ID};struct V{float4 vertex:SV_POSITION;float2 uv:TEXCOORD0;float4 color:COLOR;UNITY_VERTEX_OUTPUT_STEREO};
V Vert(A a){V v;UNITY_SETUP_INSTANCE_ID(a);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(v);v.vertex=TransformObjectToHClip(a.vertex);v.uv=a.uv;v.color=a.color;return v;}half4 Frag(V v):SV_Target {UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);return (SAMPLE_TEXTURE2D(_MainTex,sampler_MainTex,v.uv)+_TextureSampleAdd)*v.color;}
ENDHLSL
}}}
