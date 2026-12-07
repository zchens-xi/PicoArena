Shader "PicoArena/Hado Energy Orb"
{
    Properties
    {
        _Color ("Ceramic core", Color) = (.957, .965, .980, 1)
        _RimColor ("Team edge", Color) = (0, .91, .78, 1)
        _TurbulenceSpeed ("Pulse rate", Float) = 8
        _Intensity ("Core intensity", Float) = 1
        _PulseAmp ("Pulse amplitude", Float) = .04
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry+10" }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            fixed4 _Color, _RimColor;
            half _Intensity, _TurbulenceSpeed, _PulseAmp;
            struct Varying
            {
                float4 position : SV_POSITION;
                half3 localNormal : TEXCOORD0;
                float3 localPosition : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };
            Varying vert(appdata_base v)
            {
                Varying o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(Varying,o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.position = UnityObjectToClipPos(v.vertex);
                o.localNormal = v.normal;
                o.localPosition = v.vertex.xyz;
                return o;
            }
            fixed4 frag(Varying i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                half facet = .74 + .26 * saturate(dot(normalize(i.localNormal), half3(.48,.39,.79)));
                half pulse = 1.0 + _PulseAmp * sin(_Time.y * _TurbulenceSpeed + i.localPosition.y * 12.0);
                half edge = smoothstep(.19,.33,length(i.localPosition.xz)) * .20;
                return fixed4(lerp(_Color.rgb * facet * pulse * _Intensity, _RimColor.rgb, edge), 1);
            }
            ENDCG
        }
    }
}
