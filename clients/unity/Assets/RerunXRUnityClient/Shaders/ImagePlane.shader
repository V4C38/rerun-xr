Shader "RerunXR/ImagePlane"
{
    Properties
    {
        _MainTex ("Image", 2D) = "black" {}
        _Opacity ("Opacity", Float) = 1
        [Toggle] _ZWrite ("Write depth", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Cull Off
            ZWrite [_ZWrite]
            ZTest LEqual
            Blend One OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "ImageSampling.hlsl"
            #include "WorkspaceCircleClip.hlsl"
            uint _Filter,_MinFilter;
            float _Opacity;
            struct Input { float4 vertex : POSITION; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Output { float4 position : SV_POSITION; float2 uv : TEXCOORD0; float3 world : TEXCOORD1; UNITY_VERTEX_OUTPUT_STEREO };
            Output Vert(Input input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Output o = (Output)0;
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.world=TransformObjectToWorld(input.vertex.xyz);
                o.position = TransformWorldToHClip(o.world);
                o.uv = input.uv;
                return o;
            }
            float4 Frag(Output input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                RerunClipCircle(input.world);
                float4 color=FilteredImage(input.uv,_Filter,_MinFilter)*saturate(_Opacity);
                clip(color.a-.000001);
                return color;
            }
            ENDHLSL
        }
    }
}
