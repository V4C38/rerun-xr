Shader "RerunXR/AssistantOrb" {
 Properties { _Envelope("Voice envelope",Range(0,1))=0 _Activity("Activity",Range(0,1))=0 _Hover("Hover",Range(0,1))=0 _Visibility("Visibility",Range(0,1))=1 _Motion("Motion",Range(0,1))=1 _Phase("Deterministic presentation phase",Float)=0 }
 SubShader { Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent+28" }
 Pass { Name "NarratorOrb" Tags { "LightMode"="NarratorOrb" } ZWrite Off ZTest Always Cull Back Blend SrcAlpha OneMinusSrcAlpha
 HLSLPROGRAM
 #pragma vertex Vert
 #pragma fragment Frag
 #pragma multi_compile_instancing
 #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
 CBUFFER_START(UnityPerMaterial)
 float _Envelope,_Activity,_Hover,_Visibility,_Motion,_Phase;
 CBUFFER_END
 struct A {float3 p:POSITION;float3 n:NORMAL;UNITY_VERTEX_INPUT_INSTANCE_ID};
 struct V {float4 p:SV_POSITION;float3 n:TEXCOORD0;float3 world:TEXCOORD1;UNITY_VERTEX_OUTPUT_STEREO};
 V Vert(A a) {V v;UNITY_SETUP_INSTANCE_ID(a);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(v);
 float3 p=a.p+a.n*(sin(a.p.y*10+_Phase*2)*sin(a.p.z*9-_Phase)*.005*_Envelope*_Motion);
 v.p=TransformObjectToHClip(p);v.n=TransformObjectToWorldNormal(a.n);v.world=TransformObjectToWorld(p);return v;}
 half4 Frag(V i):SV_Target {UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
 float3 n=normalize(i.n),v=normalize(GetCameraPositionWS()-i.world);float facing=saturate(dot(n,v));float rim=pow(1-facing,3);
 float3 light=normalize(float3(-.45,.72,-.54));float glint=pow(saturate(dot(reflect(-light,n),v)),64);
 float second=pow(saturate(dot(reflect(normalize(float3(.6,-.2,-.7)),n),v)),48);
 float3 glass=lerp(float3(.26,.65,.86),float3(.67,.94,.87),saturate(n.y*.5+.5));
 float3 color=glass*(.28+rim*.65)+float3(.68,.87,1)*glint+float3(1,.79,.40)*second*.45;
 color=lerp(color,float3(1,1,1),_Hover*(.12+.7*smoothstep(.45,.95,rim)));
 return half4(color*1.55,saturate(.055+rim*(.62+_Hover*.3)+glint*.40+second*.14+_Activity*.025)*_Visibility);}
 ENDHLSL
 }}
}
