Shader "RerunXR/VolumePanelDepth" { SubShader { Tags {"RenderPipeline"="UniversalPipeline"} Pass { ZWrite Off ZTest Always Cull Off Blend One One BlendOp Min
HLSLPROGRAM
#pragma target 4.5
#pragma multi_compile_instancing
#pragma vertex Vert
#pragma fragment Frag
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
TEXTURE2D(_MainTex);SAMPLER(sampler_MainTex);float _InheritedAlpha,_Overlay;
struct A{float3 vertex:POSITION;float2 uv:TEXCOORD0;float4 color:COLOR;UNITY_VERTEX_INPUT_INSTANCE_ID};
struct V{float4 position:SV_POSITION;float2 uv:TEXCOORD0;float alpha:TEXCOORD1;float eyeDepth:TEXCOORD2;UNITY_VERTEX_OUTPUT_STEREO};
V Vert(A input){V output;UNITY_SETUP_INSTANCE_ID(input);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);float3 world=TransformObjectToWorld(input.vertex);output.position=TransformWorldToHClip(world);output.eyeDepth=-TransformWorldToView(world).z;output.uv=input.uv;output.alpha=input.color.a*_InheritedAlpha;return output;}
float Frag(V input):SV_Target{UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);float alpha=SAMPLE_TEXTURE2D(_MainTex,sampler_MainTex,input.uv).a*input.alpha;clip(alpha-(_Overlay>.5?.001:.999));return _Overlay>.5?0:input.eyeDepth;}
ENDHLSL
}
} }
