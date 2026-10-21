Shader "RerunXR/RecordedViewBackground" { SubShader { Tags { "Queue"="Background" "RenderType"="Opaque" } Pass { Cull Off ZWrite Off HLSLPROGRAM
#pragma vertex vert
#pragma fragment frag
#include "UnityCG.cginc"
int _Kind;float3 _Direction;
float4 vert(float4 position:POSITION):SV_POSITION{return UnityObjectToClipPos(position);}
float4 frag():SV_Target{float3 rgb=(_Kind==2?.7:.05)+.2*(normalize(_Direction)*.5+.5);float3 linearColor=lerp(rgb/12.92,pow((rgb+.055)/1.055,2.4),step(.04045,rgb));return float4(linearColor,1);}
ENDHLSL } } }
