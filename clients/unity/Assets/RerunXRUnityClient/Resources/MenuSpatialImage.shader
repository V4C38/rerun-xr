Shader "RerunXR/MenuSpatialImage"
{
    Properties
    {
        [HideInInspector] unity_GUIZTestMode("ZTest",Float)=8
        [PerRendererData] _MainTex("Image",2D)="white"{}
        _DepthTex("Recession",2D)="black"{}
    }
    SubShader
    {
        Tags {"Queue"="Overlay" "RenderPipeline"="UniversalPipeline"}
        Pass
        {
            ZTest [unity_GUIZTestMode] ZWrite Off Cull Off
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile_local _ UNITY_UI_CLIP_RECT
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "SurfaceGaze.hlsl"
            TEXTURE2D(_MainTex);SAMPLER(sampler_MainTex);
            TEXTURE2D(_DepthTex);SAMPLER(sampler_DepthTex);
            float4x4 _WorldToImage;
            float4 _ImageRect,_UvRect,_ClipRect,_TextureSampleAdd;
            float3 _ReferenceEye;float _Depth;
            struct A {float3 vertex:POSITION;float2 uv:TEXCOORD0;float4 color:COLOR;UNITY_VERTEX_INPUT_INSTANCE_ID};
            struct V {float4 vertex:SV_POSITION;float2 uv:TEXCOORD0;float4 color:COLOR;float3 world:TEXCOORD1;float2 canvas:TEXCOORD2;UNITY_VERTEX_OUTPUT_STEREO};
            V Vert(A a){V v;UNITY_SETUP_INSTANCE_ID(a);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(v);v.vertex=TransformObjectToHClip(a.vertex);v.world=TransformObjectToWorld(a.vertex);v.uv=a.uv;v.canvas=a.vertex.xy;v.color=a.color;return v;}
            float2 SourceUv(float2 aperture,float3 eye,float recession)
            {
                float referenceDistance=max(-_ReferenceEye.z,.001);
                float2 surfacePosition=aperture+(aperture-eye.xy)*(recession/max(-eye.z,.001));
                float2 source=(surfacePosition*referenceDistance+_ReferenceEye.xy*recession)/(referenceDistance+recession);
                return _UvRect.xy+(source-_ImageRect.xy)/max(_ImageRect.zw,.001)*_UvRect.zw;
            }
            half4 Frag(V v):SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);
                float2 uv=v.uv;
                float3 eye=mul(_WorldToImage,float4(GetCameraPositionWS(),1)).xyz;
                float2 aperture=mul(_WorldToImage,float4(v.world,1)).xy;
                // A bounded height field, viewed independently by each eye. No camera-centre stereo shortcut.
                float facing=saturate(-eye.z/max(length(float3(aperture,0)-eye),.001));
                float depth=_Depth*smoothstep(.25,.5,facing)*step(.001,-eye.z);
                if(depth>.0001){
                    float lower=0,upper=depth;
                    [unroll] for(int n=1;n<=32;n++){
                        float d=depth*n/32;
                        float2 sampleUv=SourceUv(aperture,eye,d);
                        float surface=SAMPLE_TEXTURE2D_LOD(_DepthTex,sampler_DepthTex,saturate(sampleUv),0).r*depth;
                        if(d>=surface){upper=d;break;}lower=d;
                    }
                    [unroll] for(int n=0;n<4;n++){
                        float d=(lower+upper)*.5;
                        float2 sampleUv=SourceUv(aperture,eye,d);
                        if(d>=SAMPLE_TEXTURE2D_LOD(_DepthTex,sampler_DepthTex,saturate(sampleUv),0).r*depth)upper=d;else lower=d;
                    }
                    float2 projected=SourceUv(aperture,eye,(lower+upper)*.5);
                    // Permit visible relief, then smoothly reduce only offsets heading into unknown borders.
                    float2 offset=projected-uv;
                    float limit=max(abs(offset.x),abs(offset.y));
                    offset*=min(1,.08/max(limit,.00001));
                    float2 border=lerp(uv,1-uv,step(0,offset));
                    float2 margin=border/max(abs(offset)*1.5,.00001);
                    float safe=smoothstep(0,1,saturate(min(margin.x,margin.y)));
                    uv+=offset*safe;
                }
                half4 result=(SAMPLE_TEXTURE2D(_MainTex,sampler_MainTex,uv)+_TextureSampleAdd)*v.color;
                result.rgb=RerunSurfaceGaze(result.rgb,v.world);
                #ifdef UNITY_UI_CLIP_RECT
                result.a*=step(_ClipRect.x,v.canvas.x)*step(_ClipRect.y,v.canvas.y)*step(v.canvas.x,_ClipRect.z)*step(v.canvas.y,_ClipRect.w);
                #endif
                return result;
            }
            ENDHLSL
        }
    }
}
