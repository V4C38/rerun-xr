Shader "RerunXR/ResearchVehicle" {
Properties { _BaseMap("Base colour",2D)="white"{} _NormalMap("Normal",2D)="bump"{} _MetallicRoughnessMap("Metallic roughness",2D)="white"{} _BaseColor("Colour",Color)=(1,1,1,1) _Metallic("Metallic",Range(0,1))=0 _Roughness("Roughness",Range(.04,1))=.5 _Opacity("Reveal",Range(0,1))=1 _Cull("Cull",Float)=2 _ZWrite("Depth write",Float)=1 [HideInInspector]_HasAlbedo("Albedo map",Float)=0 [HideInInspector]_HasNormal("Normal map",Float)=0 [HideInInspector]_HasMetallicRoughness("Material map",Float)=0 }
SubShader { Tags {"RenderPipeline"="UniversalPipeline" "Queue"="AlphaTest"} Pass { Cull [_Cull] ZWrite [_ZWrite] Blend SrcAlpha OneMinusSrcAlpha
HLSLPROGRAM
#pragma vertex Vert
#pragma fragment Frag
#pragma multi_compile_instancing
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
TEXTURE2D(_BaseMap);SAMPLER(sampler_BaseMap);TEXTURE2D(_NormalMap);SAMPLER(sampler_NormalMap);TEXTURE2D(_MetallicRoughnessMap);SAMPLER(sampler_MetallicRoughnessMap);
CBUFFER_START(UnityPerMaterial)
float4 _BaseColor;float _Metallic,_Roughness,_Opacity,_HasAlbedo,_HasNormal,_HasMetallicRoughness;
CBUFFER_END
struct A{float3 position:POSITION;float3 normal:NORMAL;float4 tangent:TANGENT;float2 uv:TEXCOORD0;UNITY_VERTEX_INPUT_INSTANCE_ID};
struct V{float4 position:SV_POSITION;float3 world:TEXCOORD0;float3 normal:TEXCOORD1;float4 tangent:TEXCOORD2;float2 uv:TEXCOORD3;UNITY_VERTEX_OUTPUT_STEREO};
V Vert(A a){V v;UNITY_SETUP_INSTANCE_ID(a);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(v);v.position=TransformObjectToHClip(a.position);v.world=TransformObjectToWorld(a.position);v.normal=TransformObjectToWorldNormal(a.normal);v.tangent=float4(TransformObjectToWorldDir(a.tangent.xyz),a.tangent.w*GetOddNegativeScale());v.uv=a.uv;return v;}
float3 LightBRDF(float3 n,float3 v,float3 l,float3 base,float metallic,float rough,float3 energy){float3 h=normalize(v+l);float nl=saturate(dot(n,l)),nv=max(.001,saturate(dot(n,v))),nh=saturate(dot(n,h)),vh=saturate(dot(v,h));float alpha=max(.002,rough*rough),a2=alpha*alpha;float d=a2/max(.00001,PI*pow(nh*nh*(a2-1)+1,2));float k=pow(rough+1,2)/8;float g=nv/(nv*(1-k)+k)*nl/(nl*(1-k)+k);float3 f=lerp(.04.xxx,base,metallic)+(1-lerp(.04.xxx,base,metallic))*pow(1-vh,5);return ((1-f)*(1-metallic)*base/PI+d*g*f/max(.001,4*nv*nl))*energy*nl;}
float4 Frag(V i):SV_Target{UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);clip(_Opacity-.001);float3 base=_BaseColor.rgb;
if(_HasAlbedo>.5){
base*=SAMPLE_TEXTURE2D(_BaseMap,sampler_BaseMap,i.uv).rgb;
}
float3 n=normalize(i.normal),v=normalize(GetCameraPositionWS()-i.world);float rough=max(.045,_Roughness),metallic=_Metallic;
if(_HasNormal>.5){
float3 tangent=normalize(i.tangent.xyz),bitangent=cross(n,tangent)*i.tangent.w;float3 sampleNormal=SAMPLE_TEXTURE2D(_NormalMap,sampler_NormalMap,i.uv).xyz*2-1;n=normalize(tangent*sampleNormal.x+bitangent*sampleNormal.y+n*sampleNormal.z);
}
if(_HasMetallicRoughness>.5){
float4 mr=SAMPLE_TEXTURE2D(_MetallicRoughnessMap,sampler_MetallicRoughnessMap,i.uv);rough=max(.045,rough*mr.g);metallic*=mr.b;
}
// Fixed studio illumination follows the display model rather than the recorded scene.
float3 color=base*(.16+.14*saturate(n.y))*(1-metallic*.6);
color+=LightBRDF(n,v,normalize(float3(-.6,.8,-.5)),base,metallic,rough,float3(3.5,3.35,3.2));color+=LightBRDF(n,v,normalize(float3(.7,.4,.5)),base,metallic,rough,float3(1.3,1.45,1.65));
float3 reflection=reflect(-v,n);float strip=pow(saturate(1-abs(reflection.y-.35)),lerp(5,35,1-rough));float3 f0=lerp(.04.xxx,base,metallic);color+=f0*strip*.8;return float4(color,_BaseColor.a*_Opacity);}
ENDHLSL
}}}
