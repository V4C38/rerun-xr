Shader "RerunXR/StartupWordmark" {Properties {_MainTex("Texture",2D)="white"{} _Progress("Progress",Float)=1} SubShader {Tags {"Queue"="Overlay+210" "RenderPipeline"="UniversalPipeline"}Pass {ZTest Always ZWrite Off Cull Off Blend SrcAlpha OneMinusSrcAlpha
HLSLPROGRAM
#pragma vertex Vert
#pragma fragment Frag
#pragma multi_compile_instancing
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
TEXTURE2D(_MainTex);SAMPLER(sampler_MainTex);float4 _MainTex_TexelSize;float _Progress;
struct A{float3 p:POSITION;float2 uv:TEXCOORD0;float4 c:COLOR;UNITY_VERTEX_INPUT_INSTANCE_ID};struct V{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float4 c:COLOR;UNITY_VERTEX_OUTPUT_STEREO};V Vert(A a){V v;UNITY_SETUP_INSTANCE_ID(a);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(v);v.p=TransformObjectToHClip(a.p);v.uv=a.uv;v.c=a.c;return v;}
float4 Frag(V v):SV_Target{UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);float alpha=SAMPLE_TEXTURE2D(_MainTex,sampler_MainTex,v.uv).a;float inner=alpha;for(int i=0;i<4;i++){float2 d=float2((i==0?1:i==1?-1:0),(i==2?1:i==3?-1:0))*_MainTex_TexelSize.xy*3;inner=min(inner,SAMPLE_TEXTURE2D(_MainTex,sampler_MainTex,v.uv+d).a);}float draw=saturate((_Progress*1.4-v.uv.x)*8);float fill=smoothstep(.45,.9,_Progress);return float4(v.c.rgb,v.c.a*draw*lerp(saturate(alpha-inner),alpha,fill));}
ENDHLSL
}}}
