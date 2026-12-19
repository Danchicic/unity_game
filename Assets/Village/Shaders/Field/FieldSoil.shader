// Подложка участка поля (практики 12–16). Маска состояний (RGBA: R — вспахано и дальше, G — подготовлено и дальше,
// B — засеяно, A — убрано) смешивает виды почвы: col = lerp(lerp(lerp(lerp(стерня, пашня, R), подготовлено, G), посев, B), убрано, A).
// Борозды пашни — процедурные гребни поперёк рядов: h(x) = sin(2πx/P), наклон нормали ∝ dh/dx = (2π/P)·cos(2πx/P).
// UV0 — метры участка (x, z), UV1 — координаты маски 0..1. Освещение: Ламберт от солнца с тенями + сферические гармоники, туман.
Shader "Village/FieldSoil"
{
    Properties
    {
        _Mask ("Маска состояний (RGBA)", 2D) = "black" {}
        _SoilTex ("Почва (пашня)", 2D) = "white" {}
        _SoilNormal ("Нормали почвы", 2D) = "bump" {}
        _DryTex ("Сухая земля (стерня)", 2D) = "white" {}
        _TileMeters ("Метров на тайл", Float) = 4
        _SoilTint ("Пашня: оттенок", Color) = (0.82, 0.76, 0.7, 1)
        _PreparedTint ("Подготовлено: оттенок", Color) = (0.95, 0.88, 0.8, 1)
        _DryTint ("Стерня: оттенок земли", Color) = (0.85, 0.8, 0.68, 1)
        _StrawColor ("Солома", Color) = (0.86, 0.75, 0.47, 1)
        _CanopyColor ("Посевы издали", Color) = (0.33, 0.52, 0.2, 1)
        _Canopy ("Покрытие посевов 0..1", Range(0, 1)) = 0
        _FurrowPeriod ("Шаг борозд, м", Float) = 0.35
        _FurrowAmp ("Глубина рельефа борозд", Range(0, 2)) = 0.8
        _NormalStrength ("Сила карты нормалей", Range(0, 2)) = 0.7
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry+10" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _Mask_ST;
            float4 _SoilTex_ST;
            float4 _SoilTint, _PreparedTint, _DryTint, _StrawColor, _CanopyColor;
            float _TileMeters, _Canopy, _FurrowPeriod, _FurrowAmp, _NormalStrength;
        CBUFFER_END

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float2 uv0 : TEXCOORD0;
            float2 uv1 : TEXCOORD1;
        };

        float Hash21(float2 p)
        {
            p = frac(p * float2(123.34, 456.21));
            p += dot(p, p + 45.32);
            return frac(p.x * p.y);
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Offset -1, -1

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_Mask); SAMPLER(sampler_Mask);
            TEXTURE2D(_SoilTex); SAMPLER(sampler_SoilTex);
            TEXTURE2D(_SoilNormal); SAMPLER(sampler_SoilNormal);
            TEXTURE2D(_DryTex); SAMPLER(sampler_DryTex);

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float2 meters : TEXCOORD2;
                float2 maskUV : TEXCOORD3;
                float fogCoord : TEXCOORD4;
            };

            Varyings Vert(Attributes v)
            {
                Varyings o;
                VertexPositionInputs p = GetVertexPositionInputs(v.positionOS.xyz);
                o.positionCS = p.positionCS;
                o.positionWS = p.positionWS;
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.meters = v.uv0;
                o.maskUV = v.uv1;
                o.fogCoord = ComputeFogFactor(p.positionCS.z);
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float4 mask = SAMPLE_TEXTURE2D(_Mask, sampler_Mask, i.maskUV);
                float2 m = i.meters;
                float2 tuv = m / max(0.1, _TileMeters);
                half3 soil = SAMPLE_TEXTURE2D(_SoilTex, sampler_SoilTex, tuv).rgb;
                half3 dry = SAMPLE_TEXTURE2D(_DryTex, sampler_DryTex, tuv * 0.8).rgb * _DryTint.rgb;

                // Стерня: обломки стеблей рядами через 0,18 м (ряды вдоль Z = m.y), разорванные шумом.
                float row = frac(m.x / 0.18);
                float stalk = step(0.62, row) * step(0.3, Hash21(floor(float2(m.x / 0.18, m.y * 6.0))));
                half3 stubble = lerp(dry, _StrawColor.rgb * 0.9, stalk * 0.6);

                // Пашня: гребни поперёк рядов, h = sin(2πx/P).
                float ph = 6.2831853 * m.x / max(0.05, _FurrowPeriod);
                float ridge = sin(ph);
                half3 ploughed = soil * _SoilTint.rgb * (0.8 + 0.2 * ridge);

                half3 prepared = soil * _PreparedTint.rgb;
                // Засеяно: строчки сошников через 0,15 м, издали — «зелень» посевов по стадии роста.
                float drill = smoothstep(0.9, 1.0, abs(sin(3.14159265 * m.x / 0.15)));
                half3 sown = prepared * (1.0 - 0.18 * drill);
                float leaf = 0.85 + 0.3 * Hash21(floor(m * 3.0));
                sown = lerp(sown, _CanopyColor.rgb * leaf, _Canopy);

                // Убрано: свежая стерня и валки соломы за комбайном (полосы через 5 м).
                float swath = smoothstep(0.7, 0.95, sin(6.2831853 * m.x / 5.0));
                half3 harvested = lerp(lerp(dry, _StrawColor.rgb, 0.45 * stalk + 0.25), _StrawColor.rgb, swath * 0.7);

                half3 col = stubble;
                col = lerp(col, ploughed, mask.r);
                col = lerp(col, prepared, mask.g);
                col = lerp(col, sown, mask.b);
                col = lerp(col, harvested, mask.a);

                // Нормаль: меш почти плоский, касательные берём мировыми (T = +X, B = +Z).
                half3 nT = UnpackNormal(SAMPLE_TEXTURE2D(_SoilNormal, sampler_SoilNormal, tuv));
                float furrow = mask.r * (1.0 - mask.g) * _FurrowAmp;
                float3 n = normalize(i.normalWS);
                n = normalize(n + float3(nT.x, 0, nT.y) * _NormalStrength * (1.0 - mask.a * 0.5) + float3(-cos(ph) * furrow, 0, 0));

                Light light = GetMainLight(TransformWorldToShadowCoord(i.positionWS));
                half ndl = saturate(dot(n, light.direction));
                half3 lit = col * (light.color * ndl * light.shadowAttenuation * light.distanceAttenuation + SampleSH(n));
                lit = MixFog(lit, i.fogCoord);
                return half4(lit, 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R
            Offset -1, -1

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            float4 Vert(Attributes v) : SV_POSITION { return TransformObjectToHClip(v.positionOS.xyz); }
            half Frag() : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            Offset -1, -1

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            struct V2F
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
            };

            V2F Vert(Attributes v)
            {
                V2F o;
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                return o;
            }

            half4 Frag(V2F i) : SV_Target
            {
                float3 n = normalize(i.normalWS);
                return half4(n, 0);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
