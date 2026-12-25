using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Weather
{
    /// <summary>The light, the air and the sky at one time of day. Between two of them everything is mixed.</summary>
    [Serializable]
    public sealed class DayMoment
    {
        public string Name = string.Empty;

        [Tooltip("The time of day, hours, e.g. 19.5 = half past seven in the evening.")]
        [Range(0f, 23.99f)] public float Hour;

        [Tooltip("The picture the map was made with: its light, air and sea are taken from the map itself, and what is set here for them does not count.")]
        public bool IsTheMapsOwn;

        [Header("Sun, or the moon at night")]
        [Tooltip("How high the sun stands, degrees. Below about -6 the moon lights the world instead.")]
        [Range(-60f, 80f)] public float SunHeight;

        public Color SunColour = Color.white;

        [Tooltip("Never 0: without a sun the browser would need shaders that are not in the build.")]
        [Range(0.02f, 2f)] public float SunStrength = 1f;

        [Range(0f, 1f)] public float Shadows = 0.8f;

        [Header("Light from everywhere")]
        public Color AmbientSky = Color.grey;
        public Color AmbientSide = Color.grey;
        public Color AmbientGround = Color.grey;

        [Header("Air")]
        [Tooltip("Metres. Before that the air is clear.")]
        public float FogStart = 27f;

        [Tooltip("Metres. After that there is only fog.")]
        public float FogEnd = 344f;

        public Color FogColour = Color.grey;

        [Header("Sky")]
        [Tooltip("How much of the map's own painted sky is there. 0 = only the colours below.")]
        [Range(0f, 1f)] public float OwnSky;

        public Color SkyTop = Color.blue;

        [Tooltip("At the horizon. Near the colour of the air, or far bodies stand out against it.")]
        public Color SkyLow = Color.grey;

        public Color Clouds = Color.white;

        [Tooltip("How dense the clouds are.")]
        [Range(0f, 1f)] public float CloudShare = 0.6f;

        [Tooltip("How much of the stars is there.")]
        [Range(0f, 1f)] public float Stars;

        [Header("More")]
        [Tooltip("How much night it is: what the night's brightness in the admin panel changes.")]
        [Range(0f, 1f)] public float Night;

        [Tooltip("The light on the sea. It does not ask the sun.")]
        public Color SeaLight = Color.white;

        [Tooltip("How much of the painted glitter of the evening sun is on the sea.")]
        [Range(0f, 1f)] public float Glitter;

        [Tooltip("How bright the map's lamps are. 1 = as the map has them.")]
        [Range(0.05f, 3f)] public float Lamps = 1f;
    }

    /// <summary>
    /// How a map looks through a day (ADR 048 D2): <c>Content/Weather/Days/&lt;map&gt;.asset</c>. Looks only. Changed in
    /// Tools &gt; Weather.
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Weather/Day of a map", fileName = "map")]
    public sealed class DayProfile : ScriptableObject
    {
        /// <summary>No time of day has less light from everywhere than this share of the map's own evening: darkness is unfair.</summary>
        public const float LeastLight = 0.4f;

        [Tooltip("As in the map's MapInfo, e.g. aldervale")]
        public string MapId = string.Empty;

        [Tooltip("By the hour. After the last one comes the first one again.")]
        public List<DayMoment> Moments = new List<DayMoment>();

        [Tooltip("The clouds' and the moon's way over the sky: how far the sun goes round in an hour, degrees.")]
        [Range(10f, 25f)] public float SunDegreesPerHour = 19.5f;

        [Tooltip("How high the moon stands, degrees.")]
        [Range(20f, 70f)] public float MoonHeight = 42f;

        /// <summary>The moment the map was made for. Its place says which way the sun goes.</summary>
        public DayMoment Own => Moments.Find(moment => moment.IsTheMapsOwn);

        /// <summary>The two moments around a time, and how far it is from the first to the second.</summary>
        public (DayMoment From, DayMoment To, float There) Around(float hour)
        {
            var next = 0;
            while (next < Moments.Count && Moments[next].Hour <= hour)
            {
                next++;
            }

            var from = Moments[(next + Moments.Count - 1) % Moments.Count];
            var to = Moments[next % Moments.Count];
            var way = Mathf.Repeat(to.Hour - from.Hour, 24f);
            return (from, to, way > 0f ? Mathf.Repeat(hour - from.Hour, 24f) / way : 0f);
        }

        /// <summary>What is wrong, in plain words; empty when all is well.</summary>
        public List<string> Validate()
        {
            var problems = new List<string>();
            if (string.IsNullOrWhiteSpace(MapId)) problems.Add($"{name}: it does not say for which map it is.");
            if (Moments.Count < 2)
            {
                problems.Add($"{name}: a day needs at least two moments.");
                return problems;
            }

            for (var i = 0; i < Moments.Count; i++)
            {
                var moment = Moments[i];
                var what = $"{name}, {(string.IsNullOrWhiteSpace(moment.Name) ? $"moment {i + 1}" : moment.Name)}";
                if (i > 0 && !(moment.Hour > Moments[i - 1].Hour)) problems.Add($"{what}: it must come after the one before it.");
                if (!(moment.SunStrength >= 0.02f)) problems.Add($"{what}: the sun must never be off (at least 0.02).");
                if (moment.IsTheMapsOwn) continue;
                if (!(moment.FogEnd >= moment.FogStart + 10f) || !(moment.FogStart >= 0f))
                {
                    problems.Add($"{what}: the fog must end at least 10 m after it starts.");
                    continue;
                }

                WeatherDefinition.FogProblems(what, moment.FogStart, moment.FogEnd, problems);
            }

            if (Moments.FindAll(moment => moment.IsTheMapsOwn).Count != 1)
            {
                problems.Add($"{name}: exactly one moment must be the map's own picture.");
            }

            return problems;
        }
    }
}
