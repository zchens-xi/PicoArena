Shader "PicoArena/Practice Glow"
{
    Properties
    {
        _Color ("Color and opacity", Color) = (1, 1, 1, 0.4)
        _FresnelPower ("Fresnel Power", Range(0.5, 6.0)) = 2.0
        _FresnelBoost ("Fresnel Boost", Range(0, 2.5)) = 0.0
        _PulseSpeed ("Pulse Speed", Range(0, 12.0)) = 0.0
        _PulseAmount ("Pulse Amount", Range(0, 0.5)) = 0.0
        _ScanlineDensity ("Scanline Density", Range(0, 80.0)) = 0.0
        _ScanlineStrength ("Scanline Strength", Range(0, 0.5)) = 0.0
        _HexMode ("Hex Shield Mode", Range(0, 1)) = 0.0
        _HexScale ("Hex Density", Range(2, 24)) = 7.5
        _RippleOrigin ("Ripple Origin UV", Vector) = (0.5, 0.5, 0, 0)
        _RippleAge ("Ripple Age", Float) = -10.0
        _CrackAmount ("Crack Amount", Range(0, 1)) = 0.0
        _CrackColor ("Crack Color", Color) = (1, 0.32, 0.24, 1)
        _TrailFade ("Trail UV Fade", Range(0, 1)) = 0.0
    }
    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Pass
        {
            ZWrite Off
            Cull Off
            Blend SrcAlpha One, One OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex Vertex
            #pragma fragment Fragment
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            fixed4 _Color;
            half _FresnelPower;
            half _FresnelBoost;
            half _PulseSpeed;
            half _PulseAmount;
            half _ScanlineDensity;
            half _ScanlineStrength;
            half _HexMode;
            half _HexScale;
            float4 _RippleOrigin;
            float _RippleAge;
            half _CrackAmount;
            fixed4 _CrackColor;
            half _TrailFade;

            struct Interpolators
            {
                float4 position : SV_POSITION;
                half3 normal : TEXCOORD0;
                float3 worldPos : TEXCOORD1;
                float2 uv : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            float HexDist(float2 p)
            {
                p = abs(p);
                float c = dot(p, float2(0.5, 0.8660254));
                return max(c, p.x);
            }

            float4 HexCoords(float2 uv)
            {
                float2 r = float2(1.0, 1.7320508);
                float2 h = r * 0.5;
                float2 a = uv - r * floor(uv / r) - h;
                float2 b = (uv - h) - r * floor((uv - h) / r) - h;
                float2 gv = dot(a, a) < dot(b, b) ? a : b;
                float dist = 0.5 - HexDist(gv);
                float2 id = uv - gv;
                return float4(gv.x, gv.y, dist, frac(sin(dot(id, float2(127.1, 311.7))) * 43758.5453));
            }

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
                half3 viewDir = normalize((half3)UnityWorldSpaceViewDir(input.worldPos));
                half ndotv = nLen > 0.001h ? abs(dot(input.normal / nLen, viewDir)) : 1.0h;

                half fresnel = pow(max(0.0001h, saturate(1.0h - ndotv)), _FresnelPower);
                half edgeFactor = 1.0h + fresnel * _FresnelBoost;
                half pulse = 1.0h + sin(_Time.y * _PulseSpeed + input.worldPos.y * 5.0h) * _PulseAmount;
                half scan = 1.0h - _ScanlineStrength * (0.5h + 0.5h * sin(input.worldPos.y * _ScanlineDensity - _Time.y * 6.0h));

                fixed4 col = _Color;

                if (_HexMode > 0.5h)
                {
                    float4 hx = HexCoords(input.uv * _HexScale);
                    half border = smoothstep(0.09h, 0.015h, (half)hx.z);
                    half cellShimmer = 0.85h + 0.15h * sin(_Time.y * 3.5h + (half)hx.w * 18.0h);

                    half ripple = 0.0h;
                    if (_RippleAge >= 0.0 && _RippleAge < 1.2)
                    {
                        float distR = length(input.uv - _RippleOrigin.xy);
                        float rad = _RippleAge * 2.5;
                        float rippleDelta = (distR - rad) * 8.5;
                        ripple = (half)(exp(-(rippleDelta * rippleDelta)) * saturate(1.0 - _RippleAge * 1.1));
                    }

                    half crack = 0.0h;
                    if (_CrackAmount > 0.01h)
                    {
                        float2 centered = input.uv - float2(0.5, 0.5);
                        float angle = atan2(centered.y, centered.x);
                        float branch = abs(sin(angle * 7.0 + hx.w * 9.0 + length(centered) * 14.0));
                        half vein = smoothstep(0.08h, 0.0h, (half)branch) * step(1.0h - _CrackAmount, (half)hx.w + 0.25h);
                        crack = saturate(vein + border * _CrackAmount * 0.45h);
                    }

                    half hexGlow = (0.35h + border * 1.35h + ripple * (1.1h + border * 1.4h)) * cellShimmer;
                    col.rgb = lerp(col.rgb * hexGlow * edgeFactor * pulse * scan, _CrackColor.rgb * 1.85h, crack * 0.82h);
                    col.a = saturate((col.a * (0.55h + border * 0.95h + fresnel * 0.65h) + ripple * 0.45h + crack * 0.35h) * pulse);
                    return col;
                }

                if (_TrailFade > 0.5h)
                {
                    half lengthFade = pow(max(0.0001h, saturate((half)input.uv.x)), 1.45h);
                    half spine = 1.0h - abs((half)input.uv.y * 2.0h - 1.0h);
                    half core = pow(max(0.0001h, saturate(spine)), 1.6h);
                    col.rgb *= (0.75h + core * 1.45h) * pulse;
                    col.a = saturate(col.a * lengthFade * (0.35h + core * 0.85h));
                    return col;
                }

                col.rgb *= edgeFactor * pulse * scan;
                col.a = saturate(col.a * (1.0h + fresnel * _FresnelBoost * 0.45h) * pulse * scan);
                return col;
            }
            ENDCG
        }
    }
}
