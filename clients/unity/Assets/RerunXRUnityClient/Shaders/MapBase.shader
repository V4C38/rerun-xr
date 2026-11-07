Shader "RerunXR/MapBase"
{
    SubShader
    {
        Tags {"RenderType"="Transparent" "Queue"="Transparent" "RenderPipeline"="UniversalPipeline"}
        Pass
        {
            Cull Off
            ZWrite Off
            ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
            #include "../Resources/SurfaceGaze.hlsl"
            float _OpaqueBackground,_GatePreview;
            float4 _BaseColor,_GridColor,_EdgeColor,_HoverColor,_SelectionColor;
            int _BackgroundKind;
            float _GridVisible;
            float _Radius,_Thickness,_GridSpacing,_GridWidth,_EdgeWidth,_Opacity,_Hovered,_Grabbed,_Loading,_Phase;
            struct Input {float3 position:POSITION;UNITY_VERTEX_INPUT_INSTANCE_ID};
            struct Output {float4 position:SV_POSITION;float2 xz:TEXCOORD0;float3 world:TEXCOORD1;UNITY_VERTEX_OUTPUT_STEREO};
            Output Vert(Input input){UNITY_SETUP_INSTANCE_ID(input);Output o=(Output)0;UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);float3 p=float3(input.position.x*_Radius,input.position.y*_Thickness,input.position.z*_Radius);p.xz*=1+_GatePreview;o.position=TransformObjectToHClip(p);o.xz=p.xz;o.world=TransformObjectToWorld(p);return o;}
            float4 Frag(Output input):SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float r=length(input.xz),aa=max(fwidth(r),.00001);
                float radius=_Radius*(1+_GatePreview);float edge=smoothstep(radius-_EdgeWidth-aa,radius-_EdgeWidth+aa,r);
                float2 cell=abs(frac(input.xz/max(_GridSpacing,.0001)+.5)-.5)*max(_GridSpacing,.0001);
                float grid=1-smoothstep(_GridWidth,max(_GridWidth+.00001,_GridWidth+aa),min(cell.x,cell.y));
                float3 baseColor=_BaseColor.rgb;
                if(_BackgroundKind!=0){float3 direction=normalize(input.world-GetCameraPositionWS());float3 rgb=(_BackgroundKind==2?.7:.05)+.2*(direction*.5+.5);baseColor=SRGBToLinear(rgb);}
                float3 color=lerp(baseColor,_GridColor.rgb,grid*_GridVisible*_GridColor.a);
                color=lerp(color,_SelectionColor.rgb,_Grabbed*.12);
                color+=_HoverColor.rgb*_Hovered*.06*pow(saturate(r/radius),8);
                color=RerunSurfaceGaze(color,input.world);
                float shimmer=_Loading*(.5+.5*sin(atan2(input.xz.y,input.xz.x)*3-_Phase*6.283185));
                float3 rim=lerp(_EdgeColor.rgb,_HoverColor.rgb,_Hovered)*(1+shimmer);
                rim=lerp(rim,_SelectionColor.rgb,saturate(_Grabbed*3));
                return float4(lerp(color,rim,edge),lerp(_Opacity,1,_OpaqueBackground));
            }
            ENDHLSL
        }
    }
}
