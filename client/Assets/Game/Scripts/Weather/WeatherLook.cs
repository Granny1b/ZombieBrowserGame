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
        public Quaternion SunRotation;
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

        /// <summary>The time of day (ADR 048), again 0 for the map's own picture: how much of our sky is there instead of the map's.</summary>
        public float DaySky;
        public Color SkyTop, SkyLow, Clouds;
        public float CloudShare, Stars;

        /// <summary>How far the painted sun is from where the map has it.</summary>
        public Vector3 PaintedSun;

        /// <summary>The sun or the moon in our sky: where, how much of it, and its light.</summary>
        public Vector3 Disc;
        public float DiscShare;
        public Color DiscColour;
        public bool IsMoon;

        /// <summary>How much brighter the map's lamps are, -1 to 2.</summary>
        public float Lamps;

        /// <summary>What falls, 0 to 1, the wind in metres a second, and flashes in a minute.</summary>
        public float Rain, Snow, Wind, Flashes;

        public static SceneLight Read(Light sun) => new SceneLight
        {
            SunColour = sun != null ? sun.color : Color.black, SunIntensity = sun != null ? sun.intensity : 0f, SunShadow = sun != null ? sun.shadowStrength : 0f,
            SunRotation = sun != null ? sun.transform.rotation : Quaternion.identity,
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
                if (!sun.transform.rotation.Equals(SunRotation))
                {
                    sun.transform.rotation = SunRotation;
                }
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
            Leaves.Equals(o.Leaves) && Sea.Equals(o.Sea) && Glitter == o.Glitter && SunRotation.Equals(o.SunRotation) &&
            DaySky == o.DaySky && SkyTop.Equals(o.SkyTop) && SkyLow.Equals(o.SkyLow) && Clouds.Equals(o.Clouds) && CloudShare == o.CloudShare &&
            Stars == o.Stars && PaintedSun.Equals(o.PaintedSun) && Disc.Equals(o.Disc) && DiscShare == o.DiscShare &&
            DiscColour.Equals(o.DiscColour) && IsMoon == o.IsMoon && Lamps == o.Lamps && Rain == o.Rain && Snow == o.Snow && Wind == o.Wind &&
            Flashes == o.Flashes;

        public override bool Equals(object obj) => obj is SceneLight other && Equals(other);

        public override int GetHashCode() => SunIntensity.GetHashCode() ^ FogEnd.GetHashCode();
    }

    /// <summary>What a mix of kinds makes of a scene's own light. Pure.</summary>
    public static class WeatherLook
    {
        /// <summary>What stands in the shaders of the leaves and the sea.</summary>
        internal static readonly Vector3 OwnLeaves = new Vector3(0.116f, 0.144f, 0.247f), OwnSea = new Vector3(0.23f, 0.18f, 0.31f);

        /// <param name="own">The scene as it was made, or as the time of day has it: a mix of nothing but clear is exactly that.</param>
        /// <param name="shares">By the place of the kind in the catalog; together 1.</param>
        /// <param name="bright">
        /// How bright the air is against the evening for which the kinds' colours were chosen: the same clouds are pale at noon and
        /// nearly black at night.
        /// </param>
        public static SceneLight Of(in SceneLight own, IReadOnlyList<WeatherDefinition> kinds, float[] shares, float bright = 1f)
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
                look.Leaves += Difference(OwnLeaves + own.Leaves, kind, share);
                look.Sea += Difference(OwnSea + own.Sea, kind, share);
                look.AmbientSky += share * kind.AmbientColourShare * (Tinted(own.AmbientSky, kind.AmbientColour) - own.AmbientSky);
                look.AmbientSide += share * kind.AmbientColourShare * (Tinted(own.AmbientSide, kind.AmbientColour) - own.AmbientSide);
                look.AmbientGround += share * kind.AmbientColourShare * (Tinted(own.AmbientGround, kind.AmbientColour) - own.AmbientGround);
                look.FogColour += share * kind.FogColourShare * (Lit(kind.FogColour, bright) - own.FogColour);
                if (kind.OwnFog)
                {
                    look.FogStart += share * (kind.FogStart - own.FogStart);
                    look.FogEnd += share * (kind.FogEnd - own.FogEnd);
                }

                cover += share * kind.SkyCover;
                sky += share * kind.SkyCover * Lit(kind.SkyColour, bright);
                look.Rain += share * kind.Rain;
                look.Snow += share * kind.Snow;
                look.Wind += share * kind.Wind;
                look.Flashes += share * kind.Flashes;
            }

            look.SunIntensity *= 1f + sun;
            look.SunShadow *= 1f + shadow;
            look.AmbientSky *= 1f + ambient;
            look.AmbientSide *= 1f + ambient;
            look.AmbientGround *= 1f + ambient;
            look.Glitter = (1f + own.Glitter) * (1f + Mathf.Clamp(sun, -1f, 0f)) - 1f;
            look.SkyCover = cover;
            look.SkyColour = cover > 0f ? sky / cover : Color.clear;
            return look;
        }

        /// <summary>The same with a flash of lightning in it.</summary>
        /// <param name="share">0 to 1.</param>
        public static SceneLight Flash(SceneLight look, float share)
        {
            var light = new Color(0.42f, 0.47f, 0.60f, 0f) * share;
            look.AmbientSky += light;
            look.AmbientSide += light * 0.7f;
            look.AmbientGround += light * 0.4f;
            look.FogColour += light * 0.35f;
            look.SkyColour += light * 0.9f;
            look.Leaves += new Vector3(light.r, light.g, light.b) * 0.4f;
            look.Sea += new Vector3(light.r, light.g, light.b) * 0.3f;
            return look;
        }

        /// <summary>
        /// How much more light there is than in the scene's own picture, for what is drawn without any light: smoke, dust,
        /// painted letters. 0 = the same.
        /// </summary>
        public static Vector3 Shade(in SceneLight now, in SceneLight own)
        {
            var (a, b) = (now.AmbientSky.linear + now.AmbientSide.linear, own.AmbientSky.linear + own.AmbientSide.linear);
            float More(float x, float y) => Mathf.Min(0.6f, x / Mathf.Max(0.001f, y) - 1f);
            return new Vector3(More(a.r, b.r), More(a.g, b.g), More(a.b, b.b));
        }

        /// <summary>The colour of drops and flakes: a little brighter than the air behind them.</summary>
        public static Color Falling(in SceneLight look)
        {
            var c = look.FogColour + 0.45f * look.AmbientSky;
            return new Color(Mathf.Min(1f, c.r), Mathf.Min(1f, c.g), Mathf.Min(1f, c.b), 1f);
        }

        /// <summary>How bright a colour of the air is against another one, for <see cref="Of"/>.</summary>
        public static float Brightness(Color now, Color evening) => Bright(now) / Mathf.Max(0.001f, Bright(evening));

        /// <summary>
        /// A colour in more or less light, never brighter than white. Clouds follow the time of day less than clear air does, and
        /// are greyer at noon.
        /// </summary>
        private static Color Lit(Color c, float bright)
        {
            var grey = Bright(c);
            c = Color.Lerp(c, new Color(grey, grey, grey, c.a), Mathf.Clamp01((bright - 1f) * 0.7f));
            bright = Mathf.Pow(bright, 0.7f);
            var most = Mathf.Max(c.r, Mathf.Max(c.g, c.b)) * bright;
            var by = most > 0.95f ? bright * 0.95f / most : bright;
            return new Color(c.r * by, c.g * by, c.b * by, c.a);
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
