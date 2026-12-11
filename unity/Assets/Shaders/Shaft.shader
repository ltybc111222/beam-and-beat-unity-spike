// Столб света под щелью верхнего света: объём рисуется ближними гранями наклонной призмы (LightShaft), а яркость
// считается аналитически — длина пути луча зрения внутри призмы × плотность × цвет неба. Призма в координатах со
// сдвигом вдоль направления света (q.xz = p.xz − k·(p.y − верх)) — это коробка, поэтому пересечение — метод плит,
// плюс плоскость стены торца. Края мягкие, плотность чуть дышит (медленный шум), к полу гаснет.
// Глубину сцены не читает: перед объёмом закрывает Z-тест ближних граней, за предметами внутри столба путь не
// обрезается (в зале там только постамент кристалла).
Shader "BeamBeat/Shaft"
{
    Properties
    {
        _Density("Density", Float) = 0.02
        _ShaftLimits("Bottom, wall z, edge softness", Vector) = (0.05, 100, 0.8, 0)
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent-10" "IgnoreProjector" = "True" }

        Pass
        {
            Name "Shaft"
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            ZWrite Off
            ZTest LEqual
            Cull Back

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            float4 _BB_SkySlit;   // minX, maxX, minZ, maxZ щели (Unity)
            float4 _BB_SkyDir;    // xyz направление света, w высота щели
            float4 _BB_SkyColor;

            CBUFFER_START(UnityPerMaterial)
                float _Density;
                float4 _ShaftLimits;  // x: низ столба, y: z стены торца (столб не заходит за неё), z: мягкость краёв, м
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; };
            struct Varyings { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                return o;
            }

            float Hash2(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }

            float VNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(Hash2(i), Hash2(i + float2(1, 0)), u.x), lerp(Hash2(i + float2(0, 1)), Hash2(i + float2(1, 1)), u.x), u.y);
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float top = _BB_SkyDir.w;
                float2 k = _BB_SkyDir.xz / min(_BB_SkyDir.y, -0.05);
                float3 o = GetCameraPositionWS();
                float3 r = input.positionWS - o;
                // в сдвинутых координатах столб — коробка
                float2 qo = o.xz - k * (o.y - top);
                float2 qr = r.xz - k * r.y;
                float3 lo = float3(_BB_SkySlit.x, _ShaftLimits.x, _BB_SkySlit.z);
                float3 hi = float3(_BB_SkySlit.y, top, _BB_SkySlit.w);
                float3 ro = float3(qo.x, o.y, qo.y);
                float3 rd = float3(qr.x, r.y, qr.y);
                float3 inv = 1.0 / (abs(rd) > 1e-5 ? rd : 1e-5);
                float3 t0 = (lo - ro) * inv;
                float3 t1 = (hi - ro) * inv;
                float tin = max(max(max(min(t0.x, t1.x), min(t0.y, t1.y)), min(t0.z, t1.z)), 0.0);
                float tout = min(min(max(t0.x, t1.x), max(t0.y, t1.y)), max(t0.z, t1.z));
                // стена торца: столб не заходит за неё
                if (r.z > 1e-5) tout = min(tout, (_ShaftLimits.y - o.z) / r.z);
                float len = max(tout - tin, 0.0) * length(r);
                if (len <= 0.0) return 0;

                // середина пути: по ней мягкие края, затухание к полу и дыхание плотности
                float tm = 0.5 * (tin + tout);
                float3 m = o + r * tm;
                float2 qm = m.xz - k * (m.y - top);
                float soft = _ShaftLimits.z;
                float2 dl = min(qm - _BB_SkySlit.xz, _BB_SkySlit.yw - qm);
                float edge = smoothstep(0.0, soft, dl.x) * smoothstep(0.0, soft, dl.y);
                float floorFade = lerp(0.45, 1.0, saturate((m.y - _ShaftLimits.x) / (top - _ShaftLimits.x)));
                float t = _Time.y;
                float breath = 0.75 + 0.5 * VNoise(qm * 0.7 + float2(t * 0.05, m.y * 0.15 - t * 0.03));
                float3 col = _BB_SkyColor.rgb * (_Density * len * edge * floorFade * breath);
                return half4(col, 0.0);
            }
            ENDHLSL
        }
    }
}
