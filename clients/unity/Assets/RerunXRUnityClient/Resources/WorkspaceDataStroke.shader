Shader "RerunXR/WorkspaceDataStroke" {
Properties {_Color("Color",Color)=(1,1,1,1) [Enum(UnityEngine.Rendering.CompareFunction)] _ZTest("Depth test",Float)=4}
SubShader {Tags {"Queue"="Transparent+215" "RenderPipeline"="UniversalPipeline"}Pass {ZTest [_ZTest] ZWrite Off Cull Off Blend SrcAlpha OneMinusSrcAlpha
HLSLPROGRAM
#pragma target 3.5
#pragma vertex Vert
#pragma fragment Frag
#pragma multi_compile_instancing
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "../Shaders/WorkspaceCircleClip.hlsl"
float4 _Color;
struct A{float3 position:POSITION;float4 color:COLOR;UNITY_VERTEX_INPUT_INSTANCE_ID};
struct V{float4 position:SV_POSITION;float4 color:COLOR;float3 world:TEXCOORD0;UNITY_VERTEX_OUTPUT_STEREO};
V Vert(A input){V output;UNITY_SETUP_INSTANCE_ID(input);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);output.world=TransformObjectToWorld(input.position);output.position=TransformWorldToHClip(output.world);output.color=input.color*_Color;return output;}
float4 Frag(V input):SV_Target{UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);RerunClipCircle(input.world);return input.color;}
ENDHLSL
}}}
