using System.Collections.Generic;
using System.Globalization;
using Game.Net;
using Game.Weather.Server;
using UnityEditor;

namespace Game.Weather.Editor
{
    /// <summary>What Tools &gt; Weather says and works out, without a window.</summary>
    public static class WeatherEdits
    {
        public static WeatherCatalog Load() => AssetDatabase.LoadAssetAtPath<WeatherCatalog>(WeatherContentGenerator.CatalogPath);

        /// <summary>
        /// Every weather of the first hours of a server, by the same service that runs on it: "0:00 Clear", "0:31 Overcast".
        /// </summary>
        public static List<string> Sample(WeatherCatalog catalog, WeatherPlan plan, ulong seed, int minutes = 180)
        {
            var service = new WeatherService(catalog, plan, new WeatherLaunchOptions { Mode = WeatherMode.Auto, Fast = 1f }, seed);
            var lines = new List<string>();
            var revision = 0;
            for (var second = 0; second < minutes * 60; second++)
            {
                service.Tick((uint)second * NetworkTimings.ServerTickRate);
                if (service.State.Revision != revision)
                {
                    revision = service.State.Revision;
                    lines.Add(string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}  {2}", second / 3600, second / 60 % 60, catalog.Kinds[service.State.To].DisplayName));
                }
            }

            return lines;
        }

        /// <summary>
        /// About which part of the time each line of a plan is there, percent: how often it is chosen and how long it stays.
        /// What may not follow what is counted too.
        /// </summary>
        public static float[] Shares(WeatherPlan plan)
        {
            var count = plan.Turns.Count;
            var at = new double[count];
            if (count == 0)
            {
                return new float[0];
            }

            // How often each comes in the long run: the choice, repeated until nothing changes any more.
            at[0] = 1d;
            for (var round = 0; round < 500; round++)
            {
                var next = new double[count];
                for (var from = 0; from < count; from++)
                {
                    double sum = 0d;
                    foreach (var turn in plan.Turns)
                    {
                        sum += WeatherPlan.MayFollow(turn, plan.Turns[from].Weather) ? turn.Weight : 0;
                    }

                    for (var to = 0; to < count; to++)
                    {
                        var share = sum > 0d ? (WeatherPlan.MayFollow(plan.Turns[to], plan.Turns[from].Weather) ? plan.Turns[to].Weight / sum : 0d) : to == from ? 1d : 0d;
                        next[to] += at[from] * (0.5d * share + (to == from ? 0.5d : 0d)); // half of it stays: else two kinds in turn never settle
                    }
                }

                at = next;
            }

            var whole = 0d;
            for (var i = 0; i < count; i++)
            {
                at[i] *= (plan.Turns[i].ShortestMinutes + plan.Turns[i].LongestMinutes) * 0.5d;
                whole += at[i];
            }

            var shares = new float[count];
            for (var i = 0; i < count; i++)
            {
                shares[i] = whole > 0d ? (float)(100d * at[i] / whole) : 0f;
            }

            return shares;
        }

        /// <summary>How much of a body is fog, for a person who chooses the numbers.</summary>
        public static string FogWords(WeatherDefinition kind) => !kind.OwnFog ? "Fog as the map has it."
            : string.Format(CultureInfo.InvariantCulture, "A player 88 m away is {0:0} % fog (at most {1:0}), one 160 m away {2:0} % (at most {3:0}).",
                100f * WeatherDefinition.FogAt(WeatherDefinition.SentMetres, kind.FogStart, kind.FogEnd), 100f * WeatherDefinition.MostFogSent,
                100f * WeatherDefinition.FogAt(WeatherDefinition.ScopeMetres, kind.FogStart, kind.FogEnd), 100f * WeatherDefinition.MostFogScope);
    }
}
