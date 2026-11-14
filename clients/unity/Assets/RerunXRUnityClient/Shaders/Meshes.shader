Shader "RerunXR/Meshes"
{
    Properties
    {
        _MeshFactor ("Albedo factor", Color) = (1,1,1,1)
        _MeshFaceMode ("Faces", Integer) = 1
        _MeshTexture ("Albedo texture", 2D) = "white" {}
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            ZWrite Off
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
            #include "WorkspaceCircleClip.hlsl"
            #include "Poses.hlsl"
            ByteAddressBuffer _Mesh;
            float4x4 _Scene,_GeometryFromMesh;
            uint _PoseEnabled,_MeshIndexed;
            float _Opacity;
            uint _MeshFlags, _MeshUvOffset, _MeshFaceMode, _MeshFrontMode;
            float4 _MeshFactor;
            TEXTURE2D(_MeshTexture); SAMPLER(sampler_MeshTexture);
            struct Input { uint vertex : SV_VertexID; uint instanceID : SV_InstanceID; };
            struct Output { float4 position : SV_POSITION; float4 color : COLOR0; float2 uv : TEXCOORD0; float3 world : TEXCOORD1; UNITY_VERTEX_OUTPUT_STEREO };
            Output Vert(Input input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Output o = (Output)0; UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                uint count = _Mesh.Load(0);
                uint index = _MeshIndexed!=0?input.vertex:_Mesh.Load(8 + count * 16 + input.vertex * 4);
                float3 p = asfloat(_Mesh.Load3(8 + index * 12));
                float4x4 scene=_Scene;
                if(_PoseEnabled!=0){
                    uint poseIndex=input.instanceID;
                    #if UNITY_ANY_INSTANCING_ENABLED
                    poseIndex=unity_InstanceID;
                    #endif
                    scene=mul(mul(_Scene,RerunPose(poseIndex)),_GeometryFromMesh);
                }
                o.world = mul(scene,float4(p,1)).xyz;
                o.position = TransformWorldToHClip(o.world);
                uint rgba = _Mesh.Load(8 + count * 12 + index * 4);
                o.color = float4(rgba & 255,(rgba>>8)&255,(rgba>>16)&255,rgba>>24)/255.;
                o.color.rgb = SRGBToLinear(o.color.rgb);
                o.uv = (_MeshFlags & 1) != 0 ? asfloat(_Mesh.Load2(_MeshUvOffset + index * 8)) : float2(0,0);
                return o;
            }
            float4 Frag(Output input, bool front : SV_IsFrontFace) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                RerunClipCircle(input.world);
                // Canonical draws correct only presentation handedness. Node reflections
                // retain their winding, matching pinned Rerun's fixed source-CCW culling.
                bool mirrored = _MeshFrontMode == 0 ? determinant((float3x3)_Scene) < 0 : _MeshFrontMode == 2;
                bool sourceFront = mirrored ? !front : front;
                if ((_MeshFaceMode == 2 && !sourceFront) || (_MeshFaceMode == 3 && sourceFront)) discard;
                float4 texel = (_MeshFlags & 4) != 0 ? SAMPLE_TEXTURE2D(_MeshTexture, sampler_MeshTexture, input.uv) : float4(1,1,1,1);
                float4 color = input.color * _MeshFactor * texel;
                color.a *= _Opacity;
                clip(color.a - 0.0001);
                return color;
            }
            ENDHLSL
        }
    }
}
