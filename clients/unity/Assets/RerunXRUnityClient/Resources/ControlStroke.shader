Shader "RerunXR/ControlStroke" {
Properties { [MainColor] _BaseColor("Color",Color)=(.33,.33,.33,1) }
SubShader {Tags {"Queue"="Transparent" "RenderPipeline"="UniversalPipeline"} Pass {ZWrite Off Cull Off Blend SrcAlpha OneMinusSrcAlpha
HLSLPROGRAM
#pragma vertex Vert
#pragma fragment Frag
#pragma multi_compile_instancing
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "SurfaceGaze.hlsl"
float4 _BaseColor;
struct A {float3 vertex:POSITION;float4 color:COLOR;UNITY_VERTEX_INPUT_INSTANCE_ID};
struct V {float4 vertex:SV_POSITION;float3 world:TEXCOORD0;float4 color:COLOR;UNITY_VERTEX_OUTPUT_STEREO};
V Vert(A a){V v;UNITY_SETUP_INSTANCE_ID(a);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(v);v.vertex=TransformObjectToHClip(a.vertex);v.world=TransformObjectToWorld(a.vertex);v.color=a.color;return v;}
half4 Frag(V v):SV_Target{UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);float4 color=_BaseColor*v.color;color.rgb=RerunSurfaceGaze(color.rgb,v.world);return color;}
ENDHLSL
}}}
