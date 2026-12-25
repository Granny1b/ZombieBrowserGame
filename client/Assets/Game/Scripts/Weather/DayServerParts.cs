using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Game.Net;

namespace Game.Weather
{
    /// <summary>
    /// Server: <c>-time off | auto | HH[:MM]</c>, e.g. <c>-time 21:30</c> (stands still); off by default = the map's own evening,
    /// and admins cannot change it. <c>-dayMinutes N</c> and <c>-nightMinutes N</c> say how long light and night last, real
    /// minutes, <c>-nightLight N</c> how bright the nights are, percent. Without an option its variable of the environment counts.
    /// The last one wins.
    /// </summary>
    public struct DayLaunchOptions
    {
        public const string TimeVariable = "GAMESERVER_TIME", LightVariable = "GAMESERVER_DAY_MINUTES", NightVariable = "GAMESERVER_NIGHT_MINUTES",
            NightLightVariable = "GAMESERVER_NIGHT_LIGHT";

        public WeatherMode Mode;

        /// <summary>With <see cref="WeatherMode.Fixed"/>: the time, minutes since midnight.</summary>
        public int Minutes;

        public int LightMinutes, NightMinutes, NightLight;

        public static DayLaunchOptions Parse(IReadOnlyList<string> args, List<string> warnings = null, Func<string, string> env = null)
        {
            var usual = DayState.None;
            var options = new DayLaunchOptions { LightMinutes = usual.LightMinutes, NightMinutes = usual.NightMinutes, NightLight = usual.NightLight };
            foreach (var (name, variable) in new[]
                     {
                         ("-time", TimeVariable), ("-dayMinutes", LightVariable), ("-nightMinutes", NightVariable), ("-nightLight", NightLightVariable),
                     })
            {
                options.Take(name, variable, env?.Invoke(variable)?.Trim(), true, warnings);
                for (var i = 0; i < args.Count; i++)
                {
                    if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                    {
                        options.Take(name, name, i + 1 < args.Count ? args[i + 1] : string.Empty, false, warnings);
                    }
                }
            }

            return options;
        }

        private void Take(string name, string from, string value, bool mayBeEmpty, List<string> warnings)
        {
            if (string.IsNullOrEmpty(value))
            {
                if (!mayBeEmpty) warnings?.Add($"{from} needs a value; it is ignored");
                return;
            }

            if (name == "-time")
            {
                if (string.Equals(value, "off", StringComparison.OrdinalIgnoreCase)) Mode = WeatherMode.Off;
                else if (string.Equals(value, "auto", StringComparison.OrdinalIgnoreCase)) Mode = WeatherMode.Auto;
                else if (TryTime(value, out var minutes)) (Mode, Minutes) = (WeatherMode.Fixed, minutes);
                else warnings?.Add($"{from} '{value}' is not off, auto or a time like 21:30; it is ignored");
                return;
            }

            var isLight = name == "-nightLight";
            var (least, most) = isLight ? (DayState.LeastNightLight, DayState.MostNightLight) : (DayState.LeastMinutes, DayState.MostMinutes);
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < least || number > most)
            {
                warnings?.Add($"{from} '{value}' is not a whole number from {least} to {most}; it is ignored");
            }
            else if (isLight) NightLight = number;
            else if (name == "-dayMinutes") LightMinutes = number;
            else NightMinutes = number;
        }

        private static bool TryTime(string text, out int minutes)
        {
            minutes = 0;
            var parts = text.Split(':');
            var minute = 0;
            if (parts.Length > 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hour) || hour > 23 ||
                parts.Length == 2 && (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out minute) || minute > 59))
            {
                return false;
            }

            minutes = hour * 60 + minute;
            return true;
        }
    }

    /// <summary>Server: what time it is (ADR 048 D3). Only server builds and the editor have it (<see cref="DayServerFactory"/>).</summary>
    public interface IDayServer
    {
        WeatherMode Mode { get; }
        DayState State { get; }

        /// <summary>For the admin panel: the time, the lengths of day and night, the light at night.</summary>
        IReadOnlyList<IWorldControl> Controls { get; }

        /// <summary>Once per server tick.</summary>
        void Tick(uint tick);

        void AppendJson(StringBuilder json);
    }

    /// <summary>Makes the clock by its type name; null in client builds.</summary>
    public static class DayServerFactory
    {
        public const string TypeName = "Game.Weather.Server.DayService, Game.Weather.Server";

        /// <param name="day">Null = this map has no day.</param>
        /// <param name="realMinutes">The real clock.</param>
        public static IDayServer Create(DayProfile day, in DayLaunchOptions options, Func<double> realMinutes)
        {
            var type = Type.GetType(TypeName, throwOnError: false);
            return type != null ? (IDayServer)Activator.CreateInstance(type, day, options, realMinutes) : null;
        }
    }
}
