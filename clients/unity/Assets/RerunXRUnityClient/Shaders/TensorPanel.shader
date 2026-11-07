Shader "RerunXR/TensorPanel"
{
    Properties { [PerRendererData] _MainTex("UI texture",2D)="white"{} _StencilComp("Stencil comparison",Float)=8 _Stencil("Stencil ID",Float)=0 _StencilOp("Stencil operation",Float)=0 _StencilWriteMask("Stencil write",Float)=255 _StencilReadMask("Stencil read",Float)=255 _ColorMask("Color mask",Float)=15 }
    SubShader {
        Tags {"Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" "PreviewType"="Plane"}
        Stencil {Ref [_Stencil] Comp [_StencilComp] Pass [_StencilOp] ReadMask [_StencilReadMask] WriteMask [_StencilWriteMask]}
        Cull Off Lighting Off ZWrite Off ZTest [unity_GUIZTestMode]
        Blend SrcAlpha OneMinusSrcAlpha ColorMask [_ColorMask]
        Pass {HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            #include "PinnedColormaps.hlsl"
            #include "../Resources/SurfaceGaze.hlsl"
            ByteAddressBuffer _Scalars;
            uint _Width,_Height,_Colormap,_Filter;float2 _Range;float _Gamma;
            struct Input {float4 vertex:POSITION;float2 uv:TEXCOORD0;float4 color:COLOR;UNITY_VERTEX_INPUT_INSTANCE_ID};
            struct Output {float4 vertex:SV_POSITION;float2 uv:TEXCOORD0;float4 color:COLOR;float3 world:TEXCOORD1;UNITY_VERTEX_OUTPUT_STEREO};
            Output Vert(Input input){UNITY_SETUP_INSTANCE_ID(input);Output output=(Output)0;UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);output.vertex=UnityObjectToClipPos(input.vertex);output.world=mul(unity_ObjectToWorld,input.vertex).xyz;output.uv=input.uv;output.color=input.color;return output;}
            float ScalarAt(int2 xy){xy=clamp(xy,int2(0,0),int2(_Width-1,_Height-1));return asfloat(_Scalars.Load(4*(uint(xy.y)*_Width+uint(xy.x))));}
            float4 Cubic(float t){float t2=t*t,t3=t2*t;return .5*float4(-t3+2*t2-t,3*t3-5*t2+2,-3*t3+4*t2+t,t3-t2);}
            float4 Frag(Output input):SV_Target {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                // SDK tensors use top-down rows. RawImage has bottom-up UVs.
                float2 pixel=float2(input.uv.x,1-input.uv.y)*float2(_Width,_Height)-.5;
                uint activeFilter=max(fwidth(pixel.x),fwidth(pixel.y))<1?_Filter:2u;
                float scalar;
                if(activeFilter==2u){int2 cell=int2(floor(pixel));float2 f=frac(pixel);scalar=lerp(lerp(ScalarAt(cell),ScalarAt(cell+int2(1,0)),f.x),lerp(ScalarAt(cell+int2(0,1)),ScalarAt(cell+int2(1,1)),f.x),f.y);}
                else if(activeFilter==3u){int2 cell=int2(floor(pixel));float4 wx=Cubic(frac(pixel.x)),wy=Cubic(frac(pixel.y));scalar=0;[unroll]for(int y=0;y<4;y++){float sum=0;[unroll]for(int x=0;x<4;x++)sum+=ScalarAt(cell+int2(x-1,y-1))*wx[x];scalar+=sum*wy[y];}}
                else scalar=ScalarAt(int2(floor(pixel+.5)));
                float normalized=saturate((scalar-_Range.x)/(_Range.y-_Range.x));
                // Gamma one remains exact for categorical palettes.
                float t=_Gamma==1?normalized:pow(normalized,_Gamma);
                float4 result=colormap_linear(_Colormap,t)*input.color;result.rgb=RerunSurfaceGaze(result.rgb,input.world);return result;
            }
        ENDHLSL}
    }
}
