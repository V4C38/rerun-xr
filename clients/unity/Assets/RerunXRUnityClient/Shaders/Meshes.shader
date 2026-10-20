Shader "RerunXR/Meshes"
{
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Cull Off
            AlphaToMask On
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
            ByteAddressBuffer _Mesh;
            float4x4 _Scene;
            float _Opacity;
            struct Input { uint vertex : SV_VertexID; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Output { float4 position : SV_POSITION; float4 color : COLOR0; UNITY_VERTEX_OUTPUT_STEREO };
            Output Vert(Input input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Output o = (Output)0; UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                uint count = _Mesh.Load(0);
                uint index = _Mesh.Load(8 + count * 16 + input.vertex * 4);
                float3 p = asfloat(_Mesh.Load3(8 + index * 12));
                o.position = TransformWorldToHClip(mul(_Scene, float4(p,1)).xyz);
                uint rgba = _Mesh.Load(8 + count * 12 + index * 4);
                o.color = float4(rgba & 255,(rgba>>8)&255,(rgba>>16)&255,rgba>>24)/255.;
                o.color.rgb = SRGBToLinear(o.color.rgb);
                return o;
            }
            float4 Frag(Output input) : SV_Target { UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input); return float4(input.color.rgb,input.color.a*_Opacity); }
            ENDHLSL
        }
    }
}
