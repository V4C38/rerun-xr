Shader "RerunXR/WorkspaceGradient" {
Properties { _Bottom("Bottom",Color)=(.051,.051,.051,1) _Top("Top",Color)=(.165,.165,.165,1) _Opacity("Opacity",Float)=1 }
SubShader { Tags {"Queue"="Background" "RenderPipeline"="UniversalPipeline"} Pass {Cull Front ZWrite Off ZTest LEqual Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
HLSLPROGRAM
#pragma vertex Vert
#pragma fragment Frag
#pragma multi_compile_instancing
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
float4 _Bottom,_Top;float _Opacity;
float _StoreReelSkyStrength, _StoreReelSkyTime;
struct A {float3 position:POSITION;UNITY_VERTEX_INPUT_INSTANCE_ID};struct V {float4 position:SV_POSITION;float3 direction:TEXCOORD0;UNITY_VERTEX_OUTPUT_STEREO};
V Vert(A a){V v;UNITY_SETUP_INSTANCE_ID(a);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(v);v.position=TransformObjectToHClip(a.position);v.direction=a.position;return v;}
float SoftGlow(float2 uv, float2 center, float radius)
{
    float2 delta = (uv - center) * float2(1.5, 1);
    return exp(-dot(delta, delta) / (radius * radius));
}

float3 StoreReelSky(float3 baseColor, float2 uv)
{
    float phase = _StoreReelSkyTime * .19;
    float wave = sin(phase) * .055;
    float3 color = baseColor;
    color = lerp(color, float3(.34, .52, .70), .41 * SoftGlow(uv, float2(.19 + wave, .66), .42));
    color = lerp(color, float3(.56, .36, .61), .39 * SoftGlow(uv, float2(.85, .76 - wave), .41));
    color = lerp(color, float3(.73, .47, .32), .29 * SoftGlow(uv, float2(.79 - wave, .17), .34));
    for (int i = 0; i < 12; ++i)
    {
        float index = float(i);
        float2 anchor = float2(frac(.13 + index * .618), frac(.23 + index * .427));
        float2 drift = .048 * float2(sin(phase + index * 1.7), cos(phase * .75 + index * 2.4));
        float radius = .065 + .047 * frac(index * .732);
        float3 tint = lerp(float3(.53, .70, .87), float3(.84, .53, .69), frac(index * .393));
        color = lerp(color, tint, .17 * SoftGlow(uv, anchor + drift, radius));
    }
    return color;
}

float4 Frag(V v):SV_Target
{
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);
    float t = smoothstep(-.6, .8, normalize(v.direction).y);
    float3 color = LinearToSRGB(lerp(_Bottom.rgb, _Top.rgb, t));
    if (_StoreReelSkyStrength > 0)
        color = lerp(color, StoreReelSky(color, GetNormalizedScreenSpaceUV(v.position)), _StoreReelSkyStrength);
    float noise = frac(52.9829189 * frac(dot(v.position.xy, float2(.06711056, .00583715)))) - .5;
    return float4(SRGBToLinear(saturate(color + noise / 255.0)), _Opacity);
}
ENDHLSL
}}}
