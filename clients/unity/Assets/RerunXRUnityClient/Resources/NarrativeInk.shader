Shader "RerunXR/NarrativeInk" {Properties{_Opacity("Opacity",Float)=1}SubShader{Tags{"Queue"="Transparent" "RenderPipeline"="UniversalPipeline"}Pass{ZTest Always ZWrite Off Cull Off Blend SrcAlpha OneMinusSrcAlpha
HLSLPROGRAM
#pragma vertex Vert
#pragma fragment Frag
#pragma multi_compile_instancing
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
float _Opacity;struct A{float3 p:POSITION;float3 n:NORMAL;float4 c:COLOR;UNITY_VERTEX_INPUT_INSTANCE_ID};struct V{float4 p:SV_POSITION;float3 world:TEXCOORD0;float3 normal:TEXCOORD1;float4 color:COLOR;UNITY_VERTEX_OUTPUT_STEREO};V Vert(A a){V v;UNITY_SETUP_INSTANCE_ID(a);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(v);v.p=TransformObjectToHClip(a.p);v.world=TransformObjectToWorld(a.p);v.normal=TransformObjectToWorldNormal(a.n);v.color=a.c;return v;}float4 Frag(V v):SV_Target{UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);float facing=abs(dot(normalize(v.normal),normalize(_WorldSpaceCameraPos-v.world)));return float4(v.color.rgb*.35,pow(smoothstep(0,1,facing),3)*.32*_Opacity);}
ENDHLSL
}}}
