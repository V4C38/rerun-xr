Shader "RerunXR/RecordedViewGrid" { SubShader { Tags { "Queue"="Transparent-5" "RenderType"="Transparent" } Pass { Cull Off ZWrite Off Blend SrcAlpha OneMinusSrcAlpha HLSLPROGRAM
#pragma target 3.5
#pragma vertex vert
#pragma fragment frag
#include "UnityCG.cginc"
float4 _Color;float2 _PlaneOrigin;float _Spacing,_Width,_PlaneScale;
struct Output{float4 position:SV_POSITION;float2 plane:TEXCOORD0;};
Output vert(float4 position:POSITION){Output o;o.position=UnityObjectToClipPos(position);o.plane=position.xy*_PlaneScale+_PlaneOrigin;return o;}
float4 frag(Output input):SV_Target{float2 cell=input.plane/max(_Spacing,.00001);float2 distance=abs(frac(cell+.5)-.5)/max(fwidth(cell),.00001);float coverage=1-smoothstep(max(.01,_Width*.5)-.5,max(.01,_Width*.5)+.5,min(distance.x,distance.y));return float4(_Color.rgb,_Color.a*coverage);}
ENDHLSL } } }
