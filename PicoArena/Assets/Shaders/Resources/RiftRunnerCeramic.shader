Shader "PicoArena/Rift Runner Ceramic"{
Properties { _Anticipate("Charge",Range(0,1))=0 _HitFlash("Impact",Range(0,1))=0 }
SubShader {Tags{"RenderType"="Opaque" "Queue"="Geometry"} Cull Off ZWrite On
Pass { CGPROGRAM
#pragma vertex vert
#pragma fragment frag
#pragma multi_compile_instancing
#include "UnityCG.cginc"
struct app {float4 v:POSITION;float3 n:NORMAL;fixed4 c:COLOR;float2 tag:TEXCOORD0;UNITY_VERTEX_INPUT_INSTANCE_ID};
struct io {float4 pos:SV_POSITION;fixed4 c:COLOR;float3 normal:TEXCOORD0;float2 tag:TEXCOORD1;UNITY_VERTEX_OUTPUT_STEREO};
float _Anticipate,_HitFlash;
io vert(app i){io o;UNITY_SETUP_INSTANCE_ID(i);UNITY_INITIALIZE_OUTPUT(io,o);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
o.pos=UnityObjectToClipPos(i.v); o.normal=UnityObjectToWorldNormal(i.n);o.c=i.c;o.tag=i.tag;return o;}
fixed4 frag(io i):SV_Target{
 float3 n=normalize(i.normal);float lam=.71+.29*saturate(dot(n,normalize(float3(-.45,.88,-.46))));
 float side=.06*pow(saturate(abs(n.x)),2);float3 c=i.c.rgb*(lam+side);
 if(i.tag.x>0.5){c=lerp(c,i.c.rgb,0.68);float energy=smoothstep(i.tag.y*.65,i.tag.y*.65+.18,_Anticipate);
 c=lerp(c,float3(1,.89,.25),energy*.93);}
 c=lerp(c,float3(.94,.98,1),saturate(_HitFlash*2.2));
 return fixed4(c,1);}
ENDCG}}}
