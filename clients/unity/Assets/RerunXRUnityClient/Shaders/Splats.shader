Shader "RerunXR/Splats"
{
 Properties{_Opacity("Opacity",Range(0,1))=1}
 SubShader
 {
  Tags{"RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent"}
  Pass
  {
   Blend One OneMinusSrcAlpha
   ZWrite Off
   ZTest LEqual
   Cull Off
   HLSLPROGRAM
   #pragma target 4.5
   #pragma vertex Vert
   #pragma fragment Frag
   #pragma multi_compile_instancing
   #pragma multi_compile _ STEREO_INSTANCING_ON STEREO_MULTIVIEW_ON
   #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
   #include "SplatProjection.hlsl"
   #include "WorkspaceCircleClip.hlsl"
   StructuredBuffer<uint2> _SplatSorted;
   float _Opacity;
   struct Attributes{uint vertexID:SV_VertexID;UNITY_VERTEX_INPUT_INSTANCE_ID};
   struct Varyings{float4 positionCS:SV_POSITION;nointerpolation float4 color:COLOR0;nointerpolation float3 conic:TEXCOORD0;float2 offset:TEXCOORD1;float3 world:TEXCOORD2;UNITY_VERTEX_OUTPUT_STEREO};
   Varyings Vert(Attributes input)
   {
    UNITY_SETUP_INSTANCE_ID(input);Varyings o=(Varyings)0;UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
    uint rendered=_SplatSorted[input.vertexID/6].y,source=rendered%_SplatSourceCount,pose=rendered/_SplatSourceCount;
    SplatData s=SplatRead(source);SplatAffine affine=_SplatAffines[pose];
    float4x4 worldFromObject=mul(_SceneFromSource,SplatWorldMatrix(affine));float4x4 objectFromWorld=mul(SplatInverseMatrix(affine),_SourceFromScene);
    float2 resolution=_ScaledScreenParams.xy;float2 focal=abs(float2(UNITY_MATRIX_P[0][0],UNITY_MATRIX_P[1][1]))*resolution*.5;float2 tanHalfFov=1/abs(float2(UNITY_MATRIX_P[0][0],UNITY_MATRIX_P[1][1]));
    SplatProjection projected=SplatProject(s,worldFromObject,objectFromWorld,UNITY_MATRIX_V,UNITY_MATRIX_VP,resolution,focal,tanHalfFov,GetCameraPositionWS(),input.vertexID%6);o.positionCS=projected.clip;o.world=RerunProjectedVertexWorld(projected.clip);o.color=projected.color;o.conic=projected.conic;o.offset=projected.offset;return o;
   }
   half4 Frag(Varyings i):SV_Target
   {
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);RerunClipCircle(i.world);float alpha=SplatAlpha(i.color,i.conic,i.offset)*_Opacity;return float4(i.color.rgb*alpha,alpha);
   }
   ENDHLSL
  }
 }
}
