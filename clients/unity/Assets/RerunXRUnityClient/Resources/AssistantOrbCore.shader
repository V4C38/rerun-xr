Shader "RerunXR/AssistantOrbCore" {
 Properties { _Envelope("Voice envelope",Range(0,1))=0 _Activity("Activity",Range(0,1))=0 _Visibility("Visibility",Range(0,1))=1 _Motion("Motion",Range(0,1))=1 _Phase("Deterministic presentation phase",Float)=0 }
 SubShader { Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent+25" }
 Pass { Name "NarratorOrb" Tags { "LightMode"="NarratorOrb" } ZWrite Off ZTest Always Cull Back Blend SrcAlpha OneMinusSrcAlpha
 HLSLPROGRAM
 #pragma vertex Vert
 #pragma fragment Frag
 #pragma multi_compile_instancing
 #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
 CBUFFER_START(UnityPerMaterial)
 float _Envelope,_Activity,_Visibility,_Motion,_Phase;
 CBUFFER_END
 struct A {float3 p:POSITION;float3 n:NORMAL;UNITY_VERTEX_INPUT_INSTANCE_ID};
 struct V {float4 p:SV_POSITION;float3 n:TEXCOORD0;float3 world:TEXCOORD1;float3 local:TEXCOORD2;UNITY_VERTEX_OUTPUT_STEREO};
 V Vert(A a) {V v;UNITY_SETUP_INSTANCE_ID(a);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(v);
 float time=_Phase*_Motion;float ripple=(sin(a.p.x*14+time*1.3)*cos(a.p.z*12-time*.7)*(.008+_Envelope*.027))*_Motion;
 float3 p=a.p+a.n*ripple;float angle=time*.2,s=sin(angle),c=cos(angle);p=float3(c*p.x+s*p.z,p.y,-s*p.x+c*p.z);
 v.p=TransformObjectToHClip(p);v.n=TransformObjectToWorldNormal(normalize(p));v.world=TransformObjectToWorld(p);v.local=p;return v;}
 half4 Frag(V i):SV_Target {UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
 float time=_Phase*_Motion;float3 n=normalize(i.n),v=normalize(GetCameraPositionWS()-i.world);
 float flow=sin(i.local.x*11+i.local.y*7+sin(i.local.z*12-time*.4)*1.3+time*.3);
 float warm=smoothstep(.65,1,sin(i.local.z*12-i.local.y*8-time*.2));
 float3 color=lerp(float3(.06,.38,.94),float3(.22,.88,.68),smoothstep(-.8,.8,flow));color=lerp(color,float3(1,.70,.24),warm*.78);
 float facing=saturate(dot(n,v)),center=pow(facing,3),light=.68+.32*saturate(dot(n,normalize(float3(-.5,.7,-.4))));
 color=color*light+float3(.06,.15,.18)*center+_Envelope*float3(.06,.12,.10)+_Activity*.04;
 return half4(color,(.68+.28*center)*_Visibility);}
 ENDHLSL
 }}
}
