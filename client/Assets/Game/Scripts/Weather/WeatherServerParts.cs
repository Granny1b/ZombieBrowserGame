using System;
using System.Collections.Generic;
using System.Text;
using Game.Net;

namespace Game.Weather
{
    public enum WeatherMode : byte
    {
        /// <summary>Always clear, and an admin cannot change it. Nothing is sent.</summary>
        Off = 0,

        /// <summary>By the map's plan.</summary>
        Auto = 1,

        /// <summary>One kind from the start, held until an admin lets go.</summary>
        Fixed = 2,
    }

    /// <summary>
    /// Server: <c>-weather off | auto | &lt;kind&gt;</c>, e.g. <c>-weather mist</c>; off by default. <c>-weatherSeed N</c> makes the
    /// same choices again and <c>-weatherFast N</c> lets time run N times faster for them (both for tests). The last one wins.
    /// </summary>
    public struct WeatherLaunchOptions
    {
        public WeatherMode Mode;
        public string Kind;
        public ulong? Seed;

        /// <summary>1 = as the plan says.</summary>
        public float Fast;

        public static WeatherLaunchOptions Parse(IReadOnlyList<string> args, List<string> warnings = null)
        {
            var options = new WeatherLaunchOptions { Fast = 1f };
            for (var i = 0; i < args.Count; i++)
            {
                var next = i + 1 < args.Count ? args[i + 1] : string.Empty;
                if (Is(args[i], "-weather"))
                {
                    if (next.Length == 0 || next[0] == '-')
                    {
                        warnings?.Add("-weather needs off, auto or a kind; it is ignored");
                        continue;
                    }

                    options.Mode = Is(next, "off") ? WeatherMode.Off : Is(next, "auto") ? WeatherMode.Auto : WeatherMode.Fixed;
                    options.Kind = options.Mode == WeatherMode.Fixed ? next : null;
                }
                else if (Is(args[i], "-weatherSeed"))
                {
                    if (ulong.TryParse(next, out var seed)) options.Seed = seed;
                    else warnings?.Add($"-weatherSeed '{next}' is not a whole number; it is ignored");
                }
                else if (Is(args[i], "-weatherFast"))
                {
                    if (float.TryParse(next, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var fast) &&
                        fast >= 1f && fast <= 1000f)
                    {
                        options.Fast = fast;
                    }
                    else
                    {
                        warnings?.Add($"-weatherFast '{next}' is not a number from 1 to 1000; it is ignored");
                    }
                }
            }

            return options;
        }

        private static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Server: which weather it is and what comes next (ADR 044 W3). Only server builds and the editor have it
    /// (<see cref="WeatherServerFactory"/>). Main thread.
    /// </summary>
    public interface IWeatherServer : IWorldControl
    {
        WeatherMode Mode { get; }
        WeatherState State { get; }

        /// <summary>Once per server tick; it looks at the plan once a second.</summary>
        void Tick(uint tick);

        void AppendJson(StringBuilder json);
    }

    /// <summary>Makes the weather service by its type name; null in client builds.</summary>
    public static class WeatherServerFactory
    {
        public const string TypeName = "Game.Weather.Server.WeatherService, Game.Weather.Server";

        /// <param name="plan">Null = this map has no weather.</param>
        /// <param name="seed">Another one for each run.</param>
        public static IWeatherServer Create(WeatherCatalog catalog, WeatherPlan plan, in WeatherLaunchOptions options, ulong seed)
        {
            var type = Type.GetType(TypeName, throwOnError: false);
            return type != null ? (IWeatherServer)Activator.CreateInstance(type, catalog, plan, options, seed) : null;
        }
    }
}
