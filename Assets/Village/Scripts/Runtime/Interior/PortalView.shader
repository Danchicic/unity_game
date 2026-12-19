// Поверхность портала: показывает RenderTexture камеры портала в экранных координатах.
// Камера портала смотрит с той же проекцией, что и камера игрока, поэтому пиксель (x, y) экрана
// берётся из того же (x, y) текстуры: uv = screenPos.xy / screenPos.w.
// _Idle = 1 — «нет связи» (вторая сцена ещё не загружена): тёплое мерцание вместо вида.
Shader "Village/PortalView"
{
    Properties
    {
        _MainTex ("Вид из портала (RenderTexture)", 2D) = "black" {}
        _Tint ("Оттенок", Color) = (1, 1, 1, 1)
        _EdgeColor ("Свечение кромки", Color) = (1, 0.75, 0.4, 1)
        _Size ("Размер проёма, м (x, y)", Vector) = (1, 2, 0, 0)
        _Idle ("Нет связи", Range(0, 1)) = 0
        _Fade ("Затемнение", Range(0, 1)) = 0
        _FlipY ("Перевернуть по вертикали", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float4 _MainTex_ST;
            half4 _Tint;
            half4 _EdgeColor;
            float4 _Size;
            half _Idle;
            half _Fade;
            half _FlipY;
        CBUFFER_END
        ENDHLSL

        Pass
        {
            Name "PortalView"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct Varyings { float4 positionCS : SV_POSITION; float4 screenPos : TEXCOORD0; float2 uv : TEXCOORD1; };

            Varyings Vert(Attributes v)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.screenPos = ComputeScreenPos(o.positionCS);
                o.uv = v.uv;
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float2 suv = i.screenPos.xy / i.screenPos.w;
                if (_FlipY > 0.5) suv.y = 1.0 - suv.y;
                half3 view = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, suv).rgb * _Tint.rgb;

                float t = _Time.y;
                half3 idle = _EdgeColor.rgb * (0.22 + 0.12 * sin(t * 2.5 + i.uv.y * 5.0) + 0.06 * sin(t * 7.0 + i.uv.x * 11.0));
                half3 c = lerp(view, idle, _Idle);

                // Кромка светится: расстояние до ближайшего края проёма в метрах (uv размечены в метрах).
                float2 e = min(i.uv, _Size.xy - i.uv);
                half edge = saturate(1.0 - min(e.x, e.y) / 0.07);
                c += _EdgeColor.rgb * edge * edge * (0.55 + 0.25 * sin(t * 4.0));
                c *= 1.0 - _Fade;
                return half4(c, 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            struct Attributes { float4 positionOS : POSITION; };
            float4 Vert(Attributes v) : SV_POSITION { return TransformObjectToHClip(v.positionOS.xyz); }
            half Frag() : SV_Target { return 0; }
            ENDHLSL
        }
    }
}
