Shader "PicoArena/Court Survey Grid"
{
    SubShader
    {
        Tags { "Queue"="Transparent-10" "RenderType"="Transparent" }
        Cull Off ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            struct input { float4 vertex : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct output { float4 pos : SV_POSITION; float2 floorXZ : TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };
            output vert(input v)
            {
                output o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(output,o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float4 world = mul(unity_ObjectToWorld,v.vertex);
                o.floorXZ = world.xz * 2;
                o.pos = UnityObjectToClipPos(v.vertex);
                return o;
            }
            fixed4 frag(output i) : SV_Target
            {
                float2 edge = abs(frac(i.floorXZ + .5) - .5) / max(fwidth(i.floorXZ), .015);
                float gridCoverage = 1 - saturate(min(edge.x, edge.y));
                return fixed4(.05,.75,.83,.09 + .35*gridCoverage);
            }
            ENDCG
        }
    }
}
