using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Weather
{
    /// <summary>
    /// One kind of weather (ADR 044 W9). Everything is said against the map's own evening, so it fits every map: a scale of 1
    /// and a colour share of 0 change nothing. Looks only: nothing here decides anything in the game.
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Weather/Weather", fileName = "weather.new")]
    public sealed class WeatherDefinition : ScriptableObject
    {
        [Tooltip("Never changes once a server used it, e.g. weather.overcast")]
        public string Id = string.Empty;

        [Tooltip("What an admin reads.")]
        public string DisplayName = string.Empty;

        [Header("Sun")]
        [Tooltip("Strength of the sun. Never 0: without a sun the browser would need shaders that are not in the build.")]
        [Range(0.05f, 1.5f)] public float SunScale = 1f;

        [Tooltip("How dark its shadows are.")]
        [Range(0f, 1f)] public float ShadowScale = 1f;

        public Color SunColour = Color.white;

        [Tooltip("How much of this colour the sun takes. 0 = the map's own.")]
        [Range(0f, 1f)] public float SunColourShare;

        [Header("Light from everywhere")]
        [Tooltip("Never below 1: the town is dark enough, and darkness is unfair. Much above 1.35 lights up the inside of the mall.")]
        [Range(1f, 1.6f)] public float AmbientScale = 1f;

        [Tooltip("Only its hue counts; how bright it gets is the scale above.")]
        public Color AmbientColour = Color.white;

        [Range(0f, 1f)] public float AmbientColourShare;

        [Header("Air")]
        [Tooltip("Off: fog as the map has it.")]
        public bool OwnFog;

        [Tooltip("Metres. Before that the air is clear.")]
        public float FogStart = 27f;

        [Tooltip("Metres. After that there is only fog.")]
        public float FogEnd = 344f;

        public Color FogColour = Color.grey;
        [Range(0f, 1f)] public float FogColourShare;

        [Header("Sky")]
        [Tooltip("How much of the sky, its stars included, is behind the clouds.")]
        [Range(0f, 1f)] public float SkyCover;

        [Tooltip("The clouds above. At the horizon the sky has the colour of the fog.")]
        public Color SkyColour = Color.grey;

        [Header("What falls")]
        [Tooltip("How much rain. 0 = none, 1 = as much as there can be.")]
        [Range(0f, 1f)] public float Rain;

        [Range(0f, 1f)] public float Snow;

        [Tooltip("Metres a second. It slants what falls, and it is heard.")]
        [Range(0f, 20f)] public float Wind = 1.5f;

        [Tooltip("How many flashes of lightning in a minute, about.")]
        [Range(0f, MostFlashes)] public float Flashes;

        /// <summary>Never more in a minute: they are bright, and some people get ill from quick ones.</summary>
        public const float MostFlashes = 6f;

        /// <summary>Players are sent up to here (80 m and a tenth), and through a scope up to there: ADR 044, "Fair play".</summary>
        public const float SentMetres = 88f, ScopeMetres = 160f;

        /// <summary>At most so much of a body's colour may be fog there.</summary>
        public const float MostFogSent = 0.5f, MostFogScope = 0.9f;

        /// <summary>The share of fog in the colour of something so far away.</summary>
        public static float FogAt(float metres, float start, float end) => Mathf.Clamp01((metres - start) / Mathf.Max(0.01f, end - start));

        /// <summary>What is wrong, in plain words; empty when all is well.</summary>
        public List<string> Validate()
        {
            var problems = new List<string>();
            var name = string.IsNullOrWhiteSpace(DisplayName) ? base.name : DisplayName;
            if (string.IsNullOrWhiteSpace(Id)) problems.Add($"{name}: it has no id.");
            if (string.IsNullOrWhiteSpace(DisplayName)) problems.Add($"{name}: it has no name.");
            if (!(SunScale >= 0.05f)) problems.Add($"{name}: the sun must never be off (at least 0.05).");
            if (!(AmbientScale >= 1f)) problems.Add($"{name}: it is darker than the map's evening. That is unfair: the light from everywhere needs at least 1.");
            if (!(Flashes <= MostFlashes)) problems.Add($"{name}: at most {MostFlashes:0} flashes a minute.");
            if (!OwnFog)
            {
                return problems;
            }

            if (!(FogEnd >= FogStart + 10f) || !(FogStart >= 0f))
            {
                problems.Add($"{name}: the fog must end at least 10 m after it starts.");
                return problems;
            }

            FogProblems(name, FogStart, FogEnd, problems);
            return problems;
        }

        /// <summary>Fog may not hide who is still sent.</summary>
        internal static void FogProblems(string name, float start, float end, List<string> problems)
        {
            var sent = FogAt(SentMetres, start, end);
            var scope = FogAt(ScopeMetres, start, end);
            if (sent > MostFogSent + 0.0001f)
            {
                problems.Add($"{name}: at {SentMetres:0} m {sent * 100f:0} % is fog. More than {MostFogSent * 100f:0} % would hide players that a changed game still sees.");
            }

            if (scope > MostFogScope + 0.0001f)
            {
                problems.Add($"{name}: at {ScopeMetres:0} m {scope * 100f:0} % is fog. More than {MostFogScope * 100f:0} % would hide players from a scope that a changed game still sees.");
            }
        }
    }

    /// <summary>One line of a map's plan: a kind, how often it comes and how long it stays.</summary>
    [Serializable]
    public sealed class WeatherTurn
    {
        public WeatherDefinition Weather;

        [Tooltip("How often it is chosen, against the others. 0 = only an admin can choose it.")]
        [Min(0)] public int Weight = 1;

        [Tooltip("How long it stays, minutes.")]
        [Min(1f)] public float ShortestMinutes = 15f;
        [Min(1f)] public float LongestMinutes = 40f;

        [Tooltip("Never directly after one of these.")]
        public WeatherDefinition[] NotAfter = Array.Empty<WeatherDefinition>();
    }
}
