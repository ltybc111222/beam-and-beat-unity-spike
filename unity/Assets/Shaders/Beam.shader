// Луч фокусировки (HallBeam). Каждый отрезок пути — коробка-оболочка вокруг оси. Яркость — интеграл гауссовой
// плотности пучка вдоль луча зрения (16 шагов внутри цилиндра оболочки): сбоку луч мягкий по контуру, а вдоль
// него (вид из зала) путь сквозь пучок длинный и луч читается плотным стержнем, а не пустым конусом.
// Поверх — тонкая ось (3–4 пикселя на любом расстоянии), по ней бегут блики от фонаря к цели: видно, куда идёт луч. Отрезки
// с vertexColor.b < 1 — блики (линза, зеркало, точка, куда луч пришёл). Пока кристалл заряжается, ось пульсирует,
// а пятно на конце синеет (_Hit). Концы отрезков: мягкие (гауссов спад за концом) или жёсткие (стык с соседом).
// Глубину не пишет и не читает: перед лучом закрывают ближние грани оболочки.
Shader "BeamBeat/Beam"
{
    Properties
    {
        [HDR] _Color("Color", Color) = (1, 0.62, 0.32, 1)
        [HDR] _HitColor("Hit color", Color) = (0.35, 0.8, 1, 1)
        _Gain("Gain", Float) = 1
        _Hit("Hit", Range(0, 1)) = 0
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent" "IgnoreProjector" = "True" }

        Pass
        {
            Name "Beam"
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

            CBUFFER_START(UnityPerMaterial)
                float4 _Color;
                float4 _HitColor;
                float _Gain;
                float _Hit;
            CBUFFER_END

            // должны совпадать с HallBeam.Hull и HallBeam.MinDrawRadius
            #define HULL 1.8
            #define MIN_DRAW 0.04
            #define STEPS 16

            // uv0: начало оси и радиус там; uv1: конец оси и радиус;
            // color: r — мягкое начало, g — мягкий конец, b — 1 луч, 0,5 пятно на конце, 0 блик; a — яркость
            // uv2.x: путь вдоль луча от фонаря до начала отрезка, м
            struct Attributes { float4 positionOS : POSITION; float4 a : TEXCOORD0; float4 b : TEXCOORD1; float2 path : TEXCOORD2; float4 color : COLOR; };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float4 a : TEXCOORD1;
                float4 b : TEXCOORD2;
                float4 flags : TEXCOORD3;
                float path : TEXCOORD4;
            };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.a = input.a;
                o.b = input.b;
                o.flags = input.color;
                o.path = input.path.x;
                return o;
            }

            // плотность пучка в точке по оси s и расстоянию до оси²: гауссов профиль, за мягким концом — спад
            float Density(float s, float perp2, float len, float4 ra, float4 rb, float softA, float softB)
            {
                float sc = clamp(s, 0.0, len);
                float over = s - sc;
                // жёсткий конец: за ним плотности нет (её даёт соседний отрезок)
                float keep = s < 0.0 ? softA : (s > len ? softB : 1.0);
                float r = max(lerp(ra.w, rb.w, sc / max(len, 1e-4)), 0.025);
                float g = exp(-2.0 * (perp2 + over * over) / (r * r));
                // энергия та же, сечение меньше — ярче; 1/r нормирует поперечный интеграл (√(π/2)·r) к пику
                float density = clamp(0.45 / max(r, 0.05), 1.0, 9.0);
                return keep * g * density * 0.8 / r;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float3 ro = GetCameraPositionWS();
                float3 rd = normalize(i.positionWS - ro);
                float3 a = i.a.xyz;
                float3 ab = i.b.xyz - a;
                float len = length(ab);
                float3 u = len > 1e-3 ? ab / len : float3(0.0, 1.0, 0.0);
                len = len > 1e-3 ? len : 0.0;
                float softA = i.flags.r, softB = i.flags.g, kind = i.flags.b;
                float ra = max(i.a.w, MIN_DRAW), rb = max(i.b.w, MIN_DRAW);
                float R = HULL * max(ra, rb);

                // отрезок луча зрения внутри оболочки: слой вдоль оси ∩ цилиндр радиуса R
                float3 w = ro - a;
                float wu = dot(w, u), bu = dot(rd, u), wr = dot(w, rd);
                float lo = -HULL * ra * softA, hi = len + HULL * rb * softB;
                float t0 = 0.0, t1 = 1e4;
                if (abs(bu) > 1e-5)
                {
                    float ta = (lo - wu) / bu, tb = (hi - wu) / bu;
                    t0 = max(t0, min(ta, tb));
                    t1 = min(t1, max(ta, tb));
                }
                else if (wu < lo || wu > hi)
                {
                    return 0;
                }
                float A = 1.0 - bu * bu;
                float B = wr - wu * bu;
                float C = dot(w, w) - wu * wu - R * R;
                if (A > 1e-5)
                {
                    float disc = B * B - A * C;
                    if (disc <= 0.0) return 0;
                    float sq = sqrt(disc);
                    t0 = max(t0, (-B - sq) / A);
                    t1 = min(t1, (-B + sq) / A);
                }
                else if (C > 0.0)
                {
                    return 0;
                }
                if (t1 <= t0) return 0;

                // интеграл плотности; сдвиг шагов шумом по пикселю убирает полосы
                float jitter = frac(52.9829189 * frac(dot(i.positionCS.xy, float2(0.06711056, 0.00583715))));
                float dt = (t1 - t0) / STEPS;
                float acc = 0.0;
                [unroll]
                for (int k = 0; k < STEPS; k++)
                {
                    float t = t0 + (k + jitter) * dt;
                    float3 q = w + rd * t;
                    float s = dot(q, u);
                    float3 perp = q - u * s;
                    acc += Density(s, dot(perp, perp), len, i.a, i.b, softA, softB);
                }
                acc *= dt;
                // сбоку пик ≈ 1, вдоль луча — до ~8: стержень ярче, но не выжигает кадр
                float body = acc / (1.0 + 0.12 * acc);

                float3 col;
                if (kind > 0.75)
                {
                    // ось главного луча: ближайшая точка оси к лучу зрения, ширина ~2–3 пикселя на любом расстоянии
                    float den = max(A, 1e-4);
                    float s = clamp((wu - bu * wr) / den, 0.0, len);
                    float3 p = a + u * s;
                    float tv = max(dot(p - ro, rd), 0.0);
                    float3 off = p - (ro + rd * tv);
                    float rc = max(0.006, 0.0022 * tv);
                    float core = exp(-2.0 * dot(off, off) / (rc * rc));
                    // по оси бегут блики от фонаря к цели (4 м/с, через 2,5 м): направление видно, даже когда луч
                    // уходит от камеры и сжат в короткий штрих
                    float run = frac((i.path + s) / 2.5 - _Time.y * 1.6);
                    float dash = 0.55 + 1.6 * smoothstep(0.75, 0.97, run) * (1.0 - smoothstep(0.97, 1.0, run));
                    float pulse = 1.0 + 1.2 * _Hit * (0.5 + 0.5 * sin(_Time.y * 9.0));
                    float3 coreCol = lerp(_Color.rgb, float3(1.0, 0.95, 0.85), 0.5);
                    col = _Color.rgb * body + coreCol * (0.9 * core * dash * pulse);
                }
                else if (kind > 0.25)
                {
                    // пятно там, куда луч пришёл: синеет, когда кристалл заряжается
                    col = lerp(_Color.rgb, _HitColor.rgb, _Hit) * body;
                }
                else
                {
                    col = _Color.rgb * body;
                }
                return half4(col * (i.flags.a * _Gain), 0.0);
            }
            ENDHLSL
        }
    }
}
