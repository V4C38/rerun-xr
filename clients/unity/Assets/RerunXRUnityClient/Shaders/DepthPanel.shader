Shader "RerunXR/DepthPanel"
{
    Properties { [PerRendererData] _MainTex("UI texture",2D)="white"{} _StencilComp("Stencil comparison",Float)=8 _Stencil("Stencil ID",Float)=0 _StencilOp("Stencil operation",Float)=0 _StencilWriteMask("Stencil write",Float)=255 _StencilReadMask("Stencil read",Float)=255 _ColorMask("Color mask",Float)=15 }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" "PreviewType"="Plane" }
        Stencil { Ref [_Stencil] Comp [_StencilComp] Pass [_StencilOp] ReadMask [_StencilReadMask] WriteMask [_StencilWriteMask] }
        Cull Off Lighting Off ZWrite Off ZTest [unity_GUIZTestMode]
        Blend SrcAlpha OneMinusSrcAlpha ColorMask [_ColorMask]
        Pass
        {
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            #include "DepthProjection.hlsl"
            #include "PinnedColormaps.hlsl"
            float4 _DepthRange;
            uint _Colormap,_Filter;
            struct Input { float4 vertex:POSITION;float2 uv:TEXCOORD0;float4 color:COLOR;UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Output { float4 vertex:SV_POSITION;float2 uv:TEXCOORD0;float4 color:COLOR;UNITY_VERTEX_OUTPUT_STEREO };
            Output Vert(Input input){UNITY_SETUP_INSTANCE_ID(input);Output output=(Output)0;UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);output.vertex=UnityObjectToClipPos(input.vertex);output.uv=input.uv;output.color=input.color;return output;}
            float ScalarAt(int2 xy){uint width=DepthWidth(),height=DepthCount()/width;xy=clamp(xy,int2(0,0),int2(width-1,height-1));return DepthScalar(uint(xy.y)*width+uint(xy.x));}
            float NormalizedAt(int2 xy){return (ScalarAt(xy)-_DepthRange.x)/(_DepthRange.y-_DepthRange.x);}
            float4 CatmullRom(float t){float t2=t*t,t3=t2*t;return .5*float4(-t3+2*t2-t,3*t3-5*t2+2,-3*t3+4*t2+t,t3-t2);}
            float4 Frag(Output input):SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 pixel=input.uv*float2(DepthWidth(),DepthCount()/DepthWidth())-.5;
                float t;uint activeFilter=fwidth(pixel.x)<1.0?_Filter:(_Filter==1u?1u:2u);
                if(activeFilter==2u){int2 cell=int2(floor(pixel));float2 f=frac(pixel);t=lerp(lerp(NormalizedAt(cell),NormalizedAt(cell+int2(1,0)),f.x),lerp(NormalizedAt(cell+int2(0,1)),NormalizedAt(cell+int2(1,1)),f.x),f.y);}
                else if(activeFilter==3u){int2 cell=int2(floor(pixel));float2 f=frac(pixel);float4 wx=CatmullRom(f.x),wy=CatmullRom(f.y);t=0;[unroll]for(int row=0;row<4;row++){float sum=0;[unroll]for(int col=0;col<4;col++)sum+=NormalizedAt(cell+int2(col-1,row-1))*wx[col];t+=sum*wy[row];}t=saturate(t);}
                else t=NormalizedAt(int2(floor(pixel+.5)));
                t=pow(t,1.0);
                return colormap_linear(_Colormap,t)*input.color;
            }
            ENDHLSL
        }
    }
}
