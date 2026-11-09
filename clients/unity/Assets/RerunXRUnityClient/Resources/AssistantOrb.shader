Shader "RerunXR/AssistantOrb" {
 Properties { _Envelope("Voice envelope",Range(0,1))=0 _Activity("Activity",Range(0,1))=0 _Visibility("Visibility",Range(0,1))=1 _Motion("Motion",Range(0,1))=1 }
 SubShader { Tags { "RenderType"="Transparent" "Queue"="Transparent+25" } Blend SrcAlpha OneMinusSrcAlpha ZWrite Off ZTest Always
 Pass { HLSLPROGRAM
 #pragma vertex vert
 #pragma fragment frag
 #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
 struct Attributes {float4 positionOS:POSITION;float3 normalOS:NORMAL;UNITY_VERTEX_INPUT_INSTANCE_ID};
 struct Varyings {float4 positionCS:SV_POSITION;float3 normalWS:TEXCOORD0;float3 positionWS:TEXCOORD1;float3 local:TEXCOORD2;UNITY_VERTEX_OUTPUT_STEREO};
 float _Envelope,_Activity,_Visibility,_Motion;
 Varyings vert(Attributes input){Varyings o;UNITY_SETUP_INSTANCE_ID(input);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);float3 p=input.positionOS.xyz;float ripple=sin(p.y*12+_Time.y*2)*sin(p.x*10-_Time.y)*.025*_Envelope;p+=input.normalOS*ripple;o.positionCS=TransformObjectToHClip(p);o.normalWS=TransformObjectToWorldNormal(input.normalOS);o.positionWS=TransformObjectToWorld(p);o.local=p;return o;}
 half4 frag(Varyings i):SV_Target {UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);float3 n=normalize(i.normalWS),v=normalize(GetCameraPositionWS()-i.positionWS);float t=_Time.y*(.3+_Activity*.25)*_Motion;float stripe=sin(i.local.y*9+i.local.x*5+sin(i.local.z*8+t)*1.2+t);float3 blue=float3(.08,.43,.88),green=float3(.48,.84,.63),gold=float3(.96,.72,.32);float3 c=lerp(blue,green,smoothstep(-.9,.7,stripe));c=lerp(c,gold,smoothstep(.55,1,sin(i.local.x*7-i.local.z*6-t)));float rim=pow(1-saturate(dot(n,v)),2);float light=.48+.48*saturate(dot(n,normalize(float3(-.4,.7,-.6))));return half4(c*light+rim*.25+_Envelope*.1,.92*_Visibility);}
 ENDHLSL }
 }
}
