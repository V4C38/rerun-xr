Shader "RerunXR/NarrativeInk" {
Properties {_Opacity("Opacity",Float)=1 _Seed("Stroke variant",Float)=0 _TimeProgress("Progress",Float)=1}
SubShader {Tags {"Queue"="Overlay-1" "RenderPipeline"="UniversalPipeline"}
Pass {ZTest Always ZWrite Off Cull Off Blend One Zero
HLSLPROGRAM
#pragma target 3.5
#pragma vertex Vert
#pragma fragment Frag
#pragma multi_compile_instancing
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
TEXTURE2D_X(_NarrativeSceneColor);SAMPLER(sampler_NarrativeSceneColor);float4 _NarrativeSceneColor_TexelSize;
float4 SampleNarrativeScene(float2 uv,float lod){return SAMPLE_TEXTURE2D_X_LOD(_NarrativeSceneColor,sampler_NarrativeSceneColor,UnityStereoTransformScreenSpaceTex(saturate(uv)),lod);}
#include "NarrativeStrokeField.hlsl"
float _Opacity,_Seed,_TimeProgress;
struct A {float3 p:POSITION;float2 uv:TEXCOORD0;UNITY_VERTEX_INPUT_INSTANCE_ID};
struct V {float4 p:SV_POSITION;float2 uv:TEXCOORD0;UNITY_VERTEX_OUTPUT_STEREO};
V Vert(A a) {V v;UNITY_SETUP_INSTANCE_ID(a);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(v);v.p=TransformObjectToHClip(a.p);v.uv=a.uv;return v;}
float4 Frag(V v):SV_Target {
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);
    float2 p=v.uv*2-1;
    float3 strokeColor;float amount,edge;NarrativeStrokeField(v.uv,_Seed,_TimeProgress,strokeColor,amount,edge);
    float thickness=saturate(amount*.352*edge);
    float2 uv=GetNormalizedScreenSpaceUV(v.p);
    // Optical blur follows only the existing stroke density; no additional backing silhouette.
    uv+=float2(sin(p.y*3),sin(p.x*3))*.0015*thickness;
    float2 d=max(_NarrativeSceneColor_TexelSize.xy,rcp(_ScaledScreenParams.xy))*18*thickness*_Opacity;
    float lod=min(7.25,sqrt(thickness*_Opacity)*10);
    float4 color=SampleNarrativeScene(uv,lod)*4;
    color+=2*(SampleNarrativeScene(uv+float2(d.x,0),lod)+SampleNarrativeScene(uv-float2(d.x,0),lod)+SampleNarrativeScene(uv+float2(0,d.y),lod)+SampleNarrativeScene(uv-float2(0,d.y),lod));
    color+=SampleNarrativeScene(uv+d,lod)+SampleNarrativeScene(uv-d,lod)+SampleNarrativeScene(uv+float2(d.x,-d.y),lod)+SampleNarrativeScene(uv+float2(-d.x,d.y),lod);
    float shadow=.12*exp(-pow(p.x/.8,4)-pow(p.y/.38,2))*smoothstep(0,.12,thickness);
    clip(thickness-.0001);
    color/=16;color.rgb*=1-shadow;
    return lerp(SampleNarrativeScene(GetNormalizedScreenSpaceUV(v.p),0),color,_Opacity);
}
ENDHLSL
}}}
