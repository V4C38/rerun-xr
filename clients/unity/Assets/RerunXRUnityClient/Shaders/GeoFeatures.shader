Shader "RerunXR/GeoFeatures"
{
 Properties {[PerRendererData] _MainTex("UI texture",2D)="white"{} _Raster("Raster tile mode",Float)=0 _StencilComp("Stencil comparison",Float)=8 _Stencil("Stencil ID",Float)=0 _StencilOp("Stencil operation",Float)=0 _StencilWriteMask("Stencil write",Float)=255 _StencilReadMask("Stencil read",Float)=255 _ColorMask("Color mask",Float)=15}
 SubShader{
  Tags {"Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True"}
  Stencil {Ref [_Stencil] Comp [_StencilComp] Pass [_StencilOp] ReadMask [_StencilReadMask] WriteMask [_StencilWriteMask]}
  Cull Off Lighting Off ZWrite Off ZTest [unity_GUIZTestMode] Blend SrcAlpha OneMinusSrcAlpha ColorMask [_ColorMask]
  Pass {HLSLPROGRAM
   #pragma target 3.5
   #pragma vertex Vert
   #pragma fragment Frag
   #pragma multi_compile_instancing
   #pragma multi_compile_local _ UNITY_UI_CLIP_RECT
   #include "UnityCG.cginc"
   #include "UnityUI.cginc"
   #include "../Resources/SurfaceGaze.hlsl"
   float4 _ClipRect;float _Raster;Texture2D<float4> _MainTex;SamplerState sampler_linear_clamp;
   struct Input{float4 vertex:POSITION;float4 color:COLOR;float2 pixel:TEXCOORD0;float2 ab:TEXCOORD1;float2 cd:TEXCOORD2;float4 source: TEXCOORD3;UNITY_VERTEX_INPUT_INSTANCE_ID};
   struct Output{float4 vertex:SV_POSITION;float4 color:COLOR;float2 pixel:TEXCOORD0;float4 coefficients:TEXCOORD1;float2 local:TEXCOORD2;float3 world:TEXCOORD4;UNITY_VERTEX_OUTPUT_STEREO};
   Output Vert(Input input){UNITY_SETUP_INSTANCE_ID(input);Output o=(Output)0;UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);o.vertex=UnityObjectToClipPos(input.vertex);o.local=input.vertex.xy;o.world=mul(unity_ObjectToWorld,input.vertex).xyz;o.color=_Raster>0?input.color:float4(input.source.rgb,input.source.a*input.color.a);
   #ifndef UNITY_COLORSPACE_GAMMA
   if(_Raster==0)o.color.rgb=GammaToLinearSpace(o.color.rgb);
   #endif
   o.pixel=input.pixel;o.coefficients=float4(input.ab,input.cd);return o;}
   float4 Frag(Output input):SV_Target{UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);float4 color;
   if(_Raster>0)color=_MainTex.Sample(sampler_linear_clamp,input.pixel)*input.color;
   else{float4 c=input.coefficients;float f=c.x*dot(input.pixel,input.pixel)+dot(c.yz,input.pixel)+c.w;float aa=max(fwidth(f),1e-20);float alpha=1-smoothstep(-aa*.5,aa*.5,f);color=input.color;color.a*=alpha;}
   #ifdef UNITY_UI_CLIP_RECT
   color.a*=UnityGet2DClipping(input.local,_ClipRect);
   #endif
   color.rgb=RerunSurfaceGaze(color.rgb,input.world);return color;}
  ENDHLSL}
 }
}
