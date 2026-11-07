Shader "RerunXR/WorkspaceGradient" {
Properties { _Bottom("Bottom",Color)=(.051,.051,.051,1) _Top("Top",Color)=(.165,.165,.165,1) _Opacity("Opacity",Float)=1 }
SubShader { Tags {"Queue"="Background" "RenderPipeline"="UniversalPipeline"} Pass {Cull Front ZWrite Off ZTest LEqual Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
HLSLPROGRAM
#pragma vertex Vert
#pragma fragment Frag
#pragma multi_compile_instancing
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
float4 _Bottom,_Top;float _Opacity;
struct A {float3 position:POSITION;UNITY_VERTEX_INPUT_INSTANCE_ID};struct V {float4 position:SV_POSITION;float3 direction:TEXCOORD0;UNITY_VERTEX_OUTPUT_STEREO};
V Vert(A a){V v;UNITY_SETUP_INSTANCE_ID(a);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(v);v.position=TransformObjectToHClip(a.position);v.direction=a.position;return v;}
half4 Frag(V v):SV_Target{UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);float t=smoothstep(-.6,.8,normalize(v.direction).y);return float4(lerp(_Bottom.rgb,_Top.rgb,t),_Opacity);}
ENDHLSL
}}}
