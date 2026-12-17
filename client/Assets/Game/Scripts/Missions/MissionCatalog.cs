using System;
using System.Collections.Generic;
using Game.Net;
using UnityEngine;

namespace Game.Missions
{
    /// <summary>Every mission in wire order (append, never reorder). Loaded from <c>Resources</c> by server and clients.</summary>
    [CreateAssetMenu(menuName = "Game/Missions/Mission Catalog", fileName = "MissionCatalog")]
    public sealed class MissionCatalog : ScriptableObject
    {
        public const string ResourcePath = "MissionCatalog";
        public const int MaxMissions = 255;

        public MissionDefinition[] Missions = Array.Empty<MissionDefinition>();

        public static MissionCatalog Load() => Resources.Load<MissionCatalog>(ResourcePath);

        public uint ComputeHash()
        {
            var h = StableHash.Add(StableHash.Begin(), Missions.Length);
            foreach (var mission in Missions)
            {
                h = StableHash.Add(h, mission != null ? mission.ComputeHash() : 0u);
            }

            return h;
        }

        public List<string> Validate()
        {
            var problems = new List<string>();
            var ids = new HashSet<string>();
            if (Missions.Length > MaxMissions)
            {
                problems.Add($"There are more than {MaxMissions} missions.");
            }

            foreach (var mission in Missions)
            {
                if (mission == null)
                {
                    problems.Add("A mission in the list is missing.");
                    continue;
                }

                if (!ids.Add(mission.Id))
                {
                    problems.Add($"Two missions have the id {mission.Id}.");
                }

                foreach (var problem in mission.Validate())
                {
                    problems.Add($"{(string.IsNullOrWhiteSpace(mission.Title) ? mission.name : mission.Title)}: {problem}");
                }
            }

            return problems;
        }
    }
}
