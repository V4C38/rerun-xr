// Rim shading follows WebXRHandStyle.ts, copyright (c) 2026 spectacles-dimensional-os contributors. MIT.
Shader "RerunXR/TrackedHand"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Overlay+101" "RenderType" = "Transparent" }
        Cull Back

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        float _TrackedHandOpacity;
        float3 _TrackedWristPosition;
        float3 _TrackedWristForward;

        struct Attributes
        {
            float4 position : POSITION;
            float3 normal : NORMAL;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 position : SV_POSITION;
            float3 positionWS : TEXCOORD0;
            float3 normalWS : TEXCOORD1;
            UNITY_VERTEX_OUTPUT_STEREO
        };

        Varyings Vert(Attributes input)
        {
            Varyings output;
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
            output.positionWS = TransformObjectToWorld(input.position.xyz);
            output.position = TransformWorldToHClip(output.positionWS);
            output.normalWS = TransformObjectToWorldNormal(input.normal);
            return output;
        }

        half4 Clear(Varyings input) : SV_Target
        {
            float wristDistance = dot(input.positionWS - _TrackedWristPosition, _TrackedWristForward);
            clip(wristDistance + .06);
            return 0;
        }

        half4 Silhouette(Varyings input) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            // Matches the WebXR reference's soft rims and almost-clear centers.
            float facing = abs(dot(normalize(input.normalWS), GetWorldSpaceNormalizeViewDir(input.positionWS)));
            float edge = pow(1 - saturate(facing), 3.2);
            float wristDistance = dot(input.positionWS - _TrackedWristPosition, _TrackedWristForward);
            float wristFade = smoothstep(-.06, -.035, wristDistance);
            return half4(1, 1, 1, _TrackedHandOpacity * wristFade * .85 * (.012 + edge * .988));
        }
        ENDHLSL

        Pass
        {
            Tags { "LightMode" = "RerunHandDepth" }
            ZTest LEqual
            ZWrite On
            ColorMask 0
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Clear
            #pragma multi_compile_instancing
            ENDHLSL
        }

        Pass
        {
            Tags { "LightMode" = "RerunHandSilhouette" }
            ZTest Equal
            ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Silhouette
            #pragma multi_compile_instancing
            ENDHLSL
        }
    }
}
