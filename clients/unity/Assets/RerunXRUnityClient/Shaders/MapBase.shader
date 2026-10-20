Shader "RerunXR/MapBase"
{
    SubShader
    {
        Tags {"RenderType"="Transparent" "Queue"="Transparent-10" "RenderPipeline"="UniversalPipeline"}
        Pass
        {
            Cull Off
            ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            float4 _BaseColor,_GridColor,_HoverColor,_SelectionColor;
            float _Radius,_Thickness,_GridSpacing,_GridWidth,_EdgeWidth,_Opacity,_Hovered,_Grabbed,_Loading,_Phase;
            struct Input {float3 position:POSITION;UNITY_VERTEX_INPUT_INSTANCE_ID};
            struct Output {float4 position:SV_POSITION;float2 xz:TEXCOORD0;UNITY_VERTEX_OUTPUT_STEREO};
            Output Vert(Input input){UNITY_SETUP_INSTANCE_ID(input);Output o=(Output)0;UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);float3 p=float3(input.position.x*_Radius,input.position.y*_Thickness,input.position.z*_Radius);o.position=TransformObjectToHClip(p);o.xz=p.xz;return o;}
            float4 Frag(Output input):SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float r=length(input.xz),aa=max(fwidth(r),.00001);
                float edge=smoothstep(_Radius-_EdgeWidth-aa,_Radius-_EdgeWidth+aa,r);
                float2 cell=abs(frac(input.xz/max(_GridSpacing,.0001)+.5)-.5)*max(_GridSpacing,.0001);
                float grid=1-smoothstep(_GridWidth,max(_GridWidth+.00001,_GridWidth+aa),min(cell.x,cell.y));
                float3 color=lerp(_BaseColor.rgb,_GridColor.rgb,grid);
                color=lerp(color,_SelectionColor.rgb,_Grabbed);
                float shimmer=_Loading*(.5+.5*sin(atan2(input.xz.y,input.xz.x)*3-_Phase*6.283185));
                float3 rim=lerp(_GridColor.rgb,_HoverColor.rgb,_Hovered)*(1+shimmer);
                rim=lerp(rim,_SelectionColor.rgb,saturate(_Grabbed*3));
                return float4(lerp(color,rim,edge),_Opacity);
            }
            ENDHLSL
        }
    }
}
