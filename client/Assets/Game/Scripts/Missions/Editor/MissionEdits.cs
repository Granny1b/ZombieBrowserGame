using System;
using System.Collections.Generic;
using System.Linq;
using Game.Inventory;
using Game.Inventory.Editor;
using Game.Zombies;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Game.Missions.Editor
{
    /// <summary>What the Mission Editor does to a mission, and what it checks. Undo and saving are the window's.</summary>
    public static class MissionEdits
    {
        // ------------------------------------------------------------------ steps

        public static void AddStep(MissionDefinition mission) => mission.Steps = mission.Steps.Append(new MissionStep()).ToArray();

        public static void RemoveStep(MissionDefinition mission, int step) => mission.Steps = mission.Steps.Where((_, i) => i != step).ToArray();

        /// <param name="by">-1 = earlier, 1 = later. False when it is at that end already.</param>
        public static bool MoveStep(MissionDefinition mission, int step, int by)
        {
            var to = step + by;
            if (to < 0 || to >= mission.Steps.Length)
            {
                return false;
            }

            (mission.Steps[step], mission.Steps[to]) = (mission.Steps[to], mission.Steps[step]);
            return true;
        }

        // ------------------------------------------------------------------ the crate

        /// <summary>False when it is in the crate already: then its amount is what to change.</summary>
        public static bool AddReward(MissionDefinition mission, string itemId)
        {
            if (mission.Rewards.Any(r => r.ItemId == itemId))
            {
                return false;
            }

            var amount = itemId.StartsWith("ammo.", StringComparison.Ordinal) ? 30 : 1;
            mission.Rewards = mission.Rewards.Append(new MissionReward { ItemId = itemId, Amount = amount }).ToArray();
            return true;
        }

        public static void RemoveReward(MissionDefinition mission, int reward) =>
            mission.Rewards = mission.Rewards.Where((_, i) => i != reward).ToArray();

        // ------------------------------------------------------------------ places

        /// <summary>The places of a scene by id, with the name they have on the map.</summary>
        public static SortedDictionary<string, string> StationsIn(Scene scene)
        {
            var stations = new SortedDictionary<string, string>(StringComparer.Ordinal);
            if (scene.IsValid() && scene.isLoaded)
            {
                foreach (var station in scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<MissionStation>()))
                {
                    stations.TryAdd(station.StationId, station.name);
                }
            }

            return stations;
        }

        /// <summary>
        /// What is wrong with a map's places, empty = fine. A scene without any, like the grey box, has no missions and that
        /// is fine; a map with some must have the places of every mission, or one would be missing without a word.
        /// </summary>
        public static List<string> MapProblems(MissionCatalog catalog, ICollection<string> stations)
        {
            var problems = new List<string>();
            if (catalog == null || stations.Count == 0)
            {
                return problems;
            }

            foreach (var mission in catalog.Missions.Where(m => m != null))
            {
                foreach (var step in mission.Steps.Where(s => !stations.Contains(s.StationId)))
                {
                    problems.Add($"{mission.Title}: the place {step.StationId} is not on this map.");
                }
            }

            return problems;
        }

        // ------------------------------------------------------------------ checks

        public static MissionCatalog LoadCatalog() => AssetDatabase.LoadAssetAtPath<MissionCatalog>(MissionContentGenerator.CatalogPath);

        public static ItemDefinition[] Items()
        {
            var items = ItemContentGenerator.LoadItems().Items;
            return items != null ? items.Items.Where(i => i != null).ToArray() : Array.Empty<ItemDefinition>();
        }

        /// <summary>The kinds of zombie by id, with the names of the zombie content.</summary>
        public static SortedDictionary<string, string> ZombieKinds()
        {
            var kinds = new SortedDictionary<string, string>(StringComparer.Ordinal);
            var catalog = ZombieCatalog.Active;
            foreach (var definition in catalog != null ? catalog.Definitions.Where(d => d != null) : Array.Empty<ZombieDefinition>())
            {
                kinds.TryAdd(definition.Id, string.IsNullOrWhiteSpace(definition.DisplayName) ? definition.Id : definition.DisplayName);
            }

            return kinds;
        }

        /// <summary>Guards of a kind that does not exist (any more) would never come, without a word.</summary>
        public static List<string> GuardProblems(MissionDefinition mission)
        {
            var problems = new List<string>();
            var kinds = ZombieKinds();
            for (var i = 0; i < mission.Steps.Length; i++)
            {
                var guard = mission.Steps[i].Guard;
                if (guard.IsSet && !string.IsNullOrWhiteSpace(guard.ZombieId) && !kinds.ContainsKey(guard.ZombieId))
                {
                    problems.Add($"Step {i + 1}: the zombie {guard.ZombieId} does not exist any more.");
                }
            }

            return problems;
        }

        /// <summary>A thing in the crate that does not exist (any more) would cost the player the whole crate.</summary>
        public static List<string> Problems(MissionDefinition mission, IReadOnlyCollection<ItemDefinition> items)
        {
            var problems = mission.Validate();
            foreach (var reward in mission.Rewards.Where(r => !string.IsNullOrWhiteSpace(r.ItemId) && items.All(i => i.Id != r.ItemId)))
            {
                problems.Add($"{reward.ItemId} in the crate does not exist any more.");
            }

            problems.AddRange(GuardProblems(mission));
            foreach (var twice in mission.Steps.GroupBy(s => s.StationId).Where(g => g.Count() > 1 && !string.IsNullOrWhiteSpace(g.Key)))
            {
                problems.Add($"Two steps are at the same place ({twice.Key}).");
            }

            return problems;
        }

        /// <summary>Everything wrong with all missions. A server build stops on it.</summary>
        public static List<string> AllProblems()
        {
            var catalog = LoadCatalog();
            if (catalog == null)
            {
                return new List<string> { "The list of missions is missing. Use the menu Tools > Setup > Create Mission Content." };
            }

            var problems = catalog.Validate();
            if (problems.Count == 0)
            {
                var items = Items();
                problems.AddRange(catalog.Missions.SelectMany(m => Problems(m, items).Select(p => $"{m.Title}: {p}")));
            }

            return problems;
        }
    }
}
