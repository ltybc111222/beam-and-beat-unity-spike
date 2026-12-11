// Пыль в воздухе, перенос частиц веб-стенда (web/src/render/shaders/particles.ts) без compute и без CPU:
// сетка из N неподвижных квадов, всё движение считается в вершинном шейдере из семени частицы и времени.
//  - Объём — коробка _DustCenter ± _DustSize/2. Решётка частиц мировая (период = размер коробки), поэтому
//    коробка может ездить за героем, а пылинки стоят в мире; у граней коробки они гаснут, перескок не виден.
//  - Жизнь как у веба: 4–10 с, вспыхивает и гаснет по синусу; на новом цикле пылинка рождается в новом месте.
//  - Дрейф: тёплый воздух тянет вверх, вихри качают в стороны, около 3 см/с.
//  - Светится только там, где есть свет: факел (1/d², глобальные _BB_TorchPos/_BB_TorchColor) и столб под щелью
//    потолка (_BB_SkySlit, _BB_SkyDir, _BB_SkyColor). Тёмная пылинка схлопывается в вершинном шейдере и не стоит
//    ничего в пикселях.
//  - Размер не меньше ~1,4 пикселя, иначе с камеры в 20+ м пыль пропадает; ближе 2 м к камере гаснет.
Shader "BeamBeat/Dust"
{
    Properties
    {
        _DustCenter("Box center", Vector) = (0, 1.9, 0, 0)
        _DustSize("Box size", Vector) = (9, 3.6, 9, 0)
        _TorchGain("Torch gain", Float) = 0.12
        _SkyGain("Shaft gain", Float) = 0.1
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent" "IgnoreProjector" = "True" }

        Pass
        {
            Name "Dust"
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            ZWrite Off
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            float4 _BB_TorchPos;
            float4 _BB_TorchColor;
            float4 _BB_SkySlit;   // minX, maxX, minZ, maxZ щели потолка (Unity)
            float4 _BB_SkyDir;    // xyz — направление света из щели (вниз), w — высота щели
            float4 _BB_SkyColor;

            CBUFFER_START(UnityPerMaterial)
                float4 _DustCenter;
                float4 _DustSize;
                float _TorchGain;
                float _SkyGain;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 corner : TEXCOORD0;
                float4 seed : TEXCOORD1;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half3 color : TEXCOORD0;
                half2 q : TEXCOORD1;
            };

            float3 Hash3(float3 p)
            {
                p = frac(p * float3(0.1031, 0.1030, 0.0973));
                p += dot(p, p.yxz + 33.33);
                return frac((p.xxy + p.yxx) * p.zyx);
            }

            float Slit(float3 w)
            {
                // проекция точки вдоль луча из щели обратно на её плоскость: внутри прямоугольника — в столбе
                float up = _BB_SkyDir.w - w.y;
                if (up <= 0.0) return 0.0;
                float3 ps = w - _BB_SkyDir.xyz * (up / max(-_BB_SkyDir.y, 0.05));
                float2 inX = smoothstep(float2(-0.4, 0.4), float2(0.0, 0.0), float2(ps.x - _BB_SkySlit.x, _BB_SkySlit.y - ps.x));
                float2 inZ = smoothstep(float2(-0.4, 0.4), float2(0.0, 0.0), float2(ps.z - _BB_SkySlit.z, _BB_SkySlit.w - ps.z));
                return saturate(min(min(inX.x, inX.y), min(inZ.x, inZ.y)));
            }

            Varyings Vert(Attributes input)
            {
                Varyings o;
                float s = input.seed.w;
                float t = _Time.y;
                float rate = 0.1 + 0.16 * s;
                float phase = t * rate + input.seed.x;
                float cycle = floor(phase);
                float life = phase - cycle;
                float age = life / rate;

                float3 size = _DustSize.xyz;
                float3 lo = _DustCenter.xyz - size * 0.5;
                float3 r = Hash3(input.seed.xyz * 17.0 + cycle * 0.6180339);
                float3 drift = 0.03 * age * float3(sin(t * 0.31 + s * 6.28), 0.25 + 0.4 * sin(t * 0.23 + s * 2.0), cos(t * 0.27 + s * 3.1));
                float3 w = lo + frac((r * size + drift - lo) / size) * size;

                float3 toEdge = min(w - lo, lo + size - w);
                float edge = saturate(min(min(toEdge.x, toEdge.y), toEdge.z) / 0.6);

                float3 L = _BB_TorchPos.xyz - w;
                float3 light = _BB_TorchColor.rgb * (_TorchGain / max(dot(L, L), 0.4)) + _BB_SkyColor.rgb * (_SkyGain * Slit(w));
                float fade = sin(3.14159 * life);
                float tw = 0.55 + 0.45 * sin(t * (2.0 + s * 5.0) + s * 40.0);
                float dist = length(w - GetCameraPositionWS());
                float near = smoothstep(0.7, 2.0, dist);
                float3 col = light * (fade * tw * near * edge);

                if (max(col.r, max(col.g, col.b)) < 0.002)
                {
                    // тёмная пылинка: вырожденный квад вне кадра, растеризатор отбрасывает его даром
                    o.positionCS = float4(-2.0, -2.0, -2.0, 1.0);
                    o.color = 0;
                    o.q = 0;
                    return o;
                }

                // размер в мире одного пикселя на этом расстоянии: dist · 2 / (фокус · высота цели)
                float pixel = dist * 2.0 / (abs(UNITY_MATRIX_P._m11) * _ScreenParams.y);
                float hs = max(0.005 + 0.008 * s, pixel * 0.7);
                float3 right = UNITY_MATRIX_V[0].xyz;
                float3 upv = UNITY_MATRIX_V[1].xyz;
                float3 corner = (right * input.corner.x + upv * input.corner.y) * hs;
                o.positionCS = TransformWorldToHClip(w + corner);
                o.color = (half3)col;
                o.q = (half2)input.corner;
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                half a = max(1.0h - dot(input.q, input.q), 0.0h);
                return half4(input.color * (a * a), 0.0h);
            }
            ENDHLSL
        }
    }
}
