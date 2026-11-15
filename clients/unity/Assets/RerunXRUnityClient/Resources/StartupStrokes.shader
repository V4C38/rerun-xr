Shader "RerunXR/StartupStrokes" {
Properties {_Seed("Stroke variant",Float)=0 _TimeProgress("Progress",Float)=1 _Opacity("Opacity",Float)=1 _BlurStrength("Background diffusion",Float)=1}
SubShader {Tags {"Queue"="Overlay-1" "RenderPipeline"="UniversalPipeline"} Pass {ZTest Always ZWrite Off Cull Off Blend One OneMinusSrcAlpha
HLSLPROGRAM
#pragma target 4.5
#pragma vertex Vert
#pragma fragment Frag
#pragma multi_compile_instancing
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "NarrativeStrokeField.hlsl"
#include "../Shaders/SpatialRayBounds.hlsl"
TEXTURE2D_X(_NarrativeSceneColor);SAMPLER(sampler_NarrativeSceneColor);float4 _NarrativeSceneColor_TexelSize;
float _Seed,_TimeProgress,_Opacity,_BlurStrength;
struct A{float3 position:POSITION;UNITY_VERTEX_INPUT_INSTANCE_ID};
struct V{float4 position:SV_POSITION;float3 local:TEXCOORD0;float3 world:TEXCOORD1;UNITY_VERTEX_OUTPUT_STEREO};
V Vert(A input){V output;UNITY_SETUP_INSTANCE_ID(input);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);output.position=TransformObjectToHClip(input.position);output.local=input.position;output.world=TransformObjectToWorld(input.position);return output;}
float4 Scene(float2 uv,float lod){return SAMPLE_TEXTURE2D_X_LOD(_NarrativeSceneColor,sampler_NarrativeSceneColor,UnityStereoTransformScreenSpaceTex(saturate(uv)),lod);}
float4 Frag(V input):SV_Target
{
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    float2 uv=GetNormalizedScreenSpaceUV(input.position);
    // Reconstruct the ray from this finite rasterized surface rather than the
    // far clip plane. XR projections may use an infinite far plane, where
    // inverse-VP unprojection divides by zero and discards the entire cloud.
    float3 eye=GetCameraPositionWS();
    float3 forward=-UNITY_MATRIX_V[2].xyz;
    bool orthographic=unity_OrthoParams.w>.5;
    float3 worldDirection=orthographic?forward:input.world-eye;
    float3 worldOrigin=orthographic?input.world-forward*dot(input.world-eye,forward):eye;
    float3 origin=TransformWorldToObject(worldOrigin);
    float3 direction=normalize(orthographic?mul((float3x3)unity_WorldToObject,forward):input.local-origin);
    float2 interval=RerunUnitBoxInterval(origin,direction);float start=max(0,interval.x),end=interval.y;
    // One exit surface also works for reflected transforms and cameras inside the bounds.
    clip(.002-distance(origin+direction*end,input.local));
    if(end<=start||_Opacity<=0)return 0;
    const int Samples=12;float step=(end-start)/Samples,worldStep=length(mul((float3x3)unity_ObjectToWorld,direction))*step;
    float optical=0;float3 tint=0;
    [unroll]for(int i=0;i<Samples;i++){
        float3 position=origin+direction*(start+(i+.5)*step);float3 color;float density;
        NarrativeCloudField(position,_Seed,_TimeProgress,color,density);
        float weight=density*worldStep;optical+=weight;tint+=color*weight;
    }
    optical*=_Opacity;float alpha=1-exp(-35*optical);if(alpha<=0)return 0;
    tint/=max(1e-8,optical/max(_Opacity,1e-8));
    // Physical thickness drives a continuous diffusion radius; no screen jitter,
    // layer switching or detached refraction silhouette.
    float eyeDepth=max(.05,-TransformWorldToView(TransformObjectToWorld(input.local)).z);
    float focal=abs(UNITY_MATRIX_P._m11)*_ScaledScreenParams.y*.5;
    float sigma=optical*focal/eyeDepth*_BlurStrength;
    float maxLod=max(0,floor(log2(max(_NarrativeSceneColor_TexelSize.z,_NarrativeSceneColor_TexelSize.w))));
    float lod=clamp(log2(max(1,sigma)),0,maxLod);float2 d=_NarrativeSceneColor_TexelSize.xy*sigma*.25;
    float4 blurred=Scene(uv,lod)*4;
    blurred+=2*(Scene(uv+float2(d.x,0),lod)+Scene(uv-float2(d.x,0),lod)+Scene(uv+float2(0,d.y),lod)+Scene(uv-float2(0,d.y),lod));
    blurred+=Scene(uv+d,lod)+Scene(uv-d,lod)+Scene(uv+float2(d.x,-d.y),lod)+Scene(uv+float2(-d.x,d.y),lod);blurred/=16;
    return float4(lerp(blurred.rgb,tint,.32)*alpha,alpha);
}
ENDHLSL
} } }
