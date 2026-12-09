Shader "PicoArena/PhaseInk" {
SubShader {Tags {"RenderType"="Opaque" "Queue"="Geometry+5"} Cull Off ZWrite On
Pass {CGPROGRAM
#pragma vertex vert
#pragma fragment frag
#pragma multi_compile_instancing
#pragma multi_compile _ STEREO_INSTANCING_ON STEREO_MULTIVIEW_ON
#include "UnityCG.cginc"
struct app {float4 pos:POSITION; fixed4 color:COLOR; UNITY_VERTEX_INPUT_INSTANCE_ID};
struct io {float4 pos:SV_POSITION; fixed4 color:COLOR; UNITY_VERTEX_OUTPUT_STEREO};
io vert(app v){io o;UNITY_SETUP_INSTANCE_ID(v);UNITY_INITIALIZE_OUTPUT(io,o);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);o.pos=UnityObjectToClipPos(v.pos);o.color=v.color;return o;}
fixed4 frag(io i):SV_Target{return i.color;}
ENDCG}}
}
