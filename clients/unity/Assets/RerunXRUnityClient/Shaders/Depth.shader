Shader "RerunXR/Depth"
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
            #pragma multi_compile_local _ RERUN_DEPTH_INTERPOLATION
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
            #define UNITY_INDIRECT_DRAW_ARGS IndirectDrawArgs
            #include "UnityIndirect.cginc"
            #include "DepthProjection.hlsl"
            #ifdef RERUN_DEPTH_INTERPOLATION
            #include "DepthInterpolation.hlsl"
            #endif
            #include "PinnedColormaps.hlsl"
            #include "WorkspaceCircleClip.hlsl"
            float4x4 _Scene;
            float4 _DepthRange;
            float _Opacity, _Fill, _Registered;
            uint _Colormap, _Samples;
            TEXTURE2D(_Color);
            SAMPLER(sampler_Color);
            struct Input { uint vertex : SV_VertexID; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Output { float4 position : SV_POSITION; float2 uv : TEXCOORD0; float2 colorUv : TEXCOORD1; float4 color : COLOR0; float3 world : TEXCOORD2; UNITY_VERTEX_OUTPUT_STEREO };
            Output Vert(Input input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Output o = (Output)0; UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o); InitIndirectDrawArgs(0);
                uint vertex = GetIndirectVertexID_Base(input.vertex);
                uint q=vertex/6;
                uint pixel=DepthSamplePixel(q,_Samples);
                float z = DepthValue(pixel);
                if (!(z > 0) || !isfinite(z)) { o.position=float4(0,0,0,1); return o; }
                #ifdef RERUN_DEPTH_INTERPOLATION
                z = PresentedDepth(pixel, z);
                #endif
                float3 world = mul(_Scene,float4(BackprojectDepth(pixel,z),1)).xyz;
                float2 corners[6] = {float2(-1,-1),float2(1,-1),float2(1,1),float2(-1,-1),float2(1,1),float2(-1,1)};
                o.uv=corners[vertex%6];
                float3 right=float3(UNITY_MATRIX_I_V._m00,UNITY_MATRIX_I_V._m10,UNITY_MATRIX_I_V._m20);
                float3 up=float3(UNITY_MATRIX_I_V._m01,UNITY_MATRIX_I_V._m11,UNITY_MATRIX_I_V._m21);
                float4x4 combined=mul(_Scene,_CameraToRoot);
                float3 scale=float3(length(float3(combined._m00,combined._m10,combined._m20)),length(float3(combined._m01,combined._m11,combined._m21)),length(float3(combined._m02,combined._m12,combined._m22)));
                float radius=_Fill*z/_Intrinsics.y * pow(scale.x*scale.y*scale.z,.3333);
                if(!RerunCircleMayOverlapSphere(world,radius)){o.position=float4(0,0,0,1);return o;}
                o.world=world+(right*o.uv.x+up*o.uv.y)*radius;
                o.position=TransformWorldToHClip(o.world);
                float t=saturate((z-_DepthRange.x)/(_DepthRange.y-_DepthRange.x));
                float2 source = DepthSourcePixel(pixel);
                o.colorUv = _SourceSize.x > 0 ? (source + 0.5) / _SourceSize.xy : 0;
                o.color=colormap_linear(_Colormap,t);
                return o;
            }
            float4 Frag(Output input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input); RerunClipCircle(input.world); float r2=dot(input.uv,input.uv); clip(1-r2);
                float coverage=saturate((1-r2)/max(fwidth(r2),1e-6));
                float4 color = input.color;
                if (_Registered > 0.5)
                {
                    float4 texel = SAMPLE_TEXTURE2D(_Color, sampler_Color, input.colorUv);
                    color = float4(texel.rgb, texel.a);
                }
                clip(color.a-0.000001);
                return float4(color.rgb,color.a*_Opacity*coverage);
            }
            ENDHLSL
        }
    }
}
