using System;
using System.Collections.Generic;
using System.Globalization;
using Game.Core;

namespace Game.DevTools
{
    /// <summary>One measurement: a place on the map, how many zombies and how many players stand there.</summary>
    public struct BenchCase
    {
        public string Name;
        public float X, Z, Yaw;
        public int Zombies, Players;
    }

    /// <summary>
    /// What the page address asks the benchmark for (ADR 027): <c>?bench=town:40,mall:80:4&amp;seconds=20</c> is 40 zombies
    /// in the town, then 80 zombies and 4 players in the mall. Pure.
    /// </summary>
    public sealed class BenchPlan
    {
        /// <summary><see cref="Game.Net.MapInfo.MapId"/> of the only map the places are on.</summary>
        public const string Map = "aldervale";

        public const int MaxZombies = 300;
        public const int MaxPlayers = 40;

        /// <summary>Heavy, heaviest and light places of Alder Vale, measured in MAP_PERFORMANCE: x, z, yaw.</summary>
        private static readonly Dictionary<string, (float X, float Z, float Yaw)> Places =
            new Dictionary<string, (float, float, float)>(StringComparer.OrdinalIgnoreCase)
            {
                ["town"] = (0f, -120f, 0f),        // High Street, Alder Crossing
                ["mall"] = (-228f, 58f, 39f),      // inside Pacific Mall
                ["field"] = (-370f, -268f, 205f),  // pasture
            };

        /// <summary>What <c>bench=all</c> measures.</summary>
        public const string All = "town:0,town:40,town:80,mall:40,field:40";

        public readonly List<BenchCase> Cases = new List<BenchCase>();
        public float SettleSeconds = 5f;
        public float Seconds = 20f;

        /// <summary>Overrides for one page load, to compare without a new build. Null = as the build has it.</summary>
        public float? ShadowDistance, DetailBias;

        /// <summary><c>picture=low</c>, <c>medium</c> or <c>high</c>: the player's setting (ADR 035). What is stored in the browser never counts.</summary>
        public PictureLevel Picture = PictureLevel.Medium;

        /// <summary><c>weather=overcast</c>: this kind, whole, from the first case on (ADR 044). Null = clear, as always.</summary>
        public string Weather;

        /// <summary><c>time=13.5</c>: the hour of the day, standing still (ADR 048). Null = the map's own evening, as always.</summary>
        public float? Time;

        /// <summary><c>physics=1</c>: also what a physics step costs.</summary>
        public bool Physics;

        /// <summary>Null when the address does not ask for a benchmark. Wrong parts are named in <paramref name="problem"/>.</summary>
        public static BenchPlan Parse(string url, out string problem)
        {
            problem = null;
            var asked = Value(url, "bench");
            if (string.IsNullOrEmpty(asked))
            {
                return null;
            }

            var plan = new BenchPlan();
            foreach (var part in (asked == "all" ? All : asked).Split(','))
            {
                var bits = part.Split(':');
                if (!Places.TryGetValue(bits[0], out var place) || bits.Length > 3 ||
                    !Count(bits, 1, MaxZombies, out var zombies) || !Count(bits, 2, MaxPlayers, out var players))
                {
                    problem = $"'{part}' is not place:zombies:players with one of {string.Join(", ", Places.Keys)}";
                    continue;
                }

                plan.Cases.Add(new BenchCase { Name = part, X = place.X, Z = place.Z, Yaw = place.Yaw, Zombies = zombies, Players = players });
            }

            plan.Seconds = Number(url, "seconds", 1f, 300f, ref problem) ?? plan.Seconds;
            plan.SettleSeconds = Number(url, "settle", 0f, 60f, ref problem) ?? plan.SettleSeconds;
            plan.ShadowDistance = Number(url, "shadow", 0f, 500f, ref problem);
            plan.DetailBias = Number(url, "lod", 0.1f, 10f, ref problem);
            plan.Physics = Value(url, "physics") == "1";
            plan.Weather = Value(url, "weather");
            if (plan.Weather == string.Empty) plan.Weather = null;
            plan.Time = Number(url, "time", 0f, 23.99f, ref problem);
            var picture = Value(url, "picture");
            if (!string.IsNullOrEmpty(picture))
            {
                var at = Array.FindIndex(Enum.GetNames(typeof(PictureLevel)), n => n.Equals(picture, StringComparison.OrdinalIgnoreCase));
                if (at >= 0) plan.Picture = (PictureLevel)at;
                else problem = $"picture={picture} is not low, medium or high";
            }

            return plan;
        }

        private static bool Count(string[] bits, int at, int most, out int count)
        {
            count = 0;
            return at >= bits.Length ||
                   int.TryParse(bits[at], NumberStyles.None, CultureInfo.InvariantCulture, out count) && count <= most;
        }

        /// <summary>Null when it is not asked for. A wrong value is a problem, never silently another one.</summary>
        private static float? Number(string url, string name, float least, float most, ref string problem)
        {
            var asked = Value(url, name);
            if (string.IsNullOrEmpty(asked))
            {
                return null;
            }

            if (float.TryParse(asked, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value >= least && value <= most)
            {
                return value;
            }

            problem = string.Format(CultureInfo.InvariantCulture, "{0}={1} is not a number from {2} to {3}", name, asked, least, most);
            return null;
        }

        /// <summary>The value of a switch in a page address, or null.</summary>
        internal static string Value(string url, string name)
        {
            var at = (url ?? string.Empty).IndexOf('?');
            if (at < 0)
            {
                return null;
            }

            foreach (var pair in url.Substring(at + 1).Split('#')[0].Split('&'))
            {
                if (pair.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
                {
                    return Uri.UnescapeDataString(pair.Substring(name.Length + 1));
                }
            }

            return null;
        }
    }
}
