// Вода бассейна-зеркала, перенос пруда веб-стенда (web/src/render/shaders/water.ts, ветка frame.pond):
//  - отражение из PlanarReflection (камера под водой с косой ближней плоскостью) по экранным координатам;
//  - поверхность живая: нормаль из четырёх волн Герстнера (как «Среднее» у веба) и мелкой ряби; рябь чуть ведёт
//    отражение, поэтому зеркало дышит, а не стоит стеклом;
//  - Френель как у веба: 0,45 + 0,55·(1 − cos)³, отражение темнее оригинала (×0,85);
//  - блик факела по ряби: дорожка искр на воде между камерой и факелом;
//  - глубина почти чёрная, у факела чуть подсвечена бирюзой.
// Геометрия плоская (квад): волны в сантиметр с 20 м не видны как форма, видны только в нормали.
// Факел — глобальные _BB_TorchPos / _BB_TorchColor (линейный цвет × сила), их выставляет HallScene.
Shader "BeamBeat/Water"
{
    Properties
    {
        _Spec("Torch glint", Range(0.0, 4.0)) = 0.6
        _Distort("Reflection distortion", Range(0.0, 0.05)) = 0.012
        _ReflTex("Reflection", 2D) = "black" {}
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }

        Pass
        {
            Name "Water"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_ReflTex);
            SAMPLER(sampler_ReflTex);

            float4 _BB_TorchPos;
            float4 _BB_TorchColor;

            CBUFFER_START(UnityPerMaterial)
                half _Spec;
                half _Distort;
                float4 _ReflTex_ST;
            CBUFFER_END

            // направление (x, z), длина волны (м), амплитуда (м): первые четыре волны веба
            static const float4 Waves[4] =
            {
                float4(0.92, 0.39, 0.62, 0.010),
                float4(-0.45, 0.89, 0.41, 0.007),
                float4(0.31, -0.95, 0.27, 0.004),
                float4(-0.86, -0.51, 0.19, 0.003),
            };

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float4 screenPos : TEXCOORD1;
                float2 uv : TEXCOORD2;
            };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                VertexPositionInputs p = GetVertexPositionInputs(input.positionOS.xyz);
                o.positionCS = p.positionCS;
                o.positionWS = p.positionWS;
                o.screenPos = ComputeScreenPos(p.positionCS);
                o.uv = input.uv;
                return o;
            }

            float3 SurfaceNormal(float2 xz, float2 uv, float t)
            {
                // у бортов волна гаснет, как у веба
                float edge = min(min(uv.x, 1.0 - uv.x), min(uv.y, 1.0 - uv.y));
                float damp = smoothstep(0.0, 0.12, edge);
                float3 n = float3(0.0, 1.0, 0.0);
                [unroll]
                for (int i = 0; i < 4; i++)
                {
                    float4 w = Waves[i];
                    float k = 6.2831853 / w.z;
                    float c = sqrt(9.81 / k) * 0.35;
                    float a = w.w * damp;
                    float f = k * (dot(w.xy, xz) - c * t);
                    float steep = 0.6 / (k * max(a, 1e-5) * 4.0);
                    n -= float3(w.x * k * a * cos(f), steep * k * a * sin(f), w.y * k * a * cos(f));
                }
                // мелкая рябь; там, где её период меньше пары пикселей (вдали, по скользящему лучу), она гаснет,
                // иначе вода рябит муаром
                float2 rp = xz * 23.0;
                float2 fw = fwidth(rp);
                float aa = saturate(1.5 - max(fw.x, fw.y) * 0.5);
                float3 ripple = float3(sin(rp.x + t * 1.7) * cos(rp.y * 1.3 - t * 1.1), 0.0,
                    cos(rp.x * 0.8 - t * 1.3) * sin(rp.y + t * 1.9)) * (0.035 * aa);
                return normalize(n + ripple);
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float t = _Time.y;
                float3 n = SurfaceNormal(input.positionWS.xz, input.uv, t);
                float3 V = normalize(input.positionWS - GetCameraPositionWS());
                float cosI = max(dot(-V, n), 0.05);

                float2 suv = input.screenPos.xy / input.screenPos.w;
                float2 quv = clamp(suv + n.xz * float2(_Distort, -_Distort), 0.001, 0.999);
                float3 mirror = SAMPLE_TEXTURE2D(_ReflTex, sampler_ReflTex, quv).rgb;

                float3 L = _BB_TorchPos.xyz - input.positionWS;
                float d2 = max(dot(L, L), 0.05);
                float3 lit = _BB_TorchColor.rgb / d2;
                float3 R = reflect(V, n);
                // узкий блик и широкий ореол: по ряби они рассыпаются в дорожку, даже если факел у самого борта
                float rl = max(dot(R, L * rsqrt(d2)), 0.0);
                float sp = pow(rl, 220.0) + 0.12 * pow(rl, 24.0);

                float Fm = 0.45 + 0.55 * pow(1.0 - cosI, 3.0);
                float3 deep = float3(0.004, 0.006, 0.007) + float3(0.002, 0.008, 0.01) * lit;
                float3 col = lerp(deep, mirror * 0.85, Fm) + lit * sp * _Spec;
                return half4(col, 1.0h);
            }
            ENDHLSL
        }
    }
}
