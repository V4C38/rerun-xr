Shader "RerunXR/GridMap"
{
    Properties
    {
        _MainTex("GridMap texture",2D)="black"{}
        _Opacity("Opacity",Float)=1
        _FilterMin("Minification",Integer)=2
        _FilterMag("Magnification",Integer)=1
        _DrawOrder("Depth offset",Float)=-10
    }
    SubShader
    {
        Tags {"RenderType"="Opaque" "Queue"="Geometry" "RenderPipeline"="UniversalPipeline"}
        Pass
        {
            Cull Off ZWrite On ZTest LEqual Blend Off AlphaToMask On
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "WorkspaceCircleClip.hlsl"
            TEXTURE2D(_MainTex);
            float4x4 _Scene;
            float4 _P0,_P1,_P2,_P3,_UvRect,_TextureSize;
            float _Opacity,_DrawOrder;
            uint _FilterMin,_FilterMag;
            struct Input {uint vertex:SV_VertexID;UNITY_VERTEX_INPUT_INSTANCE_ID};
            struct Output {float4 position:SV_POSITION;float2 uv:TEXCOORD0;float3 world:TEXCOORD1;UNITY_VERTEX_OUTPUT_STEREO};
            Output Vert(Input input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Output output=(Output)0;UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                uint index=input.vertex==0||input.vertex==3?0:input.vertex==1?1:input.vertex==5?3:2;
                float4 localPosition=index==0?_P0:index==1?_P1:index==2?_P2:_P3;
                output.world=mul(_Scene,localPosition).xyz;
                output.position=TransformWorldToHClip(output.world);
                // Pinned Rerun depth offset is one f32 epsilon per rank. Positive
                // offsets win; normal-depth projections invert around the far plane.
                float scale=1.0-1.1920928955078125e-7*_DrawOrder;
                #if !UNITY_REVERSED_Z
                output.position.z+=output.position.w*(scale-1.0);
                #endif
                output.position.w*=scale;
                float2 unit=index==0?float2(0,0):index==1?float2(1,0):index==2?float2(1,1):float2(0,1);
                output.uv=lerp(_UvRect.xy,_UvRect.zw,unit);
                return output;
            }
            float4 Fetch(int2 pixel)
            {
                pixel=clamp(pixel,int2(0,0),int2(_TextureSize.xy)-1);
                return LOAD_TEXTURE2D(_MainTex,pixel);
            }
            float4 Premult(float4 color){return float4(color.rgb*color.a,color.a);}
            float4 Frag(Output input):SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);RerunClipCircle(input.world);
                float2 px=input.uv*_TextureSize.xy;
                float footprint=max(length(ddx(px)),length(ddy(px)));
                uint filter=footprint>1.0?_FilterMin:_FilterMag;
                float4 color;
                if(filter==1)color=Fetch(int2(floor(px)));
                else
                {
                    float2 center=px-.5;int2 basePixel=int2(floor(center));float2 fraction=frac(center);
                    float4 a=lerp(Premult(Fetch(basePixel)),Premult(Fetch(basePixel+int2(1,0))),fraction.x);
                    float4 b=lerp(Premult(Fetch(basePixel+int2(0,1))),Premult(Fetch(basePixel+int2(1,1))),fraction.x);
                    color=lerp(a,b,fraction.y);color.rgb=color.a>0?color.rgb/color.a:float3(0,0,0);
                }
                color.a*=_Opacity;clip(color.a-.0001);return color;
            }
            ENDHLSL
        }
    }
}
