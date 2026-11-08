Shader "RerunXR/TutorialSilhouette"{Properties{_MainTex("Texture",2D)="white"{} _LeftMask("Left mask",2D)="black"{} _RightMask("Right mask",2D)="black"{} _Progress("Draw progress",Float)=0 _Accent("Accent",Color)=(.77647,.64314,1,1) _Center("Center",Vector)=(.5,.5,0,0)}SubShader{Tags{"Queue"="Overlay+215" "RenderPipeline"="UniversalPipeline"}Pass{ZTest Always ZWrite Off Cull Off Blend SrcAlpha OneMinusSrcAlpha
HLSLPROGRAM
#pragma vertex Vert
#pragma fragment Frag
#pragma multi_compile_instancing
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
TEXTURE2D(_LeftMask);SAMPLER(sampler_LeftMask);TEXTURE2D(_RightMask);SAMPLER(sampler_RightMask);float4 _Accent,_Center,_StrokeUV;float _Progress;
struct A{float3 p:POSITION;UNITY_VERTEX_INPUT_INSTANCE_ID};struct V{float4 p:SV_POSITION;UNITY_VERTEX_OUTPUT_STEREO};V Vert(A a){V v;UNITY_SETUP_INSTANCE_ID(a);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(v);v.p=TransformObjectToHClip(a.p);return v;}
float Mask(float2 uv){
#if defined(UNITY_STEREO_INSTANCING_ENABLED) || defined(UNITY_STEREO_MULTIVIEW_ENABLED)
if(unity_StereoEyeIndex==1)return SAMPLE_TEXTURE2D(_RightMask,sampler_RightMask,uv).r;
#endif
return SAMPLE_TEXTURE2D(_LeftMask,sampler_LeftMask,uv).r;}
float4 Frag(V v):SV_Target{UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);float2 uv=GetNormalizedScreenSpaceUV(v.p);float inner=Mask(uv),outer=inner;for(int i=0;i<12;i++){float a=i*6.283185/12;outer=max(outer,Mask(uv+float2(cos(a),sin(a))*_StrokeUV.xy));}float2 delta=uv-_Center.xy;float angle=frac((atan2(delta.x,delta.y)+.785398)/6.283185);float reveal=1-smoothstep(_Progress-.02,_Progress+.01,angle);return float4(_Accent.rgb,saturate(outer-inner)*reveal*smoothstep(0,.08,_Progress));}
ENDHLSL
}}}
