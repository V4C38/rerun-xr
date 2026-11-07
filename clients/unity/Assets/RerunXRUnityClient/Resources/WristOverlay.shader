Shader "RerunXR/WristOverlay" { Properties { [HideInInspector] unity_GUIZTestMode("ZTest",Float)=8 [PerRendererData] _MainTex("Texture",2D)="white"{} } SubShader {Tags {"Queue"="Overlay+200" "RenderPipeline"="UniversalPipeline"} Pass {ZTest [unity_GUIZTestMode] ZWrite Off Cull Off Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
HLSLPROGRAM
#pragma vertex Vert
#pragma fragment Frag
#pragma multi_compile_instancing
#pragma multi_compile_local _ UNITY_UI_CLIP_RECT
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "SurfaceGaze.hlsl"
float4 _ClipRect;float4 _TextureSampleAdd;TEXTURE2D(_MainTex);SAMPLER(sampler_MainTex);
struct A {float3 vertex:POSITION;float2 uv:TEXCOORD0;float4 color:COLOR;UNITY_VERTEX_INPUT_INSTANCE_ID};struct V{float4 vertex:SV_POSITION;float2 uv:TEXCOORD0;float4 color:COLOR;float3 world:TEXCOORD1;float2 local:TEXCOORD2;UNITY_VERTEX_OUTPUT_STEREO};
V Vert(A a){V v;UNITY_SETUP_INSTANCE_ID(a);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(v);v.vertex=TransformObjectToHClip(a.vertex);v.uv=a.uv;v.color=a.color;v.world=TransformObjectToWorld(a.vertex);v.local=a.vertex.xy;return v;}half4 Frag(V v):SV_Target {UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);float4 result=(SAMPLE_TEXTURE2D(_MainTex,sampler_MainTex,v.uv)+_TextureSampleAdd)*v.color;result.rgb=RerunSurfaceGaze(result.rgb,v.world);
#ifdef UNITY_UI_CLIP_RECT
result.a*=step(_ClipRect.x,v.local.x)*step(_ClipRect.y,v.local.y)*step(v.local.x,_ClipRect.z)*step(v.local.y,_ClipRect.w);
#endif
return result;}
ENDHLSL
}}}
