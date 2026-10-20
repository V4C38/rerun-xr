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
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
            #define UNITY_INDIRECT_DRAW_ARGS IndirectDrawArgs
            #include "UnityIndirect.cginc"
            #include "DepthProjection.hlsl"
            float4x4 _Scene;
            float4 _DepthRange;
            float _Opacity, _Fill, _Registered;
            float4 _Sample, _SourceSize;
            uint _Colormap, _Samples;
            TEXTURE2D(_Color);
            SAMPLER(sampler_Color);
            // Google Turbo polynomial, Apache-2.0, Copyright 2019 Google LLC.
            // Anton Mikhailov / Ruofei Du; coefficients match pinned Rerun colormap.wgsl.
            float3 Turbo(float t)
            {
                float4 v = float4(1,t,t*t,t*t*t); float2 v2 = v.zw * v.z;
                return saturate(float3(dot(v,float4(.13572138,4.61539260,-42.66032258,132.13108234))+dot(v2,float2(-152.94239396,59.28637943)),
                    dot(v,float4(.09140261,2.19418839,4.84296658,-14.18503333))+dot(v2,float2(4.27729857,2.82956604)),
                    dot(v,float4(.10667330,12.64194608,-60.58204836,110.36276771))+dot(v2,float2(-89.90310912,27.34824973))));
            }
            struct Input { uint vertex : SV_VertexID; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Output { float4 position : SV_POSITION; float2 uv : TEXCOORD0; float2 colorUv : TEXCOORD1; float4 color : COLOR0; UNITY_VERTEX_OUTPUT_STEREO };
            Output Vert(Input input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Output o = (Output)0; UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o); InitIndirectDrawArgs(0);
                uint vertex = GetIndirectVertexID_Base(input.vertex);
                uint q=vertex/6, n=DepthCount();
                uint pixel=q*(n/_Samples)+q*(n%_Samples)/_Samples;
                float z = DepthValue(pixel);
                if (z <= 0) { o.position=float4(0,0,0,1); return o; }
                float3 world = mul(_Scene,float4(BackprojectDepth(pixel,z),1)).xyz;
                float2 corners[6] = {float2(-1,-1),float2(1,-1),float2(1,1),float2(-1,-1),float2(1,1),float2(-1,1)};
                o.uv=corners[vertex%6];
                float3 right=float3(UNITY_MATRIX_I_V._m00,UNITY_MATRIX_I_V._m10,UNITY_MATRIX_I_V._m20);
                float3 up=float3(UNITY_MATRIX_I_V._m01,UNITY_MATRIX_I_V._m11,UNITY_MATRIX_I_V._m21);
                float radius=_Fill*z/_Intrinsics.y * length(_Scene[0].xyz) * length(_CameraToRoot[0].xyz);
                o.position=TransformWorldToHClip(world+(right*o.uv.x+up*o.uv.y)*radius);
                float t=saturate((z-_DepthRange.x)/(_DepthRange.y-_DepthRange.x));
                float2 xy = float2(pixel % DepthWidth(), pixel / DepthWidth());
                float2 source = _Sample.xy + xy * _Sample.z;
                o.colorUv = _SourceSize.x > 0 ? (source + 0.5) / _SourceSize.xy : 0;
                o.color=float4(SRGBToLinear(_Colormap == 1 ? t.xxx : Turbo(t)),1);
                return o;
            }
            float4 Frag(Output input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input); float r2=dot(input.uv,input.uv); clip(1-r2);
                float4 color = input.color;
                if (_Registered > 0.5)
                {
                    float4 texel = SAMPLE_TEXTURE2D(_Color, sampler_Color, input.colorUv);
                    color = float4(texel.rgb, texel.a);
                }
                clip(color.a-.5);
                return float4(color.rgb*(.65+.35*sqrt(saturate(1-r2))),_Opacity);
            }
            ENDHLSL
        }
    }
}
