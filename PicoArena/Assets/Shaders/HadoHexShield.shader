Shader "PicoArena/Hado Hex Shield"
{
    Properties
    {
        _Color ("Team tint and edge opacity", Color) = (0, 0.91, 0.78, 0.72)
        _RippleOrigin ("Contact UV", Vector) = (0.5, 0.5, 0, 0)
        _RippleColor ("Contact tint", Color) = (0.957, 0.965, 0.980, 1)
        _RippleAge ("Contact age", Float) = -10
        _CrackAmount ("Fracture progression", Range(0,1)) = 0
    }
    SubShader
    {
        Tags { "Queue"="Transparent+5" "RenderType"="Transparent" }
        Pass
        {
            Cull Off
            ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            fixed4 _Color;
            float4 _RippleOrigin;
            fixed4 _RippleColor;
            float _RippleAge;
            half _CrackAmount;
            struct Varying
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varying vert(appdata_base v)
            {
                Varying o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(Varying, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.position = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord;
                return o;
            }

            float Segment(float2 p, float2 a, float2 b)
            {
                float2 d = b - a;
                return length(p - a - d * saturate(dot(p-a,d)/dot(d,d)));
            }

            fixed4 frag(Varying i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float2 uv = i.uv;
                float2 p = uv - 0.5;
                float distanceFromEdge = max(abs(p.x), abs(p.y));
                half guide = 1.0 - smoothstep(0.002, 0.006, abs(frac((uv.y - uv.x * 0.40) * 4.0 + 0.18) - 0.5) / 4.0);
                half edge = smoothstep(0.33, 0.49, distanceFromEdge);
                float2 q = uv - _RippleOrigin.xy;
                float foldedRadius = max(abs(q.y), abs(q.x) + 0.38 * abs(q.y));
                half ripple = (1.0 - smoothstep(0.008, 0.030, abs(foldedRadius - _RippleAge * 2.1)))
                    * step(0.0, _RippleAge) * saturate(1.0 - _RippleAge * 2.4);

                float d = min(Segment(uv, float2(.12,.80), float2(.34,.65)), Segment(uv, float2(.34,.65), float2(.50,.41)));
                d = min(d, Segment(uv, float2(.50,.41), float2(.67,.37)));
                float branch = min(Segment(uv, float2(.67,.37), float2(.84,.56)), Segment(uv, float2(.50,.41), float2(.39,.12)));
                d = min(d, branch + (1.0 - step(.6, _CrackAmount)) * 2.0);
                half pulse = 0.73 + 0.27 * sin(_Time.y * 34.0);
                half crack = (1.0 - smoothstep(.002, .008, d)) * pulse * step(.01, _CrackAmount);
                half white = saturate(ripple + crack);
                fixed3 surface = lerp(_Color.rgb, fixed3(.957,.965,.980), crack);
                return fixed4(lerp(surface, _RippleColor.rgb, ripple),
                    saturate((.020 + guide * .035 + edge * .11) * _Color.a + white * .79));
            }
            ENDCG
        }
    }
}
