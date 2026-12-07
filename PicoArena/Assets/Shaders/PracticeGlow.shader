Shader "PicoArena/Practice Glow"
{
    Properties
    {
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend ("Destination Blend", Float) = 1
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 0
        _PrismTrail ("Use ribbon vertex colors", Float) = 0
        _GroundGlint ("Ground glint UV mask", Float) = 0
        _Color ("Color and opacity", Color) = (1, 1, 1, 0.4)
        _FresnelPower ("Fresnel Power", Range(0.5, 6.0)) = 2.0
        _FresnelBoost ("Fresnel Boost", Range(0, 3.0)) = 0.0
        _PulseSpeed ("Pulse Speed", Range(0, 14.0)) = 0.0
        _PulseAmount ("Pulse Amount", Range(0, 0.5)) = 0.0
        _ScanlineDensity ("Scanline Density", Range(0, 80.0)) = 0.0
        _ScanlineStrength ("Scanline Strength", Range(0, 0.5)) = 0.0
        _SoftGlow ("Soft Radial Bloom Mode", Range(0, 1)) = 0.0
        _SoftFalloff ("Soft Bloom Falloff", Range(0.8, 6.0)) = 2.6
    }
    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Pass
        {
            ZWrite Off
            Cull [_Cull]
            Blend SrcAlpha [_DstBlend], One OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex Vertex
            #pragma fragment Fragment
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            fixed4 _Color;
            half _PrismTrail;
            half _GroundGlint;
            struct GlowVertex
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 texcoord : TEXCOORD0;
                fixed4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            half _FresnelPower;
            half _FresnelBoost;
            half _PulseSpeed;
            half _PulseAmount;
            half _ScanlineDensity;
            half _ScanlineStrength;
            half _SoftGlow;
            half _SoftFalloff;

            struct Interpolators
            {
                float4 position : SV_POSITION;
                half3 normal : TEXCOORD0;
                float3 worldPos : TEXCOORD1;
                float2 uv : TEXCOORD2;
                fixed4 color : COLOR;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Interpolators Vertex(GlowVertex vertex)
            {
                Interpolators output;
                UNITY_SETUP_INSTANCE_ID(vertex);
                UNITY_INITIALIZE_OUTPUT(Interpolators, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.position = UnityObjectToClipPos(vertex.vertex);
                output.normal = UnityObjectToWorldNormal(vertex.normal);
                output.worldPos = mul(unity_ObjectToWorld, vertex.vertex).xyz;
                output.uv = vertex.texcoord.xy;
                output.color = vertex.color;
                return output;
            }

            fixed4 Fragment(Interpolators input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                if (_PrismTrail > 0.5h)
                {
                    fixed4 tint = _Color * input.color;
                    tint.a *= smoothstep(0, .24, 1.0 - abs(input.uv.y * 2.0 - 1.0));
                    return tint;
                }
                if (_GroundGlint > 0.5h)
                {
                    float2 p = abs(input.uv * 2.0 - 1.0);
                    half falloff = saturate(1.0 - max(p.x * .72 + p.y * .64, p.x));
                    return fixed4(_Color.rgb, _Color.a * falloff * falloff);
                }
                half nLen = length(input.normal);
                half3 viewDir = normalize((half3)UnityWorldSpaceViewDir(input.worldPos));
                half ndotv = nLen > 0.001h ? abs(dot(input.normal / nLen, viewDir)) : 1.0h;

                half fresnel = pow(max(0.0001h, saturate(1.0h - ndotv)), _FresnelPower);
                half edgeFactor = 1.0h + fresnel * _FresnelBoost;
                half pulse = 1.0h + sin(_Time.y * _PulseSpeed + input.worldPos.y * 5.0h) * _PulseAmount;
                half scan = 1.0h - _ScanlineStrength * (0.5h + 0.5h * sin(input.worldPos.y * _ScanlineDensity - _Time.y * 6.0h));

                fixed4 col = _Color;

                // Soft zero-edge radial bloom mode (authentic HDR-like glow without hard sphere edges!)
                if (_SoftGlow > 0.5h)
                {
                    half radial = pow(max(0.0001h, ndotv), _SoftFalloff);
                    half innerCore = pow(max(0.0001h, ndotv), _SoftFalloff * 2.1h);
                    col.rgb = lerp(col.rgb * 1.15h, col.rgb + half3(0.45h, 0.45h, 0.45h), innerCore * 0.65h) * pulse;
                    col.a = saturate(col.a * radial * 1.65h * pulse);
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
