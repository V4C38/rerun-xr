Shader "RerunXR/MenuHeroVeil"{Properties{[HideInInspector] unity_GUIZTestMode("ZTest",Float)=4 _MainTex("Texture",2D)="white"{}}SubShader{Tags{"Queue"="Transparent" "RenderPipeline"="UniversalPipeline"}Pass{ZTest [unity_GUIZTestMode] Cull Off ZWrite Off Blend SrcAlpha OneMinusSrcAlpha
HLSLPROGRAM
#pragma vertex Vert
#pragma fragment Frag
#pragma multi_compile_instancing
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
struct A{float3 p:POSITION;float2 uv:TEXCOORD0;float4 c:COLOR;UNITY_VERTEX_INPUT_INSTANCE_ID};struct V{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float4 c:COLOR;UNITY_VERTEX_OUTPUT_STEREO};V Vert(A a){V v;UNITY_SETUP_INSTANCE_ID(a);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(v);v.p=TransformObjectToHClip(a.p);v.uv=a.uv;v.c=a.c;return v;}float4 Frag(V v):SV_Target{UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);return float4(.025,.025,.025,lerp(.97,.05,smoothstep(.15,.85,v.uv.x))*v.c.a);}
ENDHLSL
}}}