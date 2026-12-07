Shader "PicoArena/Practice Surface"
{
    Properties
    {
        _FlatColor ("Flat palette color", Float) = 0
        _FacetContrast ("Facet Contrast", Range(0, 0.25)) = 0
        _Color ("Color", Color) = (1, 1, 1, 1)
        _Shade ("Shading", Range(0, 1)) = 0.65
        _Metallic ("Metallic", Range(0, 1)) = 0.35
        _Smoothness ("Smoothness", Range(0.05, 1)) = 0.58
        _RimColor ("Rim Color", Color) = (0, 0.910, 0.776, 1)
        _RimPower ("Rim Power", Range(0.5, 8.0)) = 2.6
        _RimStrength ("Rim Strength", Range(0, 2.5)) = 0.42
        _PulseSpeed ("Pulse Speed", Range(0, 12.0)) = 0.0
        _PulseStrength ("Pulse Strength", Range(0, 0.6)) = 0.0
        _EmissionBoost ("Emission Boost", Range(0, 2.5)) = 0.0
        _HitFlash ("Hit Flash", Range(0, 1)) = 0.0
        _HitFlashColor ("Hit Flash Color", Color) = (.957, .965, .980, 1)
        _TechGridStrength ("Tech Grid Strength", Range(0, 0.5)) = 0.0
        _ScanlineStrength ("Scanline Strength", Range(0, 0.5)) = 0.0
        _FloorMode ("Arena Floor Mode", Range(0, 1)) = 0.0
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
            half _FlatColor;
            half _FacetContrast;
            half _Shade;
            half _Metallic;
            half _Smoothness;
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
            half _FloorMode;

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
                if (_FlatColor > 0.5h)
                    return fixed4(_Color.rgb, 1.0h);

                half nLen = length(input.normal);
                half3 normal = nLen > 0.001h ? (input.normal / nLen) : half3(0, 1, 0);
                half3 viewDir = normalize((half3)UnityWorldSpaceViewDir(input.worldPos));
                half ndotv = saturate(dot(normal, viewDir));

                // Studio 3-point + hemisphere cyber-stadium lighting rig
                half3 keyDir = normalize(half3(-0.38h, 0.78h, -0.48h));
                half3 fillDir = normalize(half3(0.62h, 0.36h, 0.69h));
                half3 backDir = normalize(half3(0.15h, 0.52h, 0.84h));

                if (_FacetContrast > 0.0h)
                {
                    half facetLight = 0.5h + 0.5h * dot(normal, keyDir);
                    return fixed4(_Color.rgb * lerp(1.0h - _FacetContrast, 1.0h, facetLight), 1.0h);
                }

                half keyNdotL = saturate(dot(normal, keyDir));
                half fillNdotL = saturate(dot(normal, fillDir));
                half backNdotL = saturate(dot(normal, backDir));

                // Hemisphere sky/ground bounce for sculptural depth
                half hemi = normal.y * 0.5h + 0.5h;
                half3 skyBounce = half3(.30h,.31h,.33h);
                half3 groundBounce = lerp(half3(.12h,.13h,.15h), _RimColor.rgb * 0.26h, 0.35h);
                half3 ambient = lerp(groundBounce, skyBounce, hemi);

                // Subtle ground-proximity AO so armored legs & columns feel grounded
                half heightAo = lerp(0.84h, 1.0h, saturate((half)input.worldPos.y * 0.85h));
                half3 litDiffuse = ambient * 0.58h + half3(.957h,.965h,.980h) * (keyNdotL * 0.74h)
                    + half3(.89h,.91h,.94h) * (fillNdotL * 0.24h)
                    + _RimColor.rgb * (backNdotL * 0.14h);
                half3 baseCol = _Color.rgb * lerp(half3(1, 1, 1), litDiffuse * heightAo, _Shade);

                // Dual-lobe metallic + clearcoat specular reflection (pseudo-IBL MatCap sheen)
                half3 halfKey = normalize(keyDir + viewDir);
                half3 halfFill = normalize(fillDir + viewDir);
                half specPower = lerp(14.0h, 96.0h, _Smoothness);
                half specKey = pow(max(0.0001h, saturate(dot(normal, halfKey))), specPower);
                half specFill = pow(max(0.0001h, saturate(dot(normal, halfFill))), specPower * 0.55h);
                half3 reflDir = reflect(-viewDir, normal);
                half envBand = smoothstep(0.05h, 0.85h, reflDir.y) * 0.55h + pow(saturate(abs(reflDir.x) * 0.65h + saturate(reflDir.y) * 0.5h), 4.0h) * 0.35h;

                half3 specTint = lerp(half3(.957h,.965h,.980h), _Color.rgb * 1.15h + 0.15h, _Metallic);
                half3 specCol = specTint * (specKey * (0.42h + _Smoothness * 0.45h) + specFill * 0.18h) * _Shade;
                half3 envCol = lerp(_RimColor.rgb * 0.32h, half3(.78h,.79h,.81h), saturate(reflDir.y)) * envBand * (_Metallic * 0.55h + _Smoothness * 0.25h) * _Shade;

                // Fresnel neon edge rim
                half fresnel = pow(max(0.0001h, saturate(1.0h - ndotv)), _RimPower);
                half3 rimCol = _RimColor.rgb * (fresnel * _RimStrength);

                // Optional reflective cyber-arena floor pattern
                half3 floorFx = half3(0, 0, 0);
                if (_FloorMode > 0.5h)
                {
                    float2 wp = input.worldPos.xz;
                    float edge = abs(frac((wp.y - 1.55 - abs(wp.x) * 0.325) * 0.62) - 0.5);
                    half facet = 1.0h - smoothstep(0.008h, 0.029h, (half)edge);
                    half side = smoothstep(1.32h, 1.78h, (half)wp.y);
                    half3 tint = lerp(half3(0.0h,.910h,.776h), half3(1.0h,.290h,.149h), side);
                    half fade = exp(-length(wp - float2(0.0, 1.55)) * 0.12h);
                    floorFx = (half3(.957h,.965h,.980h) * facet * 0.053h + tint * (0.025h + fresnel * 0.075h)) * fade;
                }

                // Micro-tech panel grid & holographic scanlines
                half techOverlay = 0.0h;
                if (_TechGridStrength > 0.001h)
                {
                    float2 g = abs(frac(input.uv * 10.0) - 0.5);
                    half lineMask = smoothstep(0.045h, 0.012h, (half)min(g.x, g.y));
                    techOverlay += lineMask * _TechGridStrength;
                }
                if (_ScanlineStrength > 0.001h)
                {
                    half scan = 0.5h + 0.5h * sin(input.worldPos.y * 52.0h - _Time.y * 5.2h);
                    techOverlay += scan * _ScanlineStrength;
                }

                half pulse = 1.0h + sin(_Time.y * _PulseSpeed + input.worldPos.y * 5.5h) * _PulseStrength;
                half3 finalCol = (baseCol + specCol + envCol + rimCol + floorFx + _RimColor.rgb * techOverlay + _Color.rgb * _EmissionBoost) * pulse;
                finalCol = lerp(finalCol, _HitFlashColor.rgb * 1.45h + _RimColor.rgb * 0.35h, saturate(_HitFlash));
                return fixed4(finalCol, 1.0h);
            }
            ENDCG
        }
    }
}
