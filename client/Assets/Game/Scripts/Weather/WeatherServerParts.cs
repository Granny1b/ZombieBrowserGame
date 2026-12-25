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
    /// Server: <c>-weather off | auto | &lt;kind&gt;</c>, e.g. <c>-weather mist</c>; off by default. Without the option the
    /// environment's <c>GAMESERVER_WEATHER</c> counts. <c>-weatherProfile &lt;id&gt;</c> (<c>GAMESERVER_WEATHER_PROFILE</c>)
    /// chooses one of the map's plans, e.g. stormy; without it the first one counts. <c>-weatherSeed N</c> makes the
    /// same choices again and <c>-weatherFast N</c> lets time run N times faster for them (both for tests). The last one wins.
    /// </summary>
    public struct WeatherLaunchOptions
    {
        public const string Variable = "GAMESERVER_WEATHER", ProfileVariable = "GAMESERVER_WEATHER_PROFILE";

        public WeatherMode Mode;
        public string Kind;
        public ulong? Seed;

        /// <summary>The id of a plan. Null = the map's first one.</summary>
        public string Profile;

        /// <summary>1 = as the plan says.</summary>
        public float Fast;

        public static WeatherLaunchOptions Parse(IReadOnlyList<string> args, List<string> warnings = null, Func<string, string> env = null)
        {
            var options = new WeatherLaunchOptions { Fast = 1f };
            options.Choose(env?.Invoke(Variable)?.Trim());
            var profile = env?.Invoke(ProfileVariable)?.Trim();
            options.Profile = string.IsNullOrEmpty(profile) ? null : profile;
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

                    options.Choose(next);
                }
                else if (Is(args[i], "-weatherProfile"))
                {
                    if (next.Length > 0 && next[0] != '-') options.Profile = next;
                    else warnings?.Add("-weatherProfile needs the id of a plan; it is ignored");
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

        private void Choose(string weather)
        {
            Mode = string.IsNullOrEmpty(weather) || Is(weather, "off") ? WeatherMode.Off : Is(weather, "auto") ? WeatherMode.Auto : WeatherMode.Fixed;
            Kind = Mode == WeatherMode.Fixed ? weather : null;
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

        /// <summary>Which plan it chooses by, for the admin panel.</summary>
        IWorldControl Profiles { get; }

        /// <summary>Once per server tick; it looks at the plan once a second.</summary>
        void Tick(uint tick);

        void AppendJson(StringBuilder json);
    }

    /// <summary>Makes the weather service by its type name; null in client builds.</summary>
    public static class WeatherServerFactory
    {
        public const string TypeName = "Game.Weather.Server.WeatherService, Game.Weather.Server";

        /// <param name="plans">The map's; empty = this map has no weather.</param>
        /// <param name="seed">Another one for each run.</param>
        public static IWeatherServer Create(WeatherCatalog catalog, List<WeatherPlan> plans, in WeatherLaunchOptions options, ulong seed)
        {
            var type = Type.GetType(TypeName, throwOnError: false);
            return type != null ? (IWeatherServer)Activator.CreateInstance(type, catalog, plans, options, seed) : null;
        }
    }
}
