using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Weather
{
    /// <summary>The light, the air and the sky of a scene (ADR 044 W4).</summary>
    public struct SceneLight : IEquatable<SceneLight>
    {
        public Color SunColour;
        public float SunIntensity, SunShadow;
        public Color AmbientSky, AmbientSide, AmbientGround;
        public float FogStart, FogEnd;
        public Color FogColour;

        /// <summary>For our shaders; all of it 0 is the map's own picture.</summary>
        public float SkyCover;
        public Color SkyColour;

        /// <summary>Differences to the fixed light in the shaders of the leaves and the sea, in their own (linear) numbers.</summary>
        public Vector3 Leaves, Sea;

        /// <summary>How much less the sun glitters on the sea, 0 to -1.</summary>
        public float Glitter;

        public static SceneLight Read(Light sun) => new SceneLight
        {
            SunColour = sun != null ? sun.color : Color.black, SunIntensity = sun != null ? sun.intensity : 0f, SunShadow = sun != null ? sun.shadowStrength : 0f,
            AmbientSky = RenderSettings.ambientSkyColor, AmbientSide = RenderSettings.ambientEquatorColor, AmbientGround = RenderSettings.ambientGroundColor,
            FogStart = RenderSettings.fogStartDistance, FogEnd = RenderSettings.fogEndDistance, FogColour = RenderSettings.fogColor,
        };

        /// <summary>Only values: whether there is fog, a sun or shadows, and of which kind, chooses a shader and never changes.</summary>
        public void Write(Light sun)
        {
            if (sun != null)
            {
                sun.color = SunColour;
                sun.intensity = SunIntensity;
                sun.shadowStrength = SunShadow;
            }

            RenderSettings.ambientSkyColor = AmbientSky;
            if (RenderSettings.ambientMode == AmbientMode.Trilight)
            {
                RenderSettings.ambientEquatorColor = AmbientSide;
                RenderSettings.ambientGroundColor = AmbientGround;
            }

            RenderSettings.fogStartDistance = FogStart;
            RenderSettings.fogEndDistance = FogEnd;
            RenderSettings.fogColor = FogColour;
        }

        public bool Equals(SceneLight o) =>
            SunColour.Equals(o.SunColour) && SunIntensity == o.SunIntensity && SunShadow == o.SunShadow && AmbientSky.Equals(o.AmbientSky) &&
            AmbientSide.Equals(o.AmbientSide) && AmbientGround.Equals(o.AmbientGround) && FogStart == o.FogStart && FogEnd == o.FogEnd &&
            FogColour.Equals(o.FogColour) && SkyCover == o.SkyCover && SkyColour.Equals(o.SkyColour) &&
            Leaves.Equals(o.Leaves) && Sea.Equals(o.Sea) && Glitter == o.Glitter;

        public override bool Equals(object obj) => obj is SceneLight other && Equals(other);

        public override int GetHashCode() => SunIntensity.GetHashCode() ^ FogEnd.GetHashCode();
    }

    /// <summary>What a mix of kinds makes of a scene's own light. Pure.</summary>
    public static class WeatherLook
    {
        /// <summary>What stands in the shaders of the leaves and the sea.</summary>
        private static readonly Vector3 OwnLeaves = new Vector3(0.116f, 0.144f, 0.247f), OwnSea = new Vector3(0.23f, 0.18f, 0.31f);

        /// <param name="own">The scene as it was made: a mix of nothing but clear is exactly that.</param>
        /// <param name="shares">By the place of the kind in the catalog; together 1.</param>
        public static SceneLight Of(in SceneLight own, IReadOnlyList<WeatherDefinition> kinds, float[] shares)
        {
            if (shares.Length == 0 || shares[WeatherState.Clear] >= 1f)
            {
                return own;
            }

            // Sums of differences: what no kind changes stays the scene's own, to the last bit.
            var look = own;
            float sun = 0f, shadow = 0f, ambient = 0f, cover = 0f;
            var sky = Color.clear;
            for (var i = 0; i < shares.Length && i < kinds.Count; i++)
            {
                var (kind, share) = (kinds[i], shares[i]);
                if (kind == null || share <= 0f || i == WeatherState.Clear)
                {
                    continue;
                }

                sun += share * (kind.SunScale - 1f);
                shadow += share * (kind.ShadowScale - 1f);
                ambient += share * (kind.AmbientScale - 1f);
                look.SunColour += share * kind.SunColourShare * (kind.SunColour - own.SunColour);
                look.Leaves += Difference(OwnLeaves, kind, share);
                look.Sea += Difference(OwnSea, kind, share);
                look.AmbientSky += share * kind.AmbientColourShare * (Tinted(own.AmbientSky, kind.AmbientColour) - own.AmbientSky);
                look.AmbientSide += share * kind.AmbientColourShare * (Tinted(own.AmbientSide, kind.AmbientColour) - own.AmbientSide);
                look.AmbientGround += share * kind.AmbientColourShare * (Tinted(own.AmbientGround, kind.AmbientColour) - own.AmbientGround);
                look.FogColour += share * kind.FogColourShare * (kind.FogColour - own.FogColour);
                if (kind.OwnFog)
                {
                    look.FogStart += share * (kind.FogStart - own.FogStart);
                    look.FogEnd += share * (kind.FogEnd - own.FogEnd);
                }

                cover += share * kind.SkyCover;
                sky += share * kind.SkyCover * kind.SkyColour;
            }

            look.SunIntensity *= 1f + sun;
            look.SunShadow *= 1f + shadow;
            look.AmbientSky *= 1f + ambient;
            look.AmbientSide *= 1f + ambient;
            look.AmbientGround *= 1f + ambient;
            look.Glitter = Mathf.Clamp(sun, -1f, 0f);
            look.SkyCover = cover;
            look.SkyColour = cover > 0f ? sky / cover : Color.clear;
            return look;
        }

        /// <summary>What the light from everywhere does to a fixed one.</summary>
        private static Vector3 Difference(Vector3 own, WeatherDefinition kind, float share)
        {
            var hue = kind.AmbientColour.linear;
            var tinted = Tinted(new Color(own.x, own.y, own.z), hue);
            return share * (kind.AmbientScale * Vector3.Lerp(own, new Vector3(tinted.r, tinted.g, tinted.b), kind.AmbientColourShare) - own);
        }

        /// <summary>The hue of one colour, as bright as the other one.</summary>
        private static Color Tinted(Color own, Color hue)
        {
            var of = Bright(hue);
            var tinted = of > 0.001f ? hue * (Bright(own) / of) : own;
            tinted.a = own.a;
            return tinted;
        }

        private static float Bright(Color c) => 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b;
    }
}
