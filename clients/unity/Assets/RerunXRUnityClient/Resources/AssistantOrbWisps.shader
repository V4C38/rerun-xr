Shader "RerunXR/AssistantOrbWisps" {
 Properties { _Envelope("Voice envelope",Range(0,1))=0 _Activity("Activity",Range(0,1))=0 _Hover("Hover",Range(0,1))=0 _Visibility("Visibility",Range(0,1))=1 _Motion("Motion",Range(0,1))=1 _Phase("Deterministic presentation phase",Float)=0 }
 SubShader { Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent+26" }
 Pass { Name "NarratorOrb" Tags { "LightMode"="NarratorOrb" } ZWrite Off ZTest Always Cull Off Blend SrcAlpha OneMinusSrcAlpha
 HLSLPROGRAM
 #pragma vertex Vert
 #pragma fragment Frag
 #pragma multi_compile_instancing
 #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
 CBUFFER_START(UnityPerMaterial)
 float _Envelope,_Activity,_Hover,_Visibility,_Motion,_Phase;
 CBUFFER_END
 struct A {float3 p:POSITION;float3 n:NORMAL;float2 uv:TEXCOORD0;half4 color:COLOR;UNITY_VERTEX_INPUT_INSTANCE_ID};
 struct V {float4 p:SV_POSITION;float2 uv:TEXCOORD0;half3 color:COLOR;UNITY_VERTEX_OUTPUT_STEREO};
 V Vert(A a) {V v;UNITY_SETUP_INSTANCE_ID(a);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(v);
 float time=_Phase*_Motion;float bias=a.color.g*5+a.color.r*2;float3 p=a.p+a.n*sin(a.uv.x*7+time*.85+bias)*(.010+_Envelope*.012)*_Motion;
 // Independent slow currents: warm folds counter-rotate against blue/green sheets.
 float direction=a.color.r>.7?-1:1;float roll=time*.09*direction+.12*sin(time*.22+bias);
 float sr=sin(roll),cr=cos(roll);p=float3(cr*p.x-sr*p.y,sr*p.x+cr*p.y,p.z);
 float angle=time*.11+sin(time*.18+bias)*.10,s=sin(angle),c=cos(angle);p=float3(c*p.x+s*p.z,p.y,-s*p.x+c*p.z);
 v.p=TransformObjectToHClip(p);v.uv=a.uv;v.color=a.color.rgb;return v;}
 half4 Frag(V i):SV_Target {UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
 float across=i.uv.y*2-1;float edge=pow(saturate(1-across*across),.85);float ends=smoothstep(0,.12,i.uv.x)*smoothstep(0,.14,1-i.uv.x);
 float shimmer=.92+.08*sin(i.uv.x*11-_Phase*.45*_Motion);
 float crossing=pow(saturate(1-abs(i.uv.x*2-1)),3);float3 color=i.color*shimmer+float3(.04,.10,.11)*crossing+_Envelope*.04+_Activity*float3(.09,.12,.13);
 float luminance=dot(color,float3(.2126,.7152,.0722));
 color=max(0,lerp(luminance.xxx,color,1+_Activity*.65));
 color=min(color,float3(1.8,1.8,1.8));
 color=lerp(color,float3(1,1,1),_Hover*.18);
 return half4(min(color*(1.5+_Activity*.5),float3(1.8,1.8,1.8)),edge*ends*(.55+crossing*.13+_Envelope*.10)*_Visibility);}
 ENDHLSL
 }}
}
