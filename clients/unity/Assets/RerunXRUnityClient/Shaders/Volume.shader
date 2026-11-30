Shader "RerunXR/Volume"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent" }
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            Blend One OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile_local _ VOLUME_FAST_TRANSFER
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
            #include "PinnedColormaps.hlsl"
            #include "WorkspaceCircleClip.hlsl"
            #include "SpatialRayBounds.hlsl"
            TEXTURE3D(_Density); SAMPLER(sampler_Density);
            TEXTURE2D(_VolumeTransfer);SAMPLER(sampler_VolumeTransfer);
            float4x4 _WorldFromVolume, _VolumeFromWorld;
            float4 _Dimensions, _Range, _VolumeHeightPlane;
            float _VisibleHeightFraction;
            float4 _VolumeSourceCut0,_VolumeSourceCut1,_VolumeSourceCut2;
            uint _VolumeSourceCutMask;
            TEXTURE2D_X(_VolumePanelDepth);float _VolumePanelDepthAvailable;
            float _Gamma, _OpticalDensity, _Opacity,_VolumeRenderResolution,_VolumeLowResPass;float4 _VolumeTargetSize;
            uint _Colormap, _MaximumSteps;
            struct Input { float3 position : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Output { float4 position : SV_POSITION; float3 volumePosition : TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };
            Output Vert(Input input)
            {
                UNITY_SETUP_INSTANCE_ID(input); Output output=(Output)0;
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.volumePosition=input.position;
                output.position=TransformWorldToHClip(mul(_WorldFromVolume,float4(input.position,1)).xyz);
                return output;
            }
            // Retain dot(plane,float4(position,1)) <= 0 in original normalized
            // texture space. World fit, source affine and UI flips cannot change it.
            bool IntersectSourceCut(float4 plane,float3 origin,float3 direction,inout float start,inout float end)
            {
                float height=dot(plane,float4(origin,1)),slope=dot(plane.xyz,direction);
                if(abs(slope)<1e-7){if(height>0)end=start;}
                else{float cut=-height/slope;if(slope>0)end=min(end,cut);else start=max(start,cut);}
                return end>start;
            }
            float4 Frag(Output input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                float2 uv=_VolumeLowResPass>.5?input.position.xy/_VolumeTargetSize.xy:GetNormalizedScreenSpaceUV(input.position);
                #if UNITY_REVERSED_Z
                    const float nearDepth=1,farDepth=0;
                #else
                    const float nearDepth=UNITY_NEAR_CLIP_VALUE,farDepth=1;
                #endif
                float3 nearWorld=ComputeWorldSpacePosition(uv,nearDepth,UNITY_MATRIX_I_VP);
                float3 farWorld=ComputeWorldSpacePosition(uv,farDepth,UNITY_MATRIX_I_VP);
                float3 worldOrigin=unity_OrthoParams.w>0.5?nearWorld:GetCameraPositionWS();
                float3 origin=mul(_VolumeFromWorld,float4(worldOrigin,1)).xyz;
                float3 direction=normalize(mul(_VolumeFromWorld,float4(farWorld-worldOrigin,0)).xyz);
                float2 interval=RerunUnitBoxInterval(origin,direction);
                // Draw only the exit surface. This remains correct for negative
                // determinants, shears, orthographic and inside-volume cameras.
                float3 exitPosition=origin+direction*interval.y;
                clip(0.002-distance(exitPosition,input.volumePosition));
                float start=max(0,interval.x),end=interval.y;
                float3 worldDirectionForClip=mul(_WorldFromVolume,float4(direction,0)).xyz;
                if(!RerunCircleRayInterval(worldOrigin,worldDirectionForClip,start,end))return 0;
                float sceneDepth=SampleSceneDepth(uv);
                #if UNITY_REVERSED_Z
                    bool hasDepth=sceneDepth>0;
                #else
                    bool hasDepth=sceneDepth<1;
                    sceneDepth=lerp(UNITY_NEAR_CLIP_VALUE,1,sceneDepth);
                #endif
                if(hasDepth)
                {
                    float3 hit=ComputeWorldSpacePosition(uv,sceneDepth,UNITY_MATRIX_I_VP);
                    float3 volumeHit=mul(_VolumeFromWorld,float4(hit,1)).xyz;
                    end=min(end,dot(volumeHit-origin,direction));
                }
                if(_VolumePanelDepthAvailable>.5){
                    float panelEyeDepth=SAMPLE_TEXTURE2D_X_LOD(_VolumePanelDepth,sampler_PointClamp,uv,0).r;
                    // t is measured along the normalized volume-space ray. Transform
                    // that exact direction to eye space, preserving shears and scale.
                    float eyeOrigin=-TransformWorldToView(worldOrigin).z;
                    float3 worldDirection=mul(_WorldFromVolume,float4(direction,0)).xyz;
                    float eyeSlope=-mul((float3x3)UNITY_MATRIX_V,worldDirection).z;
                    if(eyeSlope>1e-7)end=min(end,(panelEyeDepth-eyeOrigin)/eyeSlope);
                }
                if(_VisibleHeightFraction<=0)return 0;
                if(_VisibleHeightFraction<1)
                {
                    float height=dot(_VolumeHeightPlane,float4(origin,1));
                    float slope=dot(_VolumeHeightPlane.xyz,direction);
                    if(abs(slope)<1e-7){if(height>_VisibleHeightFraction)return 0;}
                    else
                    {
                        float cut=(_VisibleHeightFraction-height)/slope;
                        if(slope>0)end=min(end,cut);else start=max(start,cut);
                    }
                }
                // Explicit branches keep disabled planes from mutating inout march bounds.
                if((_VolumeSourceCutMask&1u)!=0u){if(!IntersectSourceCut(_VolumeSourceCut0,origin,direction,start,end))return 0;}
                if((_VolumeSourceCutMask&2u)!=0u){if(!IntersectSourceCut(_VolumeSourceCut1,origin,direction,start,end))return 0;}
                if((_VolumeSourceCutMask&4u)!=0u){if(!IntersectSourceCut(_VolumeSourceCut2,origin,direction,start,end))return 0;}
                float lengthInVolume=end-start;if(lengthInVolume<=0)return 0;
                uint steps=min(max((uint)ceil(lengthInVolume*length(direction*_Dimensions.xyz)),1u),min(_MaximumSteps,128u));
                float stepSize=lengthInVolume/steps;
                // Deterministic midpoint samples avoid screen-locked speckle at bounded quality.
                const float phase=0.5;
                float3 halfTexel=0.5/_Dimensions.xyz;
                float transmittance=1;float3 accumulated=0;
                [loop]for(uint step=0;step<steps;step++)
                {
                    if(transmittance<0.1)break;
                    float3 position=clamp(origin+direction*(start+(step+phase)*stepSize),halfTexel,1-halfTexel);
                    float raw=SAMPLE_TEXTURE3D_LOD(_Density,sampler_Density,position,0).r;
                    // Original pinned source comparisons precede normalization.
                    // NaN cannot contribute, signed/nonfinite raw wire is retained.
                    if(!(raw>=_Range.x&&raw<=_Range.y))continue;
                    float normalized=(raw-_Range.x)/(_Range.y-_Range.x);
                    // Preserve exact bin boundaries for the pinned default.
                    // Approximate pow(x,1) can cross a categorical palette edge.
                    float density=_Gamma==1?normalized:pow(normalized,_Gamma);
                    if(density>0)
                    {
                        #if defined(VOLUME_FAST_TRANSFER)
                        float4 color=SAMPLE_TEXTURE2D_LOD(_VolumeTransfer,sampler_VolumeTransfer,float2((saturate(density)*4095+.5)/4096,(_Colormap+.5)/10.0),0);
                        #else
                        float4 color=colormap_linear(_Colormap,density);
                        #endif
                        float alpha=1-exp(-_OpticalDensity*color.a*density*stepSize);
                        accumulated+=transmittance*alpha*color.rgb;
                        transmittance*=1-alpha;
                    }
                }
                return float4(accumulated,1-transmittance)*_Opacity;
            }
            ENDHLSL
        }
    }
}
