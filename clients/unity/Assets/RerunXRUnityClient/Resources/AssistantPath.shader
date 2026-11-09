Shader "RerunXR/AssistantPath" {
 Properties { _Color("Color",Color)=(.3,.65,1,.95) _Width("Width in pixels",Float)=5 }
 SubShader { Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+10" } Pass {
 ZWrite Off ZTest Always Cull Off Blend SrcAlpha OneMinusSrcAlpha
 HLSLPROGRAM
 #pragma vertex Vert
 #pragma fragment Frag
 #pragma multi_compile_instancing
 #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
 float4 _Color; float _Width;
 struct A {float3 p:POSITION;float3 other:NORMAL;float2 side:TEXCOORD0;UNITY_VERTEX_INPUT_INSTANCE_ID};
 struct V {float4 p:SV_POSITION;UNITY_VERTEX_OUTPUT_STEREO};
 V Vert(A a) {V v;UNITY_SETUP_INSTANCE_ID(a);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(v);
 float4 p=TransformObjectToHClip(a.p),q=TransformObjectToHClip(a.other);
 float2 direction=(q.xy/max(abs(q.w),.0001)-p.xy/max(abs(p.w),.0001))*a.side.y;
 float lengthSquared=dot(direction,direction);float2 normal=lengthSquared>.0000001?float2(-direction.y,direction.x)*rsqrt(lengthSquared):float2(0,1);
 p.xy+=normal*a.side.x*_Width/_ScreenParams.xy*p.w;v.p=p;return v;}
 half4 Frag(V v):SV_Target {UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);return _Color;}
 ENDHLSL
 }}
}
