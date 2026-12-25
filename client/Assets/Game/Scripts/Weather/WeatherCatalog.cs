using System.Collections.Generic;
using Game.Net;
using UnityEngine;

namespace Game.Weather
{
    /// <summary>
    /// All kinds of weather and the maps' plans (ADR 044 W9), <c>Content/Weather/Resources/WeatherCatalog.asset</c>, made when
    /// missing by <c>Tools &gt; Setup &gt; Create Weather Content</c>. Server and client load it by name. The order of the
    /// kinds is on the wire: append only, and the first one is always "clear".
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Weather/Catalog", fileName = "WeatherCatalog")]
    public sealed class WeatherCatalog : ScriptableObject
    {
        public const string ResourceName = "WeatherCatalog";
        public const int MaxKinds = 32;

        [Tooltip("Append only: the place in this list is on the wire.")]
        public List<WeatherDefinition> Kinds = new List<WeatherDefinition>();

        [Tooltip("A map's first plan is what a server starts with. Append only, like the kinds.")]
        public List<WeatherPlan> Plans = new List<WeatherPlan>();

        [Tooltip("How each map looks through a day (ADR 048).")]
        public List<DayProfile> Days = new List<DayProfile>();

        [Tooltip("Draws the drops and the flakes. Here so that it is in every build.")]
        public Material Drops;

        public static WeatherCatalog Load() => Resources.Load<WeatherCatalog>(ResourceName);

        public int IndexOf(WeatherDefinition weather) => weather != null ? Kinds.IndexOf(weather) : -1;

        /// <summary>By id, also without "weather." in front. -1 = there is none.</summary>
        public int IndexOf(string id) => Kinds.FindIndex(kind => kind != null &&
            (string.Equals(kind.Id, id, System.StringComparison.OrdinalIgnoreCase) || string.Equals(kind.Id, "weather." + id, System.StringComparison.OrdinalIgnoreCase)));

        /// <summary>Null = this map has no weather: always clear.</summary>
        public WeatherPlan PlanOf(string mapId) => Plans.Find(plan => plan != null && plan.MapId == mapId);

        /// <summary>All plans of a map in their order, which is on the wire.</summary>
        public List<WeatherPlan> PlansOf(string mapId) => Plans.FindAll(plan => plan != null && plan.MapId == mapId);

        /// <summary>Null = this map has no day: always its own evening.</summary>
        public DayProfile DayOf(string mapId) => Days.Find(day => day != null && day.MapId == mapId);

        /// <summary>
        /// For the join: which number means which kind and which plan, and the message bytes. How a kind looks is not in it, like all looks.
        /// </summary>
        public static uint Hash(WeatherCatalog catalog)
        {
            var hash = StableHash.Add(StableHash.Add(StableHash.Begin(), (uint)WeatherCodec.Version), (uint)DayCodec.Version);
            if (catalog != null)
            {
                foreach (var kind in catalog.Kinds)
                {
                    hash = StableHash.Add(hash, kind != null ? kind.Id : string.Empty);
                }

                foreach (var plan in catalog.Plans)
                {
                    hash = StableHash.Add(hash, plan != null ? plan.MapId + "/" + plan.Id : string.Empty);
                }
            }

            return hash;
        }

        /// <summary>What is wrong, in plain words; empty when all is well.</summary>
        public List<string> Validate()
        {
            var problems = new List<string>();
            if (Kinds.Count == 0 || Kinds.Count > MaxKinds)
            {
                problems.Add($"There must be 1 to {MaxKinds} kinds of weather.");
                return problems;
            }

            var ids = new HashSet<string>();
            foreach (var kind in Kinds)
            {
                if (kind == null)
                {
                    problems.Add("The list of all kinds has an empty line.");
                    continue;
                }

                if (!ids.Add(kind.Id)) problems.Add($"{kind.Id} is there twice.");
                problems.AddRange(kind.Validate());
            }

            if (Kinds[0] != null && !IsClear(Kinds[0]))
            {
                problems.Add($"The first kind ({Kinds[0].DisplayName}) must change nothing: it is what \"clear\" means.");
            }

            var maps = new HashSet<string>();
            foreach (var plan in Plans)
            {
                if (plan == null)
                {
                    problems.Add("The list of plans has an empty line.");
                    continue;
                }

                if (!maps.Add(plan.MapId + "/" + plan.Id)) problems.Add($"{plan.MapId} has two plans \"{plan.Id}\".");
                problems.AddRange(plan.Validate(this));
            }

            var days = new HashSet<string>();
            foreach (var day in Days)
            {
                if (day == null)
                {
                    problems.Add("The list of days has an empty line.");
                    continue;
                }

                if (!days.Add(day.MapId)) problems.Add($"{day.MapId} has two days.");
                problems.AddRange(day.Validate());
            }

            if (Drops == null && Kinds.Exists(kind => kind != null && (kind.Rain > 0f || kind.Snow > 0f)))
            {
                problems.Add("There is rain or snow, but nothing that draws it (Drops).");
            }

            return problems;
        }

        private static bool IsClear(WeatherDefinition k) => k.SunScale == 1f && k.ShadowScale == 1f && k.SunColourShare == 0f && k.AmbientScale == 1f &&
                                                             k.AmbientColourShare == 0f && !k.OwnFog && k.FogColourShare == 0f && k.SkyCover == 0f &&
                                                             k.Rain == 0f && k.Snow == 0f && k.Flashes == 0f;
    }
}
