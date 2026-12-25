using UnityEngine;

namespace Game.Weather
{
    /// <summary>What a time of day makes of a scene's own light (ADR 048 D2). Pure.</summary>
    public static class DayLook
    {
        /// <summary>The sun hands over to the moon at this height, degrees; around it there is hardly any light from either.</summary>
        private const float Handover = -6f, HandoverSpan = 5f;

        /// <summary>
        /// The moon's place against the evening's sun at <see cref="MoonHour"/>, when nobody sees it yet, and how far it goes in an
        /// hour, degrees.
        /// </summary>
        private const float MoonFrom = 158f, MoonPerHour = 11f, MoonHour = 18f;

        private const float LeastSun = 0.02f;

        /// <param name="own">The scene as it was made.</param>
        /// <param name="paintedSun">Where the sun is in the map's own sky.</param>
        /// <param name="nightLight">1 = the profile's nights.</param>
        public static SceneLight Of(in SceneLight own, Vector3 paintedSun, DayProfile day, double minutes, float nightLight)
        {
            var hour = (float)(DayState.Wrap(minutes, DayState.Day) / 60d);
            var (a, b, there) = day.Around(hour);
            var look = Mix(Of(own, a), Of(own, b), there);
            float M(float x, float y) => Mathf.Lerp(x, y, there);

            // The light from everywhere, as bright as the admin wants the nights.
            var light = Mathf.Lerp(1f, nightLight, M(a.Night, b.Night));
            look.AmbientSky = Scaled(look.AmbientSky, light);
            look.AmbientSide = Scaled(look.AmbientSide, light);
            look.AmbientGround = Scaled(look.AmbientGround, light);
            look.SunIntensity *= light;
            look.Sea = (look.Sea + WeatherLook.OwnSea) * light - WeatherLook.OwnSea;

            // The leaves have their own light: it goes the way of the light from the side.
            var (now, before) = (look.AmbientSide.linear, own.AmbientSide.linear);
            look.Leaves = Vector3.Scale(WeatherLook.OwnLeaves, new Vector3(Ratio(now.r, before.r), Ratio(now.g, before.g), Ratio(now.b, before.b)));

            // The sun's way: through the place it has in the map's own picture.
            var ownMoment = day.Own ?? a;
            var toLight = -(own.SunRotation * Vector3.forward);
            var (ownAround, ownHeight) = Angles(toLight);
            var (_, paintedHeight) = Angles(paintedSun);
            var height = M(a.SunHeight, b.SunHeight);
            var around = ownAround + Mathf.DeltaAngle(0f, (hour - ownMoment.Hour) * day.SunDegreesPerHour);
            var isMoon = height < Handover;
            var skySun = Direction(around, height + paintedHeight - ownMoment.SunHeight);
            var moon = Direction(ownAround + MoonFrom + Mathf.Repeat(hour - MoonHour, 24f) * MoonPerHour, day.MoonHeight);
            // Never flatter than the map's own sun: its shadows are as long as they may get.
            var lightFrom = isMoon ? moon : Direction(around, Mathf.Max(ownHeight, height + ownHeight - ownMoment.SunHeight));
            look.SunRotation = Quaternion.LookRotation(-lightFrom);
            var handed = Mathf.SmoothStep(0f, 1f, Mathf.Abs(height - Handover) / HandoverSpan);
            look.SunIntensity = Mathf.Max(LeastSun, look.SunIntensity * handed);
            look.SunShadow *= Mathf.Lerp(0.3f, 1f, handed);

            look.PaintedSun = skySun - paintedSun.normalized;
            look.Disc = isMoon ? moon : skySun;
            look.DiscShare = isMoon ? handed : Mathf.Clamp01((height + 2f) / 4f);
            look.DiscColour = isMoon ? new Color(0.85f, 0.9f, 1f) : look.SunColour;
            look.IsMoon = isMoon;
            return look;
        }

        /// <summary>What a moment says, with the scene's own light where it is the map's own picture.</summary>
        private static SceneLight Of(in SceneLight own, DayMoment moment)
        {
            var look = own;
            if (!moment.IsTheMapsOwn)
            {
                (look.SunColour, look.SunIntensity, look.SunShadow) = (moment.SunColour, moment.SunStrength, moment.Shadows);
                (look.AmbientSky, look.AmbientSide, look.AmbientGround) = (moment.AmbientSky, moment.AmbientSide, moment.AmbientGround);
                (look.FogStart, look.FogEnd, look.FogColour) = (moment.FogStart, moment.FogEnd, moment.FogColour);
                look.Sea = new Vector3(moment.SeaLight.r, moment.SeaLight.g, moment.SeaLight.b) - WeatherLook.OwnSea;
                look.Glitter = moment.Glitter - 1f;
            }

            (look.DaySky, look.SkyTop, look.SkyLow, look.Clouds, look.CloudShare, look.Stars, look.Lamps) =
                (1f - moment.OwnSky, moment.SkyTop, moment.SkyLow, moment.Clouds, moment.CloudShare, moment.Stars, moment.Lamps - 1f);
            return look;
        }

        private static SceneLight Mix(SceneLight a, in SceneLight b, float t)
        {
            a.SunColour = Color.Lerp(a.SunColour, b.SunColour, t);
            a.SunIntensity = Mathf.Lerp(a.SunIntensity, b.SunIntensity, t);
            a.SunShadow = Mathf.Lerp(a.SunShadow, b.SunShadow, t);
            a.AmbientSky = Color.Lerp(a.AmbientSky, b.AmbientSky, t);
            a.AmbientSide = Color.Lerp(a.AmbientSide, b.AmbientSide, t);
            a.AmbientGround = Color.Lerp(a.AmbientGround, b.AmbientGround, t);
            a.FogStart = Mathf.Lerp(a.FogStart, b.FogStart, t);
            a.FogEnd = Mathf.Lerp(a.FogEnd, b.FogEnd, t);
            a.FogColour = Color.Lerp(a.FogColour, b.FogColour, t);
            a.Sea = Vector3.Lerp(a.Sea, b.Sea, t);
            a.Glitter = Mathf.Lerp(a.Glitter, b.Glitter, t);
            a.DaySky = Mathf.Lerp(a.DaySky, b.DaySky, t);
            a.SkyTop = Color.Lerp(a.SkyTop, b.SkyTop, t);
            a.SkyLow = Color.Lerp(a.SkyLow, b.SkyLow, t);
            a.Clouds = Color.Lerp(a.Clouds, b.Clouds, t);
            a.CloudShare = Mathf.Lerp(a.CloudShare, b.CloudShare, t);
            a.Stars = Mathf.Lerp(a.Stars, b.Stars, t);
            a.Lamps = Mathf.Lerp(a.Lamps, b.Lamps, t);
            return a;
        }

        /// <summary>So many times the light. A scene's colours are not numbers of light: twice the colour is four times as much.</summary>
        private static Color Scaled(Color c, float by)
        {
            if (by == 1f)
            {
                return c; // to the last bit
            }

            var light = c.linear * by;
            light.a = c.a;
            return light.gamma;
        }

        private static float Ratio(float now, float before) => now / Mathf.Max(0.001f, before) - 1f;

        /// <summary>From above clockwise from +z, and up, degrees.</summary>
        private static (float Around, float Height) Angles(Vector3 to)
        {
            to.Normalize();
            return (Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg, Mathf.Asin(Mathf.Clamp(to.y, -1f, 1f)) * Mathf.Rad2Deg);
        }

        private static Vector3 Direction(float around, float height) => Quaternion.Euler(-height, around, 0f) * Vector3.forward;
    }
}
