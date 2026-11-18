Shader "RerunXR/UiPointerReticle"
{
    Properties
    {
        _Color("Tint", Color) = (.28, .86, 1, 1)
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Overlay" }
        Pass
        {
            Tags { "LightMode" = "RerunUiPointerReticle" }
            Cull Off
            ZTest Always
            ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
            CBUFFER_END

            struct Attributes
            {
                float3 position : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.position = TransformObjectToHClip(input.position);
                output.uv = input.uv;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float radius = length(input.uv * 2 - 1);
                float edge = max(fwidth(radius) * .5, .001);
                float ringDistance = abs(radius - .67);
                float outline = max(1 - smoothstep(.23 - edge, .23 + edge, ringDistance),
                                    1 - smoothstep(.23 - edge, .23 + edge, radius));
                float mark = max(1 - smoothstep(.10 - edge, .10 + edge, ringDistance),
                                 1 - smoothstep(.12 - edge, .12 + edge, radius));
                return half4(lerp(half3(.015, .022, .035), _Color.rgb, mark), outline);
            }
            ENDHLSL
        }
    }
}
