Shader "RerunXR/VolumeComposite" { SubShader { Tags {"RenderPipeline"="UniversalPipeline"} Pass { ZWrite Off ZTest Always Cull Off Blend One OneMinusSrcAlpha
HLSLPROGRAM
#pragma target 4.5
#pragma multi_compile_instancing
#pragma vertex Vert
#pragma fragment Frag
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
#include "../Shaders/WorkspaceCircleClip.hlsl"
#include "../Shaders/SpatialRayBounds.hlsl"
float4 _VolumeTargetSize;
uint _CircleVolumeCount;
float4x4 _CircleVolumeFromWorld[64];float4 _CircleVolumes[64],_CircleVolumeAxes[64];
bool HasCircleCoverage(float2 uv)
{
    if(_CircleVolumeCount==0)return true;
    #if UNITY_REVERSED_Z
        const float nearDepth=1,farDepth=0;
    #else
        const float nearDepth=UNITY_NEAR_CLIP_VALUE,farDepth=1;
    #endif
    float3 nearWorld=ComputeWorldSpacePosition(uv,nearDepth,UNITY_MATRIX_I_VP),farWorld=ComputeWorldSpacePosition(uv,farDepth,UNITY_MATRIX_I_VP);
    float3 origin=unity_OrthoParams.w>.5?nearWorld:GetCameraPositionWS();float3 direction=normalize(farWorld-origin);
    [loop]for(uint i=0;i<_CircleVolumeCount;i++){
        float3 localOrigin=mul(_CircleVolumeFromWorld[i],float4(origin,1)).xyz,localDirection=mul((float3x3)_CircleVolumeFromWorld[i],direction);
        float2 box=RerunUnitBoxInterval(localOrigin,localDirection);float start=max(0,box.x),end=box.y;
        if(RerunCircleRayIntervalFor(origin,direction,_CircleVolumes[i],_CircleVolumeAxes[i],start,end))return true;
    }return false;
}
TEXTURE2D_X(_VolumePanelDepth);
float CompositeDepth(float2 uv){return min(LinearEyeDepth(SampleSceneDepth(uv),_ZBufferParams),SAMPLE_TEXTURE2D_X_LOD(_VolumePanelDepth,sampler_PointClamp,uv,0).r);}
half4 Frag(Varyings input):SV_Target { UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);float2 uv=input.texcoord;half4 base=SAMPLE_TEXTURE2D_X_LOD(_BlitTexture,sampler_LinearClamp,uv,0);if(base.a<=0||!HasCircleCoverage(uv))return 0;float depth=CompositeDepth(uv);float2 grid=uv*_VolumeTargetSize.xy-.5;float2 origin=(floor(grid)+.5)*_VolumeTargetSize.zw;float2 fraction=frac(grid);half4 sum=0;float total=0;[unroll]for(int y=0;y<2;y++)[unroll]for(int x=0;x<2;x++){float2 p=origin+float2(x,y)*_VolumeTargetSize.zw;float neighbor=CompositeDepth(p);float weight=(x?fraction.x:1-fraction.x)*(y?fraction.y:1-fraction.y)*exp(-abs(neighbor-depth)*40);sum+=SAMPLE_TEXTURE2D_X_LOD(_BlitTexture,sampler_LinearClamp,p,0)*weight;total+=weight;}return total>.00001?sum/total:SAMPLE_TEXTURE2D_X_LOD(_BlitTexture,sampler_LinearClamp,uv,0);}
ENDHLSL
} } }
