Shader "RerunXR/AssistantOrbCore" {
 Properties { _Envelope("Voice envelope",Range(0,1))=0 _Activity("Activity",Range(0,1))=0 _Hover("Hover",Range(0,1))=0 _Visibility("Visibility",Range(0,1))=1 _Motion("Motion",Range(0,1))=1 _Phase("Deterministic presentation phase",Float)=0 }
 SubShader { Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent+25" }
 Pass { Name "NarratorOrb" Tags { "LightMode"="NarratorOrb" } ZWrite Off ZTest Always Cull Back Blend SrcAlpha OneMinusSrcAlpha
 HLSLPROGRAM
 #pragma vertex Vert
 #pragma fragment Frag
 #pragma multi_compile_instancing
 #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
 CBUFFER_START(UnityPerMaterial)
 float _Envelope,_Activity,_Hover,_Visibility,_Motion,_Phase;
 CBUFFER_END
 struct A {float3 p:POSITION;float3 n:NORMAL;half4 color:COLOR;UNITY_VERTEX_INPUT_INSTANCE_ID};
 struct V {float4 p:SV_POSITION;float3 n:TEXCOORD0;float3 world:TEXCOORD1;float3 local:TEXCOORD2;float layer:TEXCOORD3;UNITY_VERTEX_OUTPUT_STEREO};
 V Vert(A a) {V v;UNITY_SETUP_INSTANCE_ID(a);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(v);
 float time=_Phase*_Motion;float ripple=(sin(a.p.x*14+time*1.3)*cos(a.p.z*12-time*.7)*(.008+_Envelope*.027))*_Motion;
 float3 p=(a.p+a.n*ripple)*(1+.025*sin(time*.75)*_Motion);
 float roll=-time*.055,sr=sin(roll),cr=cos(roll);p=float3(cr*p.x-sr*p.y,sr*p.x+cr*p.y,p.z);
 float angle=-time*.09,s=sin(angle),c=cos(angle);p=float3(c*p.x+s*p.z,p.y,-s*p.x+c*p.z);
 v.p=TransformObjectToHClip(p);v.n=TransformObjectToWorldNormal(normalize(p));v.world=TransformObjectToWorld(p);v.local=p;v.layer=a.color.a;return v;}
 half4 Frag(V i):SV_Target {UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
 float time=_Phase*_Motion;float3 n=normalize(i.n),v=normalize(GetCameraPositionWS()-i.world);
 float flow=sin(i.local.x*11+i.local.y*7+sin(i.local.z*12-time*.4)*1.3+time*.3);
 float warm=smoothstep(.65,1,sin(i.local.z*12-i.local.y*8-time*.2));
 float facing=saturate(dot(n,v)),center=pow(facing,3);
 float3 mist=lerp(float3(.10,.36,.70),float3(.17,.66,.57),smoothstep(-.8,.8,flow));mist=lerp(mist,float3(.82,.67,.32),warm*.35);
 float3 crossing=float3(.08,.70,.85)+float3(.17,.17,.17)*center;
 float3 color=lerp(mist,crossing,i.layer)+_Envelope*float3(.03,.06,.05)+_Activity*float3(.10,.15,.16);
 float opacity=lerp((.055+.19*pow(facing,1.4))*(.8+.2*flow),.94*pow(facing,.7),i.layer);
 color=color*(1.7+_Activity*.55)+float3(.06,.14,.17)*center;
 float luminance=dot(color,float3(.2126,.7152,.0722));
 color=max(0,lerp(luminance.xxx,color,1+_Activity*.65));
 color=min(color,float3(1.8,1.8,1.8));
 color=lerp(color,float3(1,1,1),_Hover*.18);
 return half4(color,opacity*_Visibility);}
 ENDHLSL
 }}
}
