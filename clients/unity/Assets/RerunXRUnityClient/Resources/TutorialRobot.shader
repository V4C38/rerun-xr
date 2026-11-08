Shader "RerunXR/TutorialRobot"{Properties{_Opacity("Opacity",Float)=1 _Tint("Tint",Color)=(1,1,1,1)}SubShader{Tags{"Queue"="Transparent" "RenderPipeline"="UniversalPipeline"}Pass{Cull Off ZWrite On Blend SrcAlpha OneMinusSrcAlpha
HLSLPROGRAM
#pragma vertex Vert
#pragma fragment Frag
#pragma multi_compile_instancing
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
float _Opacity;float4 _Tint;
struct A{float3 p:POSITION;float3 normal:NORMAL;float4 c:COLOR;UNITY_VERTEX_INPUT_INSTANCE_ID};struct V{float4 p:SV_POSITION;float4 c:COLOR;UNITY_VERTEX_OUTPUT_STEREO};V Vert(A a){V v;UNITY_SETUP_INSTANCE_ID(a);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(v);v.p=TransformObjectToHClip(a.p);float3 normal=TransformObjectToWorldNormal(a.normal);float lighting=.6+.4*saturate(dot(normal,normalize(float3(-.4,.8,-.5))));v.c=float4(a.c.rgb*_Tint.rgb*lighting,a.c.a);return v;}float4 Frag(V v):SV_Target{UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);clip(_Opacity-.001);return float4(v.c.rgb,v.c.a*_Opacity);}
ENDHLSL
}}}
