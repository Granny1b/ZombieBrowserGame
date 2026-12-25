// Rain and snow around the camera (ADR 044 W5). The mesh holds random places in a box; everything else happens here.
// One pass, no keywords but fog. The numbers of the box are also in WeatherDrops.cs.
Shader "Game/Weather Drops"
{
    Properties
    {
        _IsSnow ("Snow instead of rain", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent+50" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha, Zero One
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _IsSnow;
            CBUFFER_END

            TEXTURE2D(_ZgzRoofs);
            SAMPLER(sampler_ZgzRoofs);
            float4 _ZgzRoofArea, _ZgzRoofHeight;
            float4 _ZgzFalling;                    // the shares that are shown: rain, snow
            float4 _ZgzRainMoved, _ZgzSnowMoved;   // how far they have gone, in boxes
            float4 _ZgzWind;                       // a drop's way, metres a second
            float4 _ZgzFallingColour;

            static const float3 RainBox = float3(26.0, 16.0, 26.0), SnowBox = float3(22.0, 14.0, 22.0);

            struct Attributes
            {
                float3 place : POSITION;
                float4 corner : TEXCOORD0;         // which corner (-1..1), a random number, the drop's turn
            };

            struct Varyings
            {
                float4 position : SV_POSITION;
                half4 look : TEXCOORD0;            // corner, how much of it, is it snow
                half fog : TEXCOORD1;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                bool snow = _IsSnow > 0.5;
                float3 box = snow ? SnowBox : RainBox;
                float own = input.corner.z;
                float3 moved = snow ? _ZgzSnowMoved.xyz : _ZgzRainMoved.xyz;
                float speed = (6.0 + floor(own * 5.0)) / 8.0;       // eighths, see WeatherDrops.cs
                float3 place = input.place + float3(moved.x, -moved.y * speed, moved.z);
                if (snow)
                {
                    float turn = own * 6.2832 + _ZgzSnowMoved.y * 6.2832 * (own > 0.5 ? 1.0 : 2.0);
                    place.xz += float2(sin(turn), cos(turn)) * 0.012;
                }

                float3 camera = _WorldSpaceCameraPos;
                float3 away = (frac(place - camera / box + 0.5) - 0.5) * box;
                float3 at = camera + away;
                float distance = length(away);

                float amount = snow ? _ZgzFalling.y : _ZgzFalling.x;
                float2 above = (at.xz - _ZgzRoofArea.xy) * _ZgzRoofArea.zw;
                float roof = SAMPLE_TEXTURE2D_LOD(_ZgzRoofs, sampler_ZgzRoofs, above, 0).r;
                bool covered = roof > 0.0 && at.y < _ZgzRoofHeight.x + roof * _ZgzRoofHeight.y;
                bool gone = input.corner.w > amount || covered;

                float3 side, along;
                float share;
                if (snow)
                {
                    float size = max(0.014 + 0.012 * own, distance * 0.0020);
                    side = UNITY_MATRIX_V[0].xyz * size;
                    along = UNITY_MATRIX_V[1].xyz * size;
                    share = 0.85 * smoothstep(0.8, 2.0, distance);
                }
                else
                {
                    float3 way = normalize(_ZgzWind.xyz);
                    side = normalize(cross(way, away + float3(0.0, 0.001, 0.0))) * max(0.0035, distance * 0.0008);
                    along = way * (0.20 + 0.20 * own);
                    share = 0.32;
                }

                // Nothing pops in at the edge of the box, and nothing covers the whole eye.
                share *= smoothstep(0.35, 1.3, distance) * (1.0 - smoothstep(0.32, 0.49, length(away.xz) / box.x)) * (1.0 - smoothstep(0.34, 0.49, abs(away.y) / box.y));
                at += side * input.corner.x + along * input.corner.y;
                output.position = gone ? float4(0.0, 0.0, -10.0, 1.0) : TransformWorldToHClip(at);
                output.look = half4(input.corner.xy, share, _IsSnow);
                output.fog = ComputeFogFactor(output.position.z);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                half2 from = input.look.xy;
                half round = saturate(1.0h - dot(from, from));
                half streak = (1.0h - abs(from.x)) * (1.0h - from.y * from.y);
                half share = input.look.z * (input.look.w > 0.5h ? round : streak);
                return half4(MixFog(_ZgzFallingColour.rgb, input.fog), share);
            }
            ENDHLSL
        }
    }
}
