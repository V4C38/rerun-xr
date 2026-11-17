Shader "RerunXR/Points"
{
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Cull Off
            AlphaToMask On
            HLSLPROGRAM
            #pragma target 4.5
#pragma multi_compile_local _ RERUN_MOTION
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
            #define UNITY_INDIRECT_DRAW_ARGS IndirectDrawArgs
            #include "UnityIndirect.cginc"
            #include "Poses.hlsl"
            #include "WorkspaceCircleClip.hlsl"
            uint _EyeInstances;
            ByteAddressBuffer _Arena;

#ifdef RERUN_MOTION
StructuredBuffer<float3> _MotionPositions;
            uint _MotionCount;
#endif

            float4x4 _Scene;
            float _Opacity;
            float _Highlight;
            float4 _HighlightColor;
            struct Input { uint vertex : SV_VertexID; uint instanceID : SV_InstanceID; };
            struct Output { float4 position : SV_POSITION; float2 uv : TEXCOORD0; float4 color : COLOR0; float2 surface : TEXCOORD1; float3 world : TEXCOORD2; UNITY_VERTEX_OUTPUT_STEREO };
            Output Vert(Input input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Output o = (Output)0; UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                InitIndirectDrawArgs(0);
                uint vertex = GetIndirectVertexID_Base(input.vertex);
                uint slot = vertex / (16384 * 6), pointIndex = vertex / 6 % 16384, corner = vertex % 6;
                uint b = slot * 262192, rec = b + 48 + pointIndex * 8;
                uint2 packed = _Arena.Load2(rec);
                float3 q = float3(packed.x & 65535, packed.x >> 16, packed.y & 65535);
                float3 p = asfloat(_Arena.Load3(b)) + q * asfloat(_Arena.Load3(b + 24));
                #ifdef RERUN_MOTION
                if(pointIndex<_MotionCount)p=_MotionPositions[pointIndex];
#endif
                uint poseIndex=GetIndirectInstanceID_Base(input.instanceID)/max(1u,_EyeInstances);
                float4x4 scene=mul(_Scene,RerunPose(poseIndex));
                float3 world = mul(scene, float4(p, 1)).xyz;
                float2 corners[6] = {float2(-1,-1), float2(1,-1), float2(1,1), float2(-1,-1), float2(1,1), float2(-1,1)};
                o.uv = corners[corner];
                uint count = _Arena.Load(b + 36), flags = _Arena.Load(b + 40);
                float radius = asfloat(_Arena.Load(b + 44));
                if ((flags & 4) != 0) radius = asfloat(_Arena.Load(b + 48 + count * 12 + pointIndex * 4));
                else if ((flags & 2) != 0) radius = -radius;
                float3 right = float3(UNITY_MATRIX_I_V._m00, UNITY_MATRIX_I_V._m10, UNITY_MATRIX_I_V._m20);
                float3 up = float3(UNITY_MATRIX_I_V._m01, UNITY_MATRIX_I_V._m11, UNITY_MATRIX_I_V._m21);
                if (radius < 0)
                {
                    o.position = TransformWorldToHClip(world);
                    // Convert pixels to a view-space radius for the same curved depth surface.
                    o.surface=float2(TransformWorldToView(world).z,(-radius)*2*abs(o.position.w)/max(1e-6,abs(UNITY_MATRIX_P._m11)*_ScaledScreenParams.y));
                    o.position.xy += o.uv * (-radius) * 2 / _ScaledScreenParams.xy * o.position.w;
                }
                else
                {
                    o.surface=float2(TransformWorldToView(world).z,radius*RerunRadiusScale(scene));
                    world += (right * o.uv.x + up * o.uv.y) * o.surface.y;
                    o.position = TransformWorldToHClip(world);
                }
                o.world=RerunProjectedVertexWorld(o.position);
                uint rgba = _Arena.Load(b + 48 + _Arena.Load(b + 36) * 8 + pointIndex * 4);
                o.color = float4(rgba & 255, (rgba >> 8) & 255, (rgba >> 16) & 255, rgba >> 24) / 255.0;
                o.color.rgb = SRGBToLinear(o.color.rgb);
                return o;
            }
            struct Fragment { float4 color : SV_Target; float depth : SV_Depth; };
            Fragment Frag(Output input)
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float r2 = dot(input.uv, input.uv); clip(1 - r2);
                float coverage=saturate((1-r2)/max(fwidth(r2),1e-6));clip(input.color.a*_Opacity-0.000001);
                float hemisphere=sqrt(saturate(1-r2));
                // Shaded spheres must write their curved surface, not a coplanar disc.
                // Preserve the projected footprint and evaluate depth on its view ray.
                float z=input.surface.x+input.surface.y*hemisphere;
                clip(-z-_ProjectionParams.y);
                float3 surfaceView=TransformWorldToView(input.world);
                if(unity_OrthoParams.w>.5)surfaceView.z=z;
                else surfaceView*=z/surfaceView.z;
                float3 surfaceWorld=mul(UNITY_MATRIX_I_V,float4(surfaceView,1)).xyz;
                RerunClipCircle(surfaceWorld);
                float4 projected=mul(UNITY_MATRIX_P,float4(surfaceView,1));
                Fragment result;result.depth=projected.z/projected.w;
                #if defined(SHADER_API_GLCORE) || defined(SHADER_API_GLES3)
                result.depth=result.depth*.5+.5;
                #endif
                float3 shaded=input.color.rgb * (.65 + .35 * hemisphere);
                // Same point pass and alpha: selection never grows geometry or reveals hidden points.
                float radius=sqrt(r2);float inner=_Highlight>1.5?.76:.86;float feather=max(fwidth(radius),.002);
                float rim=smoothstep(inner-feather,inner+feather,radius)*(_Highlight>0?1:0);
                rim*=_Highlight>1.5?1:.75;
                result.color=float4(lerp(shaded,_HighlightColor.rgb,rim),input.color.a * _Opacity * coverage);return result;
            }
            ENDHLSL
        }
    }
}
