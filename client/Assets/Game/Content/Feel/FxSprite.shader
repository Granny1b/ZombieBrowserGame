// Unlit sprites and beams for effects (muzzle flash, sparks, smoke, tracers, loot beams). Vertex colour times texture
// times an HDR colour. One pass, no keywords but fog, so it is cheap in WebGL.
Shader "Game/FX Sprite"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        [HDR] _BaseColor ("Colour", Color) = (1, 1, 1, 1)
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend ("Destination blend (1 = glow, 10 = smoke)", Float) = 1
        _Pulse ("Pulse (share, speed)", Vector) = (0, 0, 0, 0)
        _Reach ("Fades out between (near, far, gone up close)", Vector) = (1000, 1001, 0, 0)
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha [_DstBlend], Zero One
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                half4 _BaseColor;
                float _DstBlend;
                float4 _Pulse;
                float4 _Reach;
            CBUFFER_END

            float4 _ZgzWeatherShade; // more or less light than in the map's own picture (ADR 048), 0 without weather and time

            struct Attributes
            {
                float4 position : POSITION;
                half4 colour : COLOR;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 position : SV_POSITION;
                half4 colour : COLOR;
                float2 uv : TEXCOORD0;
                half fog : TEXCOORD1;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                float3 world = TransformObjectToWorld(input.position.xyz);
                output.position = TransformWorldToHClip(world);
                output.uv = TRANSFORM_TEX(input.uv, _MainTex);
                float away = distance(world, _WorldSpaceCameraPos);
                float seen = (1.0 - smoothstep(_Reach.x, _Reach.y, away)) * (_Reach.z > 0.0 ? smoothstep(0.3, _Reach.z, away) : 1.0);
                output.colour = input.colour * _BaseColor;
                output.colour.a *= seen * (1.0 + _Pulse.x * sin(_Time.y * _Pulse.y));
                output.fog = ComputeFogFactor(output.position.z);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                half4 colour = input.colour * SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv);
                // Fog takes light away from a glow, and gives smoke its own colour. Smoke is as bright as the day; a glow is itself.
                colour.rgb = _DstBlend < 2.0 ? MixFogColor(colour.rgb, half3(0, 0, 0), input.fog) : MixFog(colour.rgb * (1.0 + _ZgzWeatherShade.rgb), input.fog);
                colour.a = saturate(colour.a);
                return colour;
            }
            ENDHLSL
        }
    }
}
