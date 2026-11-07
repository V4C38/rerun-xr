Shader "RerunXR/TutorialRobot"{Properties{_Opacity("Opacity",Float)=1}SubShader{Tags{"Queue"="Transparent" "RenderPipeline"="UniversalPipeline"}Pass{Cull Off ZWrite On Blend SrcAlpha OneMinusSrcAlpha
HLSLPROGRAM
#pragma vertex Vert
#pragma fragment Frag
#pragma multi_compile_instancing
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
float _Opacity;
struct A{float3 p:POSITION;float4 c:COLOR;UNITY_VERTEX_INPUT_INSTANCE_ID};struct V{float4 p:SV_POSITION;float4 c:COLOR;UNITY_VERTEX_OUTPUT_STEREO};V Vert(A a){V v;UNITY_SETUP_INSTANCE_ID(a);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(v);v.p=TransformObjectToHClip(a.p);v.c=a.c;return v;}float4 Frag(V v):SV_Target{UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);clip(_Opacity-.001);return float4(v.c.rgb,v.c.a*_Opacity);}
ENDHLSL
}}}
