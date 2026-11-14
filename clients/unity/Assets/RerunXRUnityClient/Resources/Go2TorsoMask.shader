Shader "RerunXR/Go2TorsoMask"
{
 SubShader
 {
  Tags {"Queue"="Transparent+20" "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline"}
  Pass
  {
   Name "StationaryTorsoMask"
   Tags {"LightMode"="SRPDefaultUnlit"}
   ColorMask 0 ZWrite Off ZTest Always Cull Off
   Stencil {Ref 64 ReadMask 64 WriteMask 64 Comp Always Pass Replace}
   HLSLPROGRAM
   #pragma target 3.5
   #pragma vertex Vert
   #pragma fragment Frag
   #pragma multi_compile_instancing
   #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
   struct Input {float3 position:POSITION;UNITY_VERTEX_INPUT_INSTANCE_ID};
   struct Output {float4 position:SV_POSITION;UNITY_VERTEX_OUTPUT_STEREO};
   Output Vert(Input input){UNITY_SETUP_INSTANCE_ID(input);Output output=(Output)0;UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);output.position=TransformObjectToHClip(input.position);return output;}
   half4 Frag(Output input):SV_Target{UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);return 0;}
   ENDHLSL
  }
 }
}
