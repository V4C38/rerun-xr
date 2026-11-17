Shader "RerunXR/Lines"
{
    Properties { _RadiusScale("World radius scale",Float)=1 }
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
            #include "WorkspaceCircleClip.hlsl"
            ByteAddressBuffer _Lines;

#ifdef RERUN_MOTION
StructuredBuffer<float3> _MotionPositions;
            uint _MotionCount;
#endif

float3 MotionPosition(uint offset,uint index){
#ifdef RERUN_MOTION
    if(index<_MotionCount)return _MotionPositions[index];
#endif
    return asfloat(_Lines.Load3(offset+index*12));
}
            float4x4 _Scene;
            float _Opacity;
            float _RadiusScale;
            uint _AxisArrows;
            struct Input { uint vertex : SV_VertexID; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Output { float4 position : SV_POSITION; float4 color : COLOR0; float2 cap : TEXCOORD0; nointerpolation uint capKind : TEXCOORD1; float3 world : TEXCOORD2; UNITY_VERTEX_OUTPUT_STEREO };
            Output Vert(Input input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Output o = (Output)0; UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                uint segment = input.vertex / 21, part = (input.vertex % 21) / 6, corner = (input.vertex % 21) % 6;
                uint strips = _Lines.Load(0), count = _Lines.Load(4);
                uint lo = 0, hi = strips;
                // Strip s begins at segment (strip_start[s] - s).
                while (lo + 1 < hi) { uint mid = (lo + hi) / 2; if (_Lines.Load(16 + mid * 4) - mid <= segment) lo = mid; else hi = mid; }
                uint start = segment + lo, positions = 20 + strips * 4;
                float3 a = mul(_Scene, float4(MotionPosition(positions,start),1)).xyz;
                float3 b = mul(_Scene, float4(MotionPosition(positions,start+1),1)).xyz;
                float2 corners[6] = {float2(0,-1),float2(1,-1),float2(1,1),float2(0,-1),float2(1,1),float2(0,1)};
                float2 uv = corners[corner]; if(part>0)uv.x=part==1?0:1; uint flags=_Lines.Load(8);
                float radius=asfloat(_Lines.Load(12));
                if((flags&24u)!=0u){uint index=(flags&8u)!=0u?lo:start+(uint)uv.x;radius=asfloat(_Lines.Load(positions+count*12+strips*4+index*4));}
                else if((flags&4u)!=0u)radius=-radius;
                bool screenRadius=(asuint(radius)&0x80000000u)!=0u;radius=abs(radius);
                float3 p = lerp(a,b,uv.x);
                float3 worldNormal = cross(b-a, GetCameraPositionWS()-p);
                worldNormal /= max(.00001,length(worldNormal));
                if (screenRadius)
                {
                    float4 ca = TransformWorldToHClip(a), cb = TransformWorldToHClip(b);
                    float2 d = (cb.xy / max(.001,cb.w) - ca.xy / max(.001,ca.w)) * _ScreenParams.xy;
                    float2 n = float2(-d.y,d.x) / max(.001,length(d));
                    o.position = TransformWorldToHClip(p);
                    // World and UI endpoint offsets must have the same orientation.
                    // RenderTexture/stereo projections may flip clip Y. Without this
                    // alignment, a mixed-radius segment becomes a crossed bow tie.
                    float4 projectedNormal = mul(UNITY_MATRIX_VP,float4(worldNormal,0));
                    float2 referenceDirection = (projectedNormal.xy*o.position.w-o.position.xy*projectedNormal.w)*_ScreenParams.xy;
                    if(dot(n,referenceDirection)<0)n=-n;
                    o.position.xy += n * uv.y * radius * 2 / _ScreenParams.xy * o.position.w;
                }
                else
                {
                    p += worldNormal * uv.y * radius * _RadiusScale; o.position = TransformWorldToHClip(p);
                }
                // Three bounded quads (shaft, start/end discs) and one optional
                // native axis triangle. Round discs also close every strip join.
                float3 capCenter=lerp(a,b,uv.x);float4 centerClip=TransformWorldToHClip(capCenter);
                float4 offsetClip=TransformWorldToHClip(capCenter+worldNormal*radius*_RadiusScale);
                float pixelRadius=screenRadius?radius:length((offsetClip.xy/max(.001,offsetClip.w)-centerClip.xy/max(.001,centerClip.w))*_ScreenParams.xy*.5);
                float4 clipA=TransformWorldToHClip(a),clipB=TransformWorldToHClip(b);
                float2 directionPixels=(clipB.xy/max(.001,clipB.w)-clipA.xy/max(.001,clipA.w))*_ScreenParams.xy*.5;
                float segmentPixels=length(directionPixels);float2 tangent=directionPixels/max(.00001,segmentPixels);
                float radiusAtEnd=screenRadius?radius*2/(abs(UNITY_MATRIX_P._m11)*_ScreenParams.y)*(unity_OrthoParams.w>0.5?1:max(0,-TransformWorldToView(b).z)):radius*_RadiusScale;
                float headLength=min(radiusAtEnd*10,length(b-a)*.75);
                float headFactor=min(1.,headLength/max(1e-20,radiusAtEnd*10));
                float3 axisDirection=(b-a)/max(.00001,length(b-a));float3 axisBase=b-axisDirection*headLength;
                if(part==0 && _AxisArrows!=0u && uv.x>0)o.position=TransformWorldToHClip(axisBase+worldNormal*uv.y*radiusAtEnd);
                if(part==1 || part==2){
                    float2 xy=corners[corner]*float2(2,1)-float2(1,0);
                    o.cap=xy;o.capKind=1;
                    o.position=centerClip;o.position.xy+=xy*pixelRadius*2/_ScreenParams.xy*o.position.w;
                    if(_AxisArrows!=0u && part==2)o.capKind=2;
                }
                if(part==3){
                    o.position=clipB;o.capKind=_AxisArrows!=0u?0:2;
                    float3 normal=cross(b-a,GetCameraPositionWS()-b);normal/=max(.00001,length(normal));
                    float3 vertex=corner==0?b:axisBase+normal*(corner==1?-1:1)*radiusAtEnd*3*headFactor;
                    o.position=TransformWorldToHClip(vertex);
                }
                o.world=RerunProjectedVertexWorld(o.position);
                uint rgba = _Lines.Load(positions + count * 12 + lo * 4);
                o.color = float4(rgba & 255,(rgba>>8)&255,(rgba>>16)&255,rgba>>24)/255.; o.color.rgb = SRGBToLinear(o.color.rgb);
                return o;
            }
            float4 Frag(Output input) : SV_Target { UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input); RerunClipCircle(input.world); clip(input.color.a*_Opacity-1e-6); if(input.capKind==2u)discard;float coverage=1;if(input.capKind==1u){float distance=length(input.cap);coverage=saturate((1-distance)/max(1e-4,fwidth(distance))+.5);clip(coverage-1e-6);}return float4(input.color.rgb,input.color.a*_Opacity*coverage); }
            ENDHLSL
        }
    }
}
