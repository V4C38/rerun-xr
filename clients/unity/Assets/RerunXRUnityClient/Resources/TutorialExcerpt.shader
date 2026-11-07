Shader "RerunXR/TutorialExcerpt"{Properties{_Opacity("Opacity",Float)=1 _PointRadius("Point radius",Float)=0}SubShader{Tags{"Queue"="Transparent" "RenderPipeline"="UniversalPipeline"}Pass{Cull Off ZWrite Off Blend SrcAlpha OneMinusSrcAlpha
HLSLPROGRAM
#pragma vertex Vert
#pragma fragment Frag
#pragma multi_compile_instancing
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
CBUFFER_START(UnityPerMaterial)
float _Opacity,_PointRadius,_Build;
CBUFFER_END
struct A{float3 p:POSITION;float2 uv:TEXCOORD0;float4 c:COLOR;float2 reveal:TEXCOORD1;UNITY_VERTEX_INPUT_INSTANCE_ID};struct V{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float4 c:COLOR;float reveal:TEXCOORD1;UNITY_VERTEX_OUTPUT_STEREO};V Vert(A a){V v;UNITY_SETUP_INSTANCE_ID(a);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(v);float3 world=TransformObjectToWorld(a.p);world+=(_PointRadius*a.uv.x)*float3(UNITY_MATRIX_I_V._m00,UNITY_MATRIX_I_V._m10,UNITY_MATRIX_I_V._m20)+(_PointRadius*a.uv.y)*float3(UNITY_MATRIX_I_V._m01,UNITY_MATRIX_I_V._m11,UNITY_MATRIX_I_V._m21);v.p=TransformWorldToHClip(world);v.uv=a.uv;v.c=a.c;v.reveal=a.reveal.x;return v;}float4 Frag(V v):SV_Target{UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);clip(_Build-v.reveal);if(_PointRadius>0)clip(1-dot(v.uv,v.uv));return float4(v.c.rgb,v.c.a*_Opacity);}
ENDHLSL
}}}
