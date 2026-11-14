Shader "RerunXR/Instances"
{
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            ZWrite On
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma instancing_options maxcount:256
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "WorkspaceCircleClip.hlsl"
            UNITY_INSTANCING_BUFFER_START(Style)
                UNITY_DEFINE_INSTANCED_PROP(float4, _InstanceColor)
                UNITY_DEFINE_INSTANCED_PROP(float, _CapsuleRatio)
            UNITY_INSTANCING_BUFFER_END(Style)
            float _Opacity,_CapsuleDimensions;
            struct Input { float3 position : POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Output { float4 position : SV_POSITION; float3 normal : TEXCOORD0; float4 color : COLOR0; float3 world : TEXCOORD1; UNITY_VERTEX_OUTPUT_STEREO };
            Output Vert(Input input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Output o = (Output)0; UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                if(_CapsuleDimensions!=0)input.position.z+=input.uv.x*UNITY_ACCESS_INSTANCED_PROP(Style,_CapsuleRatio);
                o.world=TransformObjectToWorld(input.position);
                o.position = TransformWorldToHClip(o.world);
                o.normal = TransformObjectToWorldNormal(input.normal);
                o.color = UNITY_ACCESS_INSTANCED_PROP(Style, _InstanceColor);
                return o;
            }
            float4 Frag(Output input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                RerunClipCircle(input.world);
                float illumination = .65 + .35 * abs(dot(normalize(input.normal), normalize(float3(.4,.7,.6))));
                return float4(input.color.rgb * illumination, input.color.a * _Opacity);
            }
            ENDHLSL
        }
    }
}
