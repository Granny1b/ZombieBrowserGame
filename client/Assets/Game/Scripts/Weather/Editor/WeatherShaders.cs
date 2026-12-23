using System;
using System.Collections.Generic;

namespace Game.Weather.Editor
{
    /// <summary>
    /// The three shaders of the evening that do not ask the scene for its light: sky, leaves and sea (ADR 044 W4). Each gets a
    /// few words more in a local copy. Every added value is a difference that is 0 without weather, so the picture stays the
    /// same. A place that is not there exactly once means the artist sent another version: it stops and names the file.
    /// </summary>
    public static class WeatherShaders
    {
        public sealed class Patch
        {
            public string Shader;

            /// <summary>The name of the copy.</summary>
            public string Copy;

            public (string At, string Instead)[] Changes;
        }

        private const string CoreInclude = "#include \"Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl\"";
        private const string LightInclude = "#include \"Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl\"";

        public static readonly Patch[] All =
        {
            new Patch
            {
                Shader = "AlderVale/Afterglow", Copy = "ZGZ Local/Weather Sky", Changes = new[]
                {
                    (CoreInclude, CoreInclude + "\n float _ZgzWeatherSky; float4 _ZgzWeatherSkyColour;"),
                    // Near the horizon the sky has the fog's colour, or far bodies would stand out against it.
                    ("return half4(sky,1);",
                        "float zUp=smoothstep(.0,.3,h);\n" +
                        "    sky=lerp(sky,lerp(unity_FogColor.rgb,_ZgzWeatherSkyColour.rgb,zUp),lerp(saturate(_ZgzWeatherSky*1.8),_ZgzWeatherSky,zUp));\n" +
                        "    return half4(sky,1);"),
                },
            },
            new Patch
            {
                Shader = "AlderVale/EveningPigment", Copy = "ZGZ Local/Weather Leaves", Changes = new[]
                {
                    (LightInclude, LightInclude + "\n float4 _ZgzWeatherLeaves;"),
                    ("(half3(.116,.144,.247)+", "(half3(.116,.144,.247)+_ZgzWeatherLeaves.rgb+"),
                },
            },
            new Patch
            {
                Shader = "AlderVale/EveningTide", Copy = "ZGZ Local/Weather Sea", Changes = new[]
                {
                    (CoreInclude, CoreInclude + "\n float4 _ZgzWeatherSea; float _ZgzWeatherSun;"),
                    ("half3(.23,.18,.31)", "(half3(.23,.18,.31)+_ZgzWeatherSea.rgb)"),
                    ("half3(.33,.083,.045)", "(1.+_ZgzWeatherSun)*half3(.33,.083,.045)"),
                },
            },
        };

        /// <param name="file">For the message.</param>
        public static string Apply(Patch patch, string text, string file)
        {
            text = text.Replace("\r\n", "\n");
            var changes = new List<(string, string)> { ($"Shader \"{patch.Shader}\"", $"Shader \"{patch.Copy}\"") };
            changes.AddRange(patch.Changes);
            foreach (var (at, instead) in changes)
            {
                var found = 0;
                for (var i = text.IndexOf(at, StringComparison.Ordinal); i >= 0; i = text.IndexOf(at, i + at.Length, StringComparison.Ordinal))
                {
                    found++;
                }

                if (found != 1)
                {
                    throw new InvalidOperationException(
                        $"{file} is not the version the weather knows: \"{at}\" is there {found} times, not once. Look at WeatherShaders.cs.");
                }

                text = text.Replace(at, instead);
            }

            return text;
        }
    }
}
