Shader "RerunXR/StartupStrokes" {Properties{_MainTex("Texture",2D)="white"{} _Seed("Stroke variant",Float)=0 _TimeProgress("Progress",Float)=0 _Black("Black ink",Float)=0 _LayerCount("Depth samples",Float)=1 _Opacity("Opacity",Float)=1 _ShadowStrength("Soft text shadow",Float)=0}SubShader{Tags{"Queue"="Overlay+205" "RenderPipeline"="UniversalPipeline"}Pass{ZTest Always ZWrite Off Cull Off Blend SrcAlpha OneMinusSrcAlpha
HLSLPROGRAM
#pragma vertex Vert
#pragma fragment Frag
#pragma multi_compile_instancing
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "NarrativeStrokeField.hlsl"
float _Seed,_TimeProgress,_Black,_LayerCount,_Opacity,_ShadowStrength;struct A{float3 p:POSITION;float2 uv:TEXCOORD0;float4 c:COLOR;UNITY_VERTEX_INPUT_INSTANCE_ID};struct V{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float4 c:COLOR;UNITY_VERTEX_OUTPUT_STEREO};V Vert(A a){V v;UNITY_SETUP_INSTANCE_ID(a);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(v);v.p=TransformObjectToHClip(a.p);v.uv=a.uv;v.c=a.c;return v;}
float4 Frag(V v):SV_Target{UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);float3 color;float amount,edge;NarrativeStrokeField(v.uv,_Seed,_TimeProgress,color,amount,edge);float2 p=v.uv*2-1;color*=1-_ShadowStrength*exp(-pow(p.x/.8,4)-pow(p.y/.38,2));float alpha=_Black>.5?saturate(amount*1.35)*.96:amount*.352;return float4(_Black>.5?float3(0,0,0):color,1-pow(1-saturate(alpha*edge*v.c.a*_Opacity),1/max(1,_LayerCount)));}
ENDHLSL
}}}
