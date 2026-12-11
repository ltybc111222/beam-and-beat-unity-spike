// Вода бассейна-зеркала: отражение из PlanarReflection (камера под водой с косой ближней плоскостью) по экранным
// координатам, смешанное с тёмной водой по Френелю (Шлик). Без волн и преломления: зал «без визуальных эффектов».
Shader "BeamBeat/Water"
{
    Properties
    {
        _BaseColor("Water", Color) = (0.02, 0.03, 0.03, 1)
        _F0("Reflectance at normal incidence", Range(0.0, 1.0)) = 0.25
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

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                half _F0;
                float4 _ReflTex_ST;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float4 screenPos : TEXCOORD1;
            };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                VertexPositionInputs p = GetVertexPositionInputs(input.positionOS.xyz);
                o.positionCS = p.positionCS;
                o.positionWS = p.positionWS;
                o.screenPos = ComputeScreenPos(p.positionCS);
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 uv = input.screenPos.xy / input.screenPos.w;
                half3 refl = SAMPLE_TEXTURE2D(_ReflTex, sampler_ReflTex, uv).rgb;
                float3 v = normalize(GetCameraPositionWS() - input.positionWS);
                half k = 1.0h - saturate((half)v.y);
                half fresnel = _F0 + (1.0h - _F0) * k * k * k * k * k;
                return half4(lerp(_BaseColor.rgb, refl, fresnel), 1.0h);
            }
            ENDHLSL
        }
    }
}
