using System.Collections.Generic;
using UnityEngine;

namespace Game.Weather
{
    /// <summary>
    /// Which weather a map has, and how the server chooses by itself (ADR 044 W3): <c>Content/Weather/Maps/&lt;map&gt;.asset</c>.
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Weather/Plan of a map", fileName = "map")]
    public sealed class WeatherPlan : ScriptableObject
    {
        [Tooltip("As in the map's MapInfo, e.g. aldervale")]
        public string MapId = string.Empty;

        [Tooltip("One map can have several plans; this one's name for the server's settings, e.g. stormy. Never changes once it was used.")]
        public string Id = "usual";

        [Tooltip("What an admin reads.")]
        public string DisplayName = "Changing";

        [Tooltip("The first one is what a server starts with.")]
        public List<WeatherTurn> Turns = new List<WeatherTurn>();

        [Tooltip("How long a change takes when the server makes it, seconds.")]
        [Range(5f, 600f)] public float ChangeSeconds = 120f;

        public bool Has(WeatherDefinition weather) => weather != null && Turns.Exists(turn => turn.Weather == weather);

        /// <summary>What is wrong, in plain words; empty when all is well.</summary>
        public List<string> Validate(WeatherCatalog catalog)
        {
            var problems = new List<string>();
            if (string.IsNullOrWhiteSpace(MapId)) problems.Add($"{name}: it does not say for which map it is.");
            if (string.IsNullOrWhiteSpace(Id) || string.IsNullOrWhiteSpace(DisplayName)) problems.Add($"{name}: it needs an id and a name.");
            if (Turns.Count == 0)
            {
                problems.Add($"{name}: it has no weather.");
                return problems;
            }

            var seen = new HashSet<WeatherDefinition>();
            foreach (var turn in Turns)
            {
                if (turn.Weather == null || catalog.IndexOf(turn.Weather) < 0)
                {
                    problems.Add($"{name}: one line has no weather, or one that is not in the list of all kinds.");
                    continue;
                }

                var kind = turn.Weather.DisplayName;
                if (!seen.Add(turn.Weather)) problems.Add($"{name}: {kind} is there twice.");
                if (turn.LongestMinutes < turn.ShortestMinutes) problems.Add($"{name}: {kind} stays at most shorter than at least.");
                if (turn.ShortestMinutes * 60f < ChangeSeconds) problems.Add($"{name}: {kind} can be over before the change to it is ({ChangeSeconds:0} s).");
                if (turn.Weight < 0) problems.Add($"{name}: {kind} has a weight below 0.");
            }

            if (problems.Count == 0)
            {
                foreach (var turn in Turns)
                {
                    if (!Turns.Exists(next => MayFollow(next, turn.Weather)))
                    {
                        problems.Add($"{name}: nothing may come after {turn.Weather.DisplayName}.");
                    }
                }
            }

            return problems;
        }

        /// <summary>Whether the server may choose this line after a kind. The same one again counts as staying.</summary>
        public static bool MayFollow(WeatherTurn next, WeatherDefinition now) =>
            next.Weight > 0 && (next.NotAfter == null || System.Array.IndexOf(next.NotAfter, now) < 0);
    }
}
