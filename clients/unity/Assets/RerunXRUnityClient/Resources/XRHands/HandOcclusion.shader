Shader "RerunXR/HandOcclusion"
{
 SubShader
 {
  Tags {"RenderPipeline"="UniversalPipeline" "Queue"="Geometry-10" "RenderType"="Opaque"}
  Pass
  {
   ZWrite On ZTest LEqual ColorMask 0 Cull Back AlphaToMask On
   HLSLPROGRAM
   #pragma vertex Vert
   #pragma fragment Frag
   #pragma multi_compile_instancing
   #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
   struct A{float4 position:POSITION;float3 normal:NORMAL;UNITY_VERTEX_INPUT_INSTANCE_ID};
   struct V{float4 position:SV_POSITION;float3 normalWS:TEXCOORD0;float3 positionWS:TEXCOORD1;UNITY_VERTEX_OUTPUT_STEREO};
   V Vert(A i){V o;UNITY_SETUP_INSTANCE_ID(i);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);o.position=TransformObjectToHClip(i.position.xyz);o.normalWS=TransformObjectToWorldNormal(i.normal);o.positionWS=TransformObjectToWorld(i.position.xyz);return o;}
   half4 Frag(V i):SV_Target{UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);float facing=abs(dot(normalize(i.normalWS),normalize(GetWorldSpaceViewDir(i.positionWS))));return half4(0,0,0,smoothstep(0,.65,facing));}
   ENDHLSL
  }  Pass
  {
   Tags {"LightMode"="DepthOnly"}
   ZWrite On ZTest LEqual ColorMask 0 Cull Back AlphaToMask On
   HLSLPROGRAM
   #pragma vertex Vert
   #pragma fragment Frag
   #pragma multi_compile_instancing
   #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
   struct A{float4 position:POSITION;float3 normal:NORMAL;UNITY_VERTEX_INPUT_INSTANCE_ID};
   struct V{float4 position:SV_POSITION;float3 normalWS:TEXCOORD0;float3 positionWS:TEXCOORD1;UNITY_VERTEX_OUTPUT_STEREO};
   V Vert(A i){V o;UNITY_SETUP_INSTANCE_ID(i);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);o.position=TransformObjectToHClip(i.position.xyz);o.normalWS=TransformObjectToWorldNormal(i.normal);o.positionWS=TransformObjectToWorld(i.position.xyz);return o;}
   half4 Frag(V i):SV_Target{UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);float facing=abs(dot(normalize(i.normalWS),normalize(GetWorldSpaceViewDir(i.positionWS))));return half4(0,0,0,smoothstep(0,.65,facing));}
   ENDHLSL
  }
 }
}
