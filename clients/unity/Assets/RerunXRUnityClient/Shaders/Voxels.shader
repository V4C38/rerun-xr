Shader "RerunXR/Voxels"
{
    Properties { _Opacity("Opacity",Float)=1 }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Cull Off Blend Off ZWrite On AlphaToMask On
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
            #include "WorkspaceCircleClip.hlsl"
            ByteAddressBuffer _Mesh;float4x4 _Scene;float _Opacity;
            struct Input { uint vertex:SV_VertexID;UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Output { float4 position:SV_POSITION;float4 color:COLOR0;float3 world:TEXCOORD0;UNITY_VERTEX_OUTPUT_STEREO };
            Output Vert(Input input){UNITY_SETUP_INSTANCE_ID(input);Output output=(Output)0;UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);uint count=_Mesh.Load(0);uint index=_Mesh.Load(8+count*16+input.vertex*4);float3 localPosition=asfloat(_Mesh.Load3(8+index*12));output.world=mul(_Scene,float4(localPosition,1)).xyz;output.position=TransformWorldToHClip(output.world);uint color=_Mesh.Load(8+count*12+index*4);output.color=float4(color&255,(color>>8)&255,(color>>16)&255,color>>24)/255.;output.color.rgb=SRGBToLinear(output.color.rgb);return output;}
            float4 Frag(Output input,bool front:SV_IsFrontFace):SV_Target{UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);RerunClipCircle(input.world);bool sourceFront=determinant((float3x3)_Scene)<0?!front:front;if(!sourceFront)discard;float4 color=input.color;color.a*=_Opacity;clip(color.a-.0001);return color;}
            ENDHLSL
        }
    }
}
