Shader "RerunXR/StartupStrokes" {Properties{_MainTex("Texture",2D)="white"{} _Seed("Stroke variant",Float)=0 _TimeProgress("Progress",Float)=0 _Black("Black ink",Float)=0 _LayerCount("Depth samples",Float)=1 _Opacity("Opacity",Float)=1}SubShader{Tags{"Queue"="Overlay+205" "RenderPipeline"="UniversalPipeline"}Pass{ZTest Always ZWrite Off Cull Off Blend SrcAlpha OneMinusSrcAlpha
HLSLPROGRAM
#pragma vertex Vert
#pragma fragment Frag
#pragma multi_compile_instancing
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
float _Seed,_TimeProgress,_Black,_LayerCount,_Opacity;struct A{float3 p:POSITION;float2 uv:TEXCOORD0;float4 c:COLOR;UNITY_VERTEX_INPUT_INSTANCE_ID};struct V{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float4 c:COLOR;UNITY_VERTEX_OUTPUT_STEREO};V Vert(A a){V v;UNITY_SETUP_INSTANCE_ID(a);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(v);v.p=TransformObjectToHClip(a.p);v.uv=a.uv;v.c=a.c;return v;}
float4 Frag(V v):SV_Target{UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);float2 p=v.uv*2-1;float t=_TimeProgress+_Seed;float taper=.07*sin(p.y*17+_Seed)+.035*sin(p.y*39+_Seed*2);p.x+=smoothstep(-.2,.8,p.x)*taper;p.y+=.06*sin(p.x*5+_Seed);float a=exp(-pow((p.y-.13*sin(p.x*3+t))/.2,2)-pow((p.x+.22)/.7,2));float b=exp(-pow((p.y+.28+.1*sin(p.x*4-t))/.17,2)-pow((p.x-.2)/.65,2));float c=exp(-pow((p.y-.28)/.19,2)-pow((p.x-.25)/.5,2));float reveal=smoothstep(-1,1,t*5-1.5-p.x);float3 color=(float3(.1,.42,.86)*a+float3(.53,.85,.65)*b+float3(.96,.75,.38)*c)/max(.001,a+b+c);float alpha=_Black>.5?saturate((a+b+c)*1.35)*.96:(a+b+c)*.352;return float4(_Black>.5?float3(0,0,0):color,(1-pow(1-saturate(alpha*reveal*v.c.a*_Opacity*smoothstep(0,.18,min(min(v.uv.x,1-v.uv.x),min(v.uv.y,1-v.uv.y)))),1/max(1,_LayerCount))));}
ENDHLSL
}}}
