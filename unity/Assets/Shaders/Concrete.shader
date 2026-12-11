// Бетон зала: штатный PBR URP (UniversalFragmentPBR, тени и все источники как у Lit) плюс две вещи из веб-стенда:
// крупный тон (потёки, тёмный низ, швы заливки) и процедурный рельеф нормали без текстур. Свет фотонов — карта
// свечения в атласе (uv0), как у материала LitPhoton.
// Свойства и CBUFFER взяты у Lit (LitInput.hlsl), чтобы проходы теней и глубины были штатными. Своих параметров два,
// и оба живут в полях Lit, которые бетону не нужны: _BumpScale — сила рельефа (0 — плоские грани),
// _Parallax — дальность, на которой рельеф гаснет, м.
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
        _Parallax("Relief fade distance", Float) = 40.0
        _OcclusionStrength("Occlusion", Range(0.0, 1.0)) = 1.0
        [HDR] _EmissionColor("Emission", Color) = (1,1,1)
        _EmissionMap("Emission (photon atlas)", 2D) = "black" {}
        _ClearCoatMask("Clear Coat Mask", Float) = 0.0
        _ClearCoatSmoothness("Clear Coat Smoothness", Float) = 0.0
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
            #pragma shader_feature_local_fragment _ _TONE_SLAB _TONE_MONOLITH

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fog
            #pragma multi_compile_instancing

            // рельефу и тону нужна точка в мире даже без дополнительных источников
            #define REQUIRES_WORLD_SPACE_POS_INTERPOLATOR

            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitForwardPass.hlsl"

            // тот же шум, что у веба (common.ts): значения совпадают, рисунок бетона один и тот же
            float Hash2(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }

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

            // плита пола: крупные пятна и средняя рябь
            float SlabTone(float3 p)
            {
                float big = VNoise(p.xz * 0.18 + float2(3.0, 9.0));
                float mid = VNoise(p.xz * 0.7 + float2(1.3, 7.7));
                return lerp(0.78, 1.08, big) * lerp(0.92, 1.04, mid);
            }

            // монолит: швы заливки через 1,5 м, вертикальные потёки, пятна, тёмный низ
            float MonolithTone(float3 p, float3 n)
            {
                if (abs(n.y) > 0.5) return lerp(0.85, 1.0, VNoise(p.xz * 0.3));
                float along = abs(n.x) > 0.5 ? p.z : p.x;
                float lift = frac(p.y / 1.5);
                float seam = 1.0 - 0.06 * (1.0 - smoothstep(0.0, 0.02, lift));
                float streak = VNoise(float2(along * 0.9, p.y * 0.08 + 2.0));
                float stain = VNoise(float2(along * 0.25, p.y * 0.2));
                float foot = lerp(0.7, 1.0, smoothstep(0.0, 1.5, p.y));
                return seam * lerp(0.72, 1.06, streak) * lerp(0.85, 1.05, stain) * foot;
            }

            // высота рельефа в координатах грани: на полу — мелкая и крупная волна, на стенах — зерно, вертикальные
            // гряды от опалубки и канавка шва заливки
            float ReliefHeight(float u, float v, bool vertical)
            {
                if (!vertical)
                {
                    return 0.55 * VNoise(float2(u, v) * 2.6) + 0.45 * VNoise(float2(u, v) * 0.7 + float2(5.1, 2.3))
                        + 0.1 * VNoise(float2(u, v) * 16.0);
                }
                float grain = VNoise(float2(u * 4.5, v * 4.5));
                float ridge = VNoise(float2(u * 1.6, v * 0.3 + 4.0));
                float lift = frac(v / 1.5);
                float groove = 1.0 - smoothstep(0.0, 0.05, lift) * smoothstep(1.0, 0.95, lift);
                float pores = VNoise(float2(u * 16.0, v * 16.0) + float2(3.7, 8.1));
                return 0.45 * grain + 0.9 * ridge - 0.3 * groove + 0.12 * pores;
            }

            // мелкое зерно цвета в координатах грани (2–8 см): заполнители, поры, пыль. Гаснет вдали, иначе рябит
            float Grain(float3 p, float3 n)
            {
                bool vertical = abs(n.y) < 0.5;
                float3 t = vertical ? normalize(float3(-n.z, 0.0, n.x)) : float3(1.0, 0.0, 0.0);
                float3 b = cross(n, t);
                float2 uv = float2(dot(p, t), dot(p, b));
                float fine = VNoise(uv * 38.0 + float2(7.1, 3.3));
                float mid = VNoise(uv * 13.0 + float2(1.7, 9.2));
                return lerp(0.86, 1.08, fine) * lerp(0.92, 1.05, mid);
            }

            // нормаль по конечным разностям высоты: без ddx/ddy, поэтому одинаково на всех GPU
            float3 ReliefNormal(float3 p, float3 n, float strength)
            {
                bool vertical = abs(n.y) < 0.5;
                float3 t = vertical ? normalize(float3(-n.z, 0.0, n.x)) : float3(1.0, 0.0, 0.0);
                float3 b = cross(n, t);
                float u = dot(p, t);
                float v = dot(p, b);
                const float e = 0.03;
                float h0 = ReliefHeight(u, v, vertical);
                float du = (ReliefHeight(u + e, v, vertical) - h0) / e;
                float dv = (ReliefHeight(u, v + e, vertical) - h0) / e;
                return normalize(n - strength * (du * t + dv * b));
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
                #if defined(_TONE_SLAB)
                    surfaceData.albedo *= SlabTone(p);
                #elif defined(_TONE_MONOLITH)
                    surfaceData.albedo *= MonolithTone(p, n);
                #endif

                float dist = distance(p, GetCameraPositionWS());
                float near = 1.0 - smoothstep(12.0, 35.0, dist);
                surfaceData.albedo *= lerp(1.0, Grain(p, n), near);
                if (_BumpScale > 0.0)
                {
                    float fade = 1.0 - smoothstep(_Parallax * 0.35, _Parallax, dist);
                    if (fade > 0.0) inputData.normalWS = ReliefNormal(p, n, 0.08 * _BumpScale * fade);
                }

                half4 color = UniversalFragmentPBR(inputData, surfaceData);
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
