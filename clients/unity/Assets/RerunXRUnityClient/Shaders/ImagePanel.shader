Shader "RerunXR/ImagePanel"
{
 Properties{[PerRendererData]_MainTex("Image",2D)="white"{} _StencilComp("Stencil comparison",Float)=8 _Stencil("Stencil ID",Float)=0 _StencilOp("Stencil operation",Float)=0 _StencilWriteMask("Stencil write",Float)=255 _StencilReadMask("Stencil read",Float)=255 _ColorMask("Color mask",Float)=15}
 SubShader{
  Tags{"Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" "PreviewType"="Plane"}
  Stencil{Ref[_Stencil]Comp[_StencilComp]Pass[_StencilOp]ReadMask[_StencilReadMask]WriteMask[_StencilWriteMask]}
  Cull Off Lighting Off ZWrite Off ZTest[unity_GUIZTestMode] Blend One OneMinusSrcAlpha ColorMask[_ColorMask]
  Pass{HLSLPROGRAM
   #pragma target 4.5
   #pragma vertex Vert
   #pragma fragment Frag
   #pragma multi_compile_instancing
   #pragma multi_compile_local _ UNITY_UI_CLIP_RECT
   #pragma multi_compile_local _ UNITY_UI_ALPHACLIP
   #include "UnityCG.cginc"
   #include "UnityUI.cginc"
   #include "ImageSampling.hlsl"
   #include "../Resources/SurfaceGaze.hlsl"
   float4 _ClipRect;
   struct Input{float4 vertex:POSITION;float2 uv:TEXCOORD0;float2 filters:TEXCOORD1;float4 color:COLOR;UNITY_VERTEX_INPUT_INSTANCE_ID};
   struct Output{float4 vertex:SV_POSITION;float2 uv:TEXCOORD0;float2 filters:TEXCOORD1;float4 color:COLOR;float4 local:TEXCOORD2;float3 world:TEXCOORD3;UNITY_VERTEX_OUTPUT_STEREO};
   Output Vert(Input input){UNITY_SETUP_INSTANCE_ID(input);Output output=(Output)0;UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);output.local=input.vertex;output.world=mul(unity_ObjectToWorld,input.vertex).xyz;output.vertex=UnityObjectToClipPos(input.vertex);output.uv=input.uv;output.filters=input.filters;output.color=input.color;return output;}
   float4 Frag(Output input):SV_Target{
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    float4 color=FilteredImage(input.uv,(uint)input.filters.x,(uint)input.filters.y);
    color.rgb=RerunSurfaceGaze(color.rgb,input.world);
    float coverage=input.color.a;
    #ifdef UNITY_UI_CLIP_RECT
    coverage*=UnityGet2DClipping(input.local.xy,_ClipRect);
    #endif
    color*=float4(input.color.rgb*coverage,coverage);
    #ifdef UNITY_UI_ALPHACLIP
    clip(color.a-.001);
    #endif
    return color;
   }
  ENDHLSL}
 }
}
