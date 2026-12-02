Shader "PicoArena/Practice Surface"
{
    Properties
    {
        _Color ("Color", Color) = (1, 1, 1, 1)
        _Shade ("Shading", Range(0, 1)) = 0.65
        _RimColor ("Rim Color", Color) = (0.45, 0.95, 1, 1)
        _RimPower ("Rim Power", Range(0.5, 8.0)) = 2.8
        _RimStrength ("Rim Strength", Range(0, 2.0)) = 0.38
        _PulseSpeed ("Pulse Speed", Range(0, 12.0)) = 0.0
        _PulseStrength ("Pulse Strength", Range(0, 0.6)) = 0.0
        _EmissionBoost ("Emission Boost", Range(0, 1.5)) = 0.0
        _HitFlash ("Hit Flash", Range(0, 1)) = 0.0
        _HitFlashColor ("Hit Flash Color", Color) = (1, 0.96, 0.86, 1)
        _TechGridStrength ("Tech Grid Strength", Range(0, 0.5)) = 0.0
        _ScanlineStrength ("Scanline Strength", Range(0, 0.5)) = 0.0
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        Pass
        {
            CGPROGRAM
            #pragma vertex Vertex
            #pragma fragment Fragment
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            fixed4 _Color;
            half _Shade;
            fixed4 _RimColor;
            half _RimPower;
            half _RimStrength;
            half _PulseSpeed;
            half _PulseStrength;
            half _EmissionBoost;
            half _HitFlash;
            fixed4 _HitFlashColor;
            half _TechGridStrength;
            half _ScanlineStrength;

            struct Interpolators
            {
                float4 position : SV_POSITION;
                half3 normal : TEXCOORD0;
                float3 worldPos : TEXCOORD1;
                float2 uv : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Interpolators Vertex(appdata_base vertex)
            {
                Interpolators output;
                UNITY_SETUP_INSTANCE_ID(vertex);
                UNITY_INITIALIZE_OUTPUT(Interpolators, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.position = UnityObjectToClipPos(vertex.vertex);
                output.normal = UnityObjectToWorldNormal(vertex.normal);
                output.worldPos = mul(unity_ObjectToWorld, vertex.vertex).xyz;
                output.uv = vertex.texcoord.xy;
                return output;
            }

            fixed4 Fragment(Interpolators input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                half nLen = length(input.normal);
                half3 normal = nLen > 0.001h ? (input.normal / nLen) : half3(0, 1, 0);
                half3 viewDir = normalize((half3)UnityWorldSpaceViewDir(input.worldPos));

                half3 keyDir = half3(-0.45h, 0.73h, -0.51h);
                half3 fillDir = half3(0.55h, 0.35h, 0.75h);
                half keyLight = saturate(dot(normal, keyDir));
                half fillLight = saturate(dot(normal, fillDir));

                half lighting = lerp(1.0h, 0.34h + 0.66h * keyLight + 0.14h * fillLight, _Shade);
                half3 baseCol = _Color.rgb * lighting;

                half3 halfVec = normalize(keyDir + viewDir);
                half spec = pow(max(0.0001h, saturate(dot(normal, halfVec))), 28.0h) * 0.22h * _Shade;

                half fresnel = pow(max(0.0001h, saturate(1.0h - saturate(dot(normal, viewDir)))), _RimPower);
                half3 rimCol = _RimColor.rgb * (fresnel * _RimStrength);

                half techOverlay = 0.0h;
                if (_TechGridStrength > 0.001h)
                {
                    float2 g = abs(frac(input.uv * 8.0) - 0.5);
                    half lineMask = saturate(1.0h - (half)(min(g.x, g.y) * 26.0));
                    techOverlay += lineMask * _TechGridStrength;
                }
                if (_ScanlineStrength > 0.001h)
                {
                    half scan = 0.5h + 0.5h * sin(input.uv.y * 120.0h - _Time.y * 4.5h);
                    techOverlay += scan * _ScanlineStrength;
                }

                half pulse = 1.0h + sin(_Time.y * _PulseSpeed + input.worldPos.y * 6.0h) * _PulseStrength;
                half3 finalCol = (baseCol + spec + rimCol + _RimColor.rgb * techOverlay + _Color.rgb * _EmissionBoost) * pulse;
                finalCol = lerp(finalCol, _HitFlashColor.rgb * 1.35h, saturate(_HitFlash));
                return fixed4(finalCol, 1.0h);
            }
            ENDCG
        }
    }
}
