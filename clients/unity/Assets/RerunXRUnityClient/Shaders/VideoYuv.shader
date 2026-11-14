Shader "RerunXR/VideoYuv"
{
    Properties { [PerRendererData] _MainTex("Luma",2D)="white"{} _UvTex("Chroma",2D)="gray"{} _StencilComp("Stencil comparison",Float)=8 _Stencil("Stencil ID",Float)=0 _StencilOp("Stencil operation",Float)=0 _StencilWriteMask("Stencil write",Float)=255 _StencilReadMask("Stencil read",Float)=255 _ColorMask("Color mask",Float)=15 }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Stencil { Ref [_Stencil] Comp [_StencilComp] Pass [_StencilOp] ReadMask [_StencilReadMask] WriteMask [_StencilWriteMask] }
        Cull Off Lighting Off ZWrite Off ZTest [unity_GUIZTestMode] Blend SrcAlpha OneMinusSrcAlpha ColorMask [_ColorMask]
        Pass
        {
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile_local _ UNITY_UI_CLIP_RECT
            #pragma multi_compile_local _ UNITY_UI_ALPHACLIP
            #include "UnityCG.cginc"
            #include "UnityUI.cginc"
            #define RERUN_CIRCLE_WORLD_ONLY
            #include "WorkspaceCircleClip.hlsl"
            float4 _ClipRect;
            sampler2D _MainTex,_UvTex;uint _Matrix,_FullRange;
            struct Input{float4 vertex:POSITION;float2 uv:TEXCOORD0;float4 color:COLOR;UNITY_VERTEX_INPUT_INSTANCE_ID};
            struct Output{float4 vertex:SV_POSITION;float2 uv:TEXCOORD0;float4 color:COLOR;float4 local:TEXCOORD1;float3 world:TEXCOORD2;UNITY_VERTEX_OUTPUT_STEREO};
            Output Vert(Input input){UNITY_SETUP_INSTANCE_ID(input);Output output=(Output)0;UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);output.world=mul(unity_ObjectToWorld,input.vertex).xyz;output.vertex=UnityObjectToClipPos(input.vertex);output.uv=input.uv;output.color=input.color;output.local=input.vertex;return output;}
            float4 Frag(Output input):SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                RerunClipCircle(input.world);
                float y=tex2D(_MainTex,input.uv).r*255;float2 uv=tex2D(_UvTex,input.uv).rg*255-128;
                if(_FullRange!=0){y/=255;uv/=255;}else{y=(y-16)/219;uv/=224;}
                // Exact coefficients from pinned Rerun 0.39 yuv_converter.wgsl.
                float3 rgb=_Matrix==2?float3(y+1.575*uv.y,y-.187*uv.x-.468*uv.y,y+1.856*uv.x):float3(y+1.402*uv.y,y-.344*uv.x-.714*uv.y,y+1.772*uv.x);
                rgb=saturate(rgb);
#ifndef UNITY_COLORSPACE_GAMMA
                rgb=float3(GammaToLinearSpaceExact(rgb.r),GammaToLinearSpaceExact(rgb.g),GammaToLinearSpaceExact(rgb.b));
#endif
                float4 result=float4(rgb,1)*input.color;
#ifdef UNITY_UI_CLIP_RECT
                result.a*=UnityGet2DClipping(input.local.xy,_ClipRect);
#endif
#ifdef UNITY_UI_ALPHACLIP
                clip(result.a-.001);
#endif
                return result;
            }
            ENDHLSL
        }
    }
}
