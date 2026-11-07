Shader "RerunXR/RadialHover" { Properties {[HideInInspector] unity_GUIZTestMode("ZTest",Float)=4 _HoverColor("Hover",Color)=(.2,.3,.4,1) _Reveal("Reveal",Float)=0 _Origin("Origin",Vector)=(.5,.5,0,0) _Aspect("Aspect",Float)=1}
SubShader {Tags {"Queue"="Transparent" "RenderPipeline"="UniversalPipeline"} Pass {ZTest [unity_GUIZTestMode] ZWrite Off Cull Off Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
HLSLPROGRAM
#pragma vertex Vert
#pragma fragment Frag
#pragma multi_compile_instancing
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "SurfaceGaze.hlsl"
float4 _HoverColor,_Origin;float _Reveal,_Aspect;
struct A {float3 vertex:POSITION;float2 uv:TEXCOORD0;float4 color:COLOR;UNITY_VERTEX_INPUT_INSTANCE_ID};struct V {float4 vertex:SV_POSITION;float2 uv:TEXCOORD0;float4 color:COLOR;float3 world:TEXCOORD1;UNITY_VERTEX_OUTPUT_STEREO};
V Vert(A a){V v;UNITY_SETUP_INSTANCE_ID(a);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(v);v.vertex=TransformObjectToHClip(a.vertex);v.uv=a.uv;v.color=a.color;v.world=TransformObjectToWorld(a.vertex);return v;}
half4 Frag(V v):SV_Target{UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);float2 scale=float2(_Aspect,1);float extent=length(max(_Origin.xy,1-_Origin.xy)*scale);float d=length((v.uv-_Origin.xy)*scale)/max(.001,extent);float reveal=_Reveal*_Reveal*(3-2*_Reveal);float coverage=(1-smoothstep(reveal-.15,reveal+.03,d))*smoothstep(0,.08,_Reveal);coverage=_Reveal>=1?1:(_Reveal<=0?0:coverage);float4 result=lerp(v.color,float4(_HoverColor.rgb,v.color.a),coverage);result.rgb=RerunSurfaceGaze(result.rgb,v.world);return result;}
ENDHLSL
}}}
