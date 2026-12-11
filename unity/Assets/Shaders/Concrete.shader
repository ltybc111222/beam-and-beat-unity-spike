// Бетон уровней: штатный PBR URP (UniversalFragmentPBR, тени и все источники как у Lit) и свет фотонов картой свечения
// в атласе (uv0), как у LitPhoton. Вместо одного шума на всё — классы материала и крупный рисунок по геометрии:
//  _CLASS_FLOOR    — пол: плиты 1,8 × 1,8 м с пропилами, у каждой свой тон; лужи маской (гладкие, с отражением воды);
//  _CLASS_FORMWORK — стены щитовой опалубки: щиты 1,8 × 0,9 м (модуль уровней: пролёты кратны 1,8, высоты 0,9),
//                    тонкие стыки, по шесть отверстий от стяжек, у каждого щита свой тон, оттенок и шероховатость;
//  _CLASS_PYLON    — гладкий монолит: литой бетон без пор, швы заливки через 1,8 м, рёбра чуть сбиты;
//  _CLASS_STONE    — полированный камень: тёплый тёмный, с бликом, барабаны по 0,9 м, светлые прожилки;
//  _CLASS_SMOOTH   — светлый гладкий бетон (плиты, двери): еле заметные щиты без стяжек, рёбра чуть сбиты.
// Поверх класса — выветривание из данных уровня, по коробке: мокрый низ стены переменной высоты с белёсой
// солевой кромкой, вертикальные потёки (сами собой под щелью верхнего света), лужи на полу. Мокрое темнее и глаже.
// Мелкая фактура — плитка в слоте _DetailAlbedoMap: фотоскан CC0 (ScanPack) или процедурная (ConcreteBake), формат
// один: RG наклон нормали, B зерно цвета, A поправка гладкости.
// Координаты щитов мировые: щиты соседних коробок в одной плоскости стыкуются. Рёбра и высоты считаются в осях
// коробки (матрица объекта: куб со стороной 1, масштаб = размер), поэтому работают и для повёрнутых коробок.
// CBUFFER — штатный Lit (LitInput.hlsl), чтобы тени и глубина были штатными и SRP Batcher работал. Свои параметры
// живут в полях Lit, которые бетону без их ключевых слов не нужны (названия в Properties — по смыслу):
//   _BumpScale            — сила мелкого рельефа (0 — гладко);
//   _Parallax             — размер плитки мелкой фактуры, м (скан или процедурная плитка);
//   _OcclusionStrength    — высота мокрого низа, м (0 — сухо);
//   _ClearCoatMask        — потёки, 0..1;
//   _ClearCoatSmoothness  — лужи на полу, доля 0..1.
// Ставить их из кода через BeamBeat.Spike.SurfaceMaterials, а не по именам полей.
Shader "BeamBeat/Concrete"
{
    Properties
    {
        [MainTexture] _BaseMap("Albedo", 2D) = "white" {}
        [MainColor] _BaseColor("Color", Color) = (1,1,1,1)
        _Cutoff("Alpha Cutoff", Range(0.0, 1.0)) = 0.5
        _Smoothness("Smoothness", Range(0.0, 1.0)) = 0.2
        _Metallic("Metallic", Range(0.0, 1.0)) = 0.0
        _SpecColor("Specular", Color) = (0.2, 0.2, 0.2)
        _BumpScale("Relief", Float) = 1.0
        _Parallax("Texture tile, m", Float) = 6.0
        _OcclusionStrength("Wet height, m", Float) = 0.0
        [HDR] _EmissionColor("Emission", Color) = (1,1,1)
        _EmissionMap("Emission (photon atlas)", 2D) = "black" {}
        _ClearCoatMask("Streaks", Float) = 0.0
        _ClearCoatSmoothness("Puddles", Float) = 0.0
        _DetailAlbedoMap("Baked relief (RG slope, B grain)", 2D) = "grey" {}
        _DetailAlbedoMapScale("Scale", Range(0.0, 2.0)) = 1.0
        _DetailNormalMapScale("Scale", Range(0.0, 2.0)) = 1.0
        _Surface("__surface", Float) = 0.0
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit" "Queue" = "Geometry" }
        LOD 300

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex LitPassVertex
            #pragma fragment ConcreteFragment

            #pragma shader_feature_local_fragment _EMISSION
            #pragma shader_feature_local_fragment _CLASS_FLOOR _CLASS_FORMWORK _CLASS_PYLON _CLASS_SMOOTH _CLASS_STONE

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fog
            #pragma multi_compile_instancing

            // рисунку нужна точка в мире даже без дополнительных источников
            #define REQUIRES_WORLD_SPACE_POS_INTERPOLATOR

            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitForwardPass.hlsl"

            // отражение воды (PlanarReflection) для луж: плоскость воды почти на уровне пола
            TEXTURE2D(_BB_PlanarRefl);
            SAMPLER(sampler_BB_PlanarRefl);
            float4 _BB_SkySlit;   // minX, maxX, minZ, maxZ щели верхнего света (Unity)

            #define PANEL_W 1.8
            #define PANEL_H 0.9

            // хеш без sin (Hoskins, hash12): на мобильных GPU sin дорог, а здесь их было до 30 на пиксель
            float Hash2(float2 p)
            {
                float3 p3 = frac(float3(p.xyx) * 0.1031);
                p3 += dot(p3, p3.yzx + 33.33);
                return frac((p3.x + p3.y) * p3.z);
            }

            float VNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);
                float a = Hash2(i);
                float b = Hash2(i + float2(1.0, 0.0));
                float c = Hash2(i + float2(0.0, 1.0));
                float d = Hash2(i + float2(1.0, 1.0));
                return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
            }

            // доля пикселя, занятая швом шириной 2w у каждого кратного period; вдали шов не рябит, а бледнеет
            float Joint(float x, float period, float w)
            {
                float d = abs(frac(x / period + 0.5) - 0.5) * period;
                float aa = max(fwidth(x), 1e-4);
                return saturate(2.0 * w / aa) * (1.0 - smoothstep(w, w + aa, d));
            }

            // канавка шва заливки: 1 на шве, 0 между швами
            float Groove(float v, float period)
            {
                float lift = frac(v / period);
                return 1.0 - smoothstep(0.0, 0.05, lift) * smoothstep(1.0, 0.95, lift);
            }

            struct Box
            {
                float3 local;   // точка в осях коробки, м, от центра
                float3 halfSize; // полуразмеры, м
                float seed;     // своё число у каждой коробки
                float edge;     // расстояние до ближайшего ребра грани, м
                float fromBottom;
                float fromTop;
            };

            Box ReadBox(float3 p, float3 n)
            {
                Box b;
                float3 size = float3(length(UNITY_MATRIX_M._m00_m10_m20), length(UNITY_MATRIX_M._m01_m11_m21),
                    length(UNITY_MATRIX_M._m02_m12_m22));
                b.halfSize = size * 0.5;
                b.local = mul(UNITY_MATRIX_I_M, float4(p, 1.0)).xyz * size;
                float3 o = UNITY_MATRIX_M._m03_m13_m23;
                b.seed = Hash2(o.xz * 0.37 + o.y * 1.3);
                float3 nl = abs(mul((float3x3)UNITY_MATRIX_I_M, n));
                float3 e = b.halfSize - abs(b.local);
                b.edge = nl.x > nl.y && nl.x > nl.z ? min(e.y, e.z) : nl.y > nl.z ? min(e.x, e.z) : min(e.x, e.y);
                b.fromBottom = b.local.y + b.halfSize.y;
                b.fromTop = b.halfSize.y - b.local.y;
                return b;
            }

            // сбитые рёбра: светлее и матовее, кромка рваная. Дальше 1,4 ширины от ребра шум не считается
            float Chip(Box box, float2 uv, float width)
            {
                if (box.edge > width * 1.4) return 0.0;
                float w = width * (0.6 + 0.8 * VNoise(uv * 9.0 + box.seed * 13.0));
                float rag = step(0.42, VNoise(uv * 23.0 + 5.0));
                return (1.0 - smoothstep(0.0, w, box.edge)) * rag;
            }

            void ConcreteFragment(Varyings input, out half4 outColor : SV_Target0)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                SurfaceData surfaceData;
                InitializeStandardLitSurfaceData(input.uv, surfaceData);
                InputData inputData;
                InitializeInputData(input, surfaceData.normalTS, inputData);

                float3 p = input.positionWS;
                float3 n = normalize(input.normalWS.xyz);
                bool vert = abs(n.y) < 0.5;
                // оси грани: u вдоль стены по горизонтали (или x на полу), v вверх по стене (или по z на полу)
                float3 t = vert ? normalize(float3(-n.z, 0.0, n.x)) : float3(1.0, 0.0, 0.0);
                float3 b = cross(n, t);
                float2 uv = float2(dot(p, t), dot(p, b));
                Box box = ReadBox(p, n);

                float3 albedo = surfaceData.albedo;
                float smooth = surfaceData.smoothness;
                float relief = _BumpScale;
                float reliefScale = 1.0 / max(_Parallax, 0.1);
                float wet = 0.0;
                float puddle = 0.0;

                #if defined(_CLASS_FLOOR)
                    // плиты 1,8 м с пропилами, у каждой свой тон; поверх крупные пятна затирки
                    float2 slab = floor(p.xz / PANEL_W);
                    float h = Hash2(slab + box.seed * 7.0);
                    albedo *= lerp(0.93, 1.05, h) * lerp(0.86, 1.04, VNoise(p.xz * 0.18 + 3.0));
                    smooth += (Hash2(slab + 4.2) - 0.5) * 0.08;
                    float cut = max(Joint(p.x, PANEL_W, 0.003), Joint(p.z, PANEL_W, 0.003));
                    albedo *= 1.0 - 0.5 * cut;
                    float c = _ClearCoatSmoothness;
                    if (c > 0.0)
                    {
                        float m = 0.75 * VNoise(p.xz * 0.45 + box.seed * 31.0) + 0.25 * VNoise(p.xz * 2.1 + 7.0);
                        float th = lerp(1.02, 0.42, saturate(c));
                        puddle = smoothstep(th, th + 0.035, m);
                        wet = max(puddle, 0.6 * smoothstep(th - 0.12, th, m));
                    }
                #elif defined(_CLASS_FORMWORK) || defined(_CLASS_SMOOTH)
                    // щиты 1,8 × 0,9 м в мировых осях грани
                    float2 panel = floor(uv / float2(PANEL_W, PANEL_H));
                    float2 pin = uv - panel * float2(PANEL_W, PANEL_H);
                    float hp = Hash2(panel + box.seed * 17.0);
                    #if defined(_CLASS_FORMWORK)
                        // разница щитов еле заметна: сильнее — и стена читается шахматной плиткой
                        albedo *= lerp(0.95, 1.04, hp);
                        albedo *= lerp(float3(1.01, 1.0, 0.98), float3(0.98, 0.995, 1.015), Hash2(panel + 7.7));
                        // цементное молоко оседает: низ щита чуть темнее
                        albedo *= lerp(0.97, 1.02, pin.y / PANEL_H);
                        smooth += (Hash2(panel + 3.1) - 0.5) * 0.08;
                        float seam = max(Joint(uv.x, PANEL_W, 0.004), Joint(uv.y, PANEL_H, 0.004));
                        albedo *= 1.0 - 0.55 * seam;
                        // стяжки: по 3 × 2 на щит, тёмное отверстие и пробка вокруг
                        float2 tie = pin - (floor(pin / float2(0.6, 0.45)) * float2(0.6, 0.45) + float2(0.3, 0.225));
                        float r = length(tie);
                        float aa = max(fwidth(uv.x), 1e-4);
                        float fadeFar = saturate(0.04 / aa);
                        float hole = (1.0 - smoothstep(0.011, 0.011 + aa, r)) * fadeFar;
                        float plug = (1.0 - smoothstep(0.028, 0.028 + aa, r)) * fadeFar;
                        albedo *= (1.0 - 0.1 * plug) * (1.0 - 0.6 * hole);
                        smooth += 0.15 * plug;
                    #else
                        albedo *= lerp(0.94, 1.05, hp);
                        float seam = max(Joint(uv.x, PANEL_W, 0.002), Joint(uv.y, PANEL_H, 0.002));
                        albedo *= 1.0 - 0.25 * seam;
                    #endif
                    float chip = Chip(box, uv, 0.025);
                    albedo *= 1.0 + 0.22 * chip;
                    smooth -= 0.1 * chip;
                #elif defined(_CLASS_PYLON)
                    // гладкий монолит: швы заливки через 1,8 м подчёркивают перспективу, рёбра чуть сбиты
                    albedo *= lerp(0.93, 1.04, VNoise(float2(uv.x * 0.8, uv.y * 0.15) + box.seed * 11.0));
                    albedo *= 1.0 - 0.3 * Joint(uv.y, PANEL_W, 0.005);
                    float chip = Chip(box, uv, 0.015);
                    albedo *= 1.0 + 0.15 * chip;
                    smooth -= 0.08 * chip;
                #elif defined(_CLASS_STONE)
                    // полированный камень (тёплый, охра-уголь): барабаны по 0,9 м с волосяным швом; прожилки — два
                    // вытянутых шума: крупные светлые янтарные и тонкие сеточкой, чтобы камень не путался с бетоном
                    float2 vuv = float2(uv.x * 1.3 + uv.y * 0.6, uv.y * 0.35) + box.seed * 19.0;
                    float vein = 1.0 - smoothstep(0.015, 0.05, abs(VNoise(vuv) - 0.5));
                    float hair = 1.0 - smoothstep(0.006, 0.018, abs(VNoise(vuv * 3.1 + 5.0) - 0.5));
                    albedo *= lerp(0.85, 1.12, VNoise(uv * 0.5 + box.seed * 7.0));
                    albedo = lerp(albedo, albedo * float3(2.6, 2.2, 1.7), saturate(vein + 0.45 * hair));
                    // гладкость гуляет по барабанам и колоннам: блик не встаёт в ряд на одной высоте
                    smooth += 0.14 * (Hash2(float2(floor(uv.y / PANEL_H), box.seed * 37.0)) - 0.5);
                    float drum = Joint(uv.y, PANEL_H, 0.0015);
                    albedo *= 1.0 - 0.5 * drum;
                    smooth -= 0.3 * drum;
                #endif

                if (vert)
                {
                    // крупный тон стены: пятна в несколько метров, чуть вытянутые по вертикали. Без него одинаково
                    // плотная фактура на больших плоскостях читается как штукатурка «короед»
                    #if !defined(_CLASS_SMOOTH)
                        albedo *= lerp(0.82, 1.06, VNoise(uv * float2(0.22, 0.12) + box.seed * 23.0));
                    #endif

                    // у пола темнее: грязь и затенение угла
                    albedo *= lerp(0.74, 1.0, smoothstep(0.0, 0.5, p.y));

                    // мокрый низ: кромка волнистая, над ней белёсая соль
                    float wetH = _OcclusionStrength;
                    if (wetH > 0.0 && box.fromBottom < wetH * 1.3 + 0.1)
                    {
                        float wetLine = wetH * (0.85 + 0.3 * VNoise(float2(uv.x * 1.1, box.seed * 9.0)));
                        wet = max(wet, 1.0 - smoothstep(wetLine - 0.08, wetLine + 0.02, box.fromBottom));
                        // соль — тонкая рваная кромка, а не полоса: иначе издалека это снег
                        float k = (box.fromBottom - wetLine - 0.02) / 0.02;
                        float salt = exp(-k * k) * smoothstep(0.35, 0.7, VNoise(float2(uv.x * 6.0, box.seed * 3.0)));
                        albedo *= 1.0 + 0.12 * salt;
                    }

                    // потёки: сверху вниз столбцами; под щелью верхнего света — по всей высоте и сильнее
                    float2 slitC = float2(_BB_SkySlit.x + _BB_SkySlit.y, _BB_SkySlit.z + _BB_SkySlit.w) * 0.5;
                    float2 slitH = float2(_BB_SkySlit.y - _BB_SkySlit.x, _BB_SkySlit.w - _BB_SkySlit.z) * 0.5 + 1.0;
                    float2 ds = abs(p.xz - slitC) - slitH;
                    float underSlit = (1.0 - smoothstep(0.0, 1.0, max(ds.x, ds.y))) * step(0.01, slitH.x - 1.0);
                    float amount = saturate(_ClearCoatMask + underSlit);
                    if (amount > 0.0)
                    {
                        float run = lerp(1.2, 5.0, VNoise(float2(uv.x * 0.7, 3.3 + box.seed)));
                        float fall = lerp(exp(-box.fromTop / run), 1.0 - 0.5 * saturate(1.0 - box.fromBottom / (2.0 * box.halfSize.y)), underSlit);
                        if (amount * fall > 0.01)
                        {
                            float column = smoothstep(0.5, 0.78, VNoise(float2(uv.x * 2.2, box.seed * 5.0)));
                            column *= lerp(0.55, 1.0, VNoise(float2(uv.x * 9.0, uv.y * 0.3)));
                            float streak = amount * column * fall;
                            albedo *= lerp(float3(1.0, 1.0, 1.0), float3(0.6, 0.63, 0.6), streak);
                            smooth += 0.15 * streak;
                        }
                    }
                }

                // мелкая фактура из плитки: зерно цвета и наклон нормали
                float2 tuv = uv * reliefScale;
                half4 baked = SAMPLE_TEXTURE2D(_DetailAlbedoMap, sampler_DetailAlbedoMap, tuv);
                #if defined(_CLASS_STONE)
                    // у полированного камня зерна почти нет, гладкость ровная
                    albedo *= lerp(1.0, 0.75 + 0.4 * baked.b, 0.2);
                #else
                    albedo *= 0.75 + 0.4 * baked.b;
                    smooth += (baked.a - 0.5) * 0.4;
                #endif
                float3 nb = n;
                if (relief > 0.0)
                {
                    float2 s = baked.rg * 2.0 - 1.0;
                    float nz = sqrt(saturate(1.0 - dot(s, s)));
                    nb = (s.x * t + s.y * b) * relief + nz * n;
                    #if defined(_CLASS_PYLON)
                        if (vert)
                        {
                            const float e = 0.01;
                            float slope = (Groove(uv.y + e, PANEL_W) - Groove(uv.y - e, PANEL_W)) / (2.0 * e);
                            nb += b * (0.024 * relief * slope);
                        }
                    #endif
                    nb = normalize(nb);
                }

                // мокрое темнее, глаже и ровнее; в луже — зеркало
                albedo *= lerp(1.0, 0.5, wet);
                smooth = lerp(saturate(smooth), 0.8, wet);
                nb = normalize(lerp(nb, n, wet * 0.7));
                smooth = lerp(smooth, 0.95, puddle);
                nb = normalize(lerp(nb, n, puddle));

                surfaceData.albedo = albedo;
                surfaceData.smoothness = saturate(smooth);
                inputData.normalWS = nb;

                half4 color = UniversalFragmentPBR(inputData, surfaceData);

                #if defined(_CLASS_FLOOR)
                    if (puddle > 0.0)
                    {
                        float4 sp = ComputeScreenPos(TransformWorldToHClip(p));
                        float3 refl = SAMPLE_TEXTURE2D(_BB_PlanarRefl, sampler_BB_PlanarRefl, sp.xy / sp.w).rgb;
                        float3 V = normalize(GetCameraPositionWS() - p);
                        float F = 0.2 + 0.8 * pow(1.0 - saturate(V.y), 5.0);
                        color.rgb += refl * (F * puddle * 0.8);
                    }
                #endif

                color.rgb = MixFog(color.rgb, inputData.fogCoord);
                outColor = color;
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull Back

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex ShadowPassVertex
            #pragma fragment ShadowPassFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/ShadowCasterPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R
            Cull Back

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex DepthOnlyVertex
            #pragma fragment DepthOnlyFragment
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthOnlyPass.hlsl"
            ENDHLSL
        }
    }

    FallBack "Hidden/Universal Render Pipeline/FallbackError"
}
