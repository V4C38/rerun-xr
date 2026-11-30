Shader "RerunXR/NativeLaserProbeOccluder"
{
    Properties {
        _Color("Linear color", Vector) = (0.12, 0.04, 0.02, 1)
        _ZTestMode("Depth test", Float) = 4
        _ZWriteMode("Depth write", Float) = 1
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Tags { "LightMode"="UniversalForward" }
            ZTest [_ZTestMode] ZWrite [_ZWriteMode] Cull Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            float4 _Color;
            struct A { float3 p:POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V { float4 p:SV_POSITION; UNITY_VERTEX_OUTPUT_STEREO };
            V Vert(A a) { V v; UNITY_SETUP_INSTANCE_ID(a); UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(v); v.p=TransformObjectToHClip(a.p); return v; }
            float4 Frag(V v):SV_Target { UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v); return _Color; }
            ENDHLSL
        }
    }
}
