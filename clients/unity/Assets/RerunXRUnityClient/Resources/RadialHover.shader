Shader "RerunXR/RadialHover" { Properties {[HideInInspector] unity_GUIZTestMode("ZTest",Float)=4 _HoverColor("Hover",Color)=(.2,.3,.4,1) _Reveal("Reveal",Float)=0}
SubShader {Tags {"Queue"="Transparent" "RenderPipeline"="UniversalPipeline"} Pass {ZTest [unity_GUIZTestMode] ZWrite Off Cull Off Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
HLSLPROGRAM
#pragma vertex Vert
#pragma fragment Frag
#pragma multi_compile_instancing
#pragma multi_compile_local _ UNITY_UI_CLIP_RECT
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
float4 _ClipRect;float4 _HoverColor;float _Reveal;
struct A {float3 vertex:POSITION;float2 uv:TEXCOORD0;float4 color:COLOR;UNITY_VERTEX_INPUT_INSTANCE_ID};struct V {float4 vertex:SV_POSITION;float2 uv:TEXCOORD0;float4 color:COLOR;float3 world:TEXCOORD1;float2 local:TEXCOORD2;UNITY_VERTEX_OUTPUT_STEREO};
V Vert(A a){V v;UNITY_SETUP_INSTANCE_ID(a);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(v);v.vertex=TransformObjectToHClip(a.vertex);v.uv=a.uv;v.color=a.color;v.world=TransformObjectToWorld(a.vertex);v.local=a.vertex.xy;return v;}
half4 Frag(V v):SV_Target{UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);// The complete existing button mesh fades together. Gaze only selects the
// button; neither its location nor duration changes the highlight footprint.
float coverage=smoothstep(0,1,saturate(_Reveal));float4 result=lerp(v.color,float4(_HoverColor.rgb,v.color.a),coverage);
#ifdef UNITY_UI_CLIP_RECT
result.a*=step(_ClipRect.x,v.local.x)*step(_ClipRect.y,v.local.y)*step(v.local.x,_ClipRect.z)*step(v.local.y,_ClipRect.w);
#endif
return result;}
ENDHLSL
}}}
