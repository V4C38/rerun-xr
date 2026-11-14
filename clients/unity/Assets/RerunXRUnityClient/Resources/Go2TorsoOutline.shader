Shader "RerunXR/Go2TorsoOutline"
{
 Properties {_Color("Outline",Color)=(0.35,0.9,1,0.85) _Width("Physical width",Float)=0.004}
 SubShader
 {
  Tags {"Queue"="Transparent+21" "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline"}
  Pass
  {
   Name "StationaryTorsoOutline"
   Tags {"LightMode"="SRPDefaultUnlit"}
   Blend SrcAlpha OneMinusSrcAlpha ZWrite Off ZTest Always Cull Front
   Stencil {Ref 64 ReadMask 64 WriteMask 0 Comp NotEqual Pass Keep}
   HLSLPROGRAM
   #pragma target 3.5
   #pragma vertex Vert
   #pragma fragment Frag
   #pragma multi_compile_instancing
   #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
   CBUFFER_START(UnityPerMaterial)
   float _Width;half4 _Color;
   CBUFFER_END
   struct Input {float3 position:POSITION;float3 normal:NORMAL;UNITY_VERTEX_INPUT_INSTANCE_ID};
   struct Output {float4 position:SV_POSITION;UNITY_VERTEX_OUTPUT_STEREO};
   Output Vert(Input input){UNITY_SETUP_INSTANCE_ID(input);Output output=(Output)0;UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);output.position=TransformObjectToHClip(input.position+input.normal*_Width);return output;}
   half4 Frag(Output input):SV_Target{UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);return _Color;}
   ENDHLSL
  }
 }
}
