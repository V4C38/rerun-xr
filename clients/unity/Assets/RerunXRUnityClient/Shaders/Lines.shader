Shader "RerunXR/Lines"
{
    Properties { _RadiusScale("World radius scale",Float)=1 }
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
            ByteAddressBuffer _Lines;
            float4x4 _Scene;
            float _Opacity;
            float _RadiusScale;
            struct Input { uint vertex : SV_VertexID; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Output { float4 position : SV_POSITION; float4 color : COLOR0; UNITY_VERTEX_OUTPUT_STEREO };
            Output Vert(Input input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Output o = (Output)0; UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                uint segment = input.vertex / 6, corner = input.vertex % 6;
                uint strips = _Lines.Load(0), count = _Lines.Load(4);
                uint lo = 0, hi = strips;
                // Strip s begins at segment (strip_start[s] - s).
                while (lo + 1 < hi) { uint mid = (lo + hi) / 2; if (_Lines.Load(16 + mid * 4) - mid <= segment) lo = mid; else hi = mid; }
                uint start = segment + lo, positions = 20 + strips * 4;
                float3 a = mul(_Scene, float4(asfloat(_Lines.Load3(positions + start * 12)),1)).xyz;
                float3 b = mul(_Scene, float4(asfloat(_Lines.Load3(positions + (start+1) * 12)),1)).xyz;
                float2 corners[6] = {float2(0,-1),float2(1,-1),float2(1,1),float2(0,-1),float2(1,1),float2(0,1)};
                float2 uv = corners[corner]; uint flags=_Lines.Load(8);
                float radius=asfloat(_Lines.Load(12));
                if((flags&24u)!=0u){uint index=(flags&8u)!=0u?lo:start+(uint)uv.x;radius=asfloat(_Lines.Load(positions+count*12+strips*4+index*4));}
                else if((flags&4u)!=0u)radius=-radius;
                bool screenRadius=(asuint(radius)&0x80000000u)!=0u;radius=abs(radius);
                float3 p = lerp(a,b,uv.x);
                float3 worldNormal = cross(b-a, GetCameraPositionWS()-p);
                worldNormal /= max(.00001,length(worldNormal));
                if (screenRadius)
                {
                    float4 ca = TransformWorldToHClip(a), cb = TransformWorldToHClip(b);
                    float2 d = (cb.xy / max(.001,cb.w) - ca.xy / max(.001,ca.w)) * _ScreenParams.xy;
                    float2 n = float2(-d.y,d.x) / max(.001,length(d));
                    o.position = TransformWorldToHClip(p);
                    // World and UI endpoint offsets must have the same orientation.
                    // RenderTexture/stereo projections may flip clip Y. Without this
                    // alignment, a mixed-radius segment becomes a crossed bow tie.
                    float4 projectedNormal = mul(UNITY_MATRIX_VP,float4(worldNormal,0));
                    float2 referenceDirection = (projectedNormal.xy*o.position.w-o.position.xy*projectedNormal.w)*_ScreenParams.xy;
                    if(dot(n,referenceDirection)<0)n=-n;
                    o.position.xy += n * uv.y * radius * 2 / _ScreenParams.xy * o.position.w;
                }
                else
                {
                    p += worldNormal * uv.y * radius * _RadiusScale; o.position = TransformWorldToHClip(p);
                }
                uint rgba = _Lines.Load(positions + count * 12 + lo * 4);
                o.color = float4(rgba & 255,(rgba>>8)&255,(rgba>>16)&255,rgba>>24)/255.; o.color.rgb = SRGBToLinear(o.color.rgb);
                return o;
            }
            float4 Frag(Output input) : SV_Target { UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input); return float4(input.color.rgb,input.color.a*_Opacity); }
            ENDHLSL
        }
    }
}
