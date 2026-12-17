using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.DevTools.Editor;
using Game.Net;
using UnityEditor;
using UnityEngine;

namespace Game.Missions.Editor
{
    /// <summary>
    /// Creates the first missions (ADR 013) when they are missing. A mission that exists keeps its values: they belong to the
    /// owner and the Mission Editor. Batch: <c>-executeMethod Game.Missions.Editor.MissionContentGenerator.CreateFromCommandLine</c>.
    /// </summary>
    public static class MissionContentGenerator
    {
        public const string Folder = "Assets/Game/Content/Missions";
        public const string CatalogPath = Folder + "/Resources/" + MissionCatalog.ResourcePath + ".asset";

        [MenuItem("Tools/Setup/Create Mission Content", priority = 7)]
        public static MissionCatalog Ensure()
        {
            Directory.CreateDirectory(Folder + "/Resources");
            AssetDatabase.Refresh();
            var missions = new[]
            {
                Mission("mission.t03", "For Whom It Rings", "St Brigid",
                    new[]
                    {
                        Step("T03-1", "Recover the donated food", MissionStepKind.Hold, 3f, 2f),
                        Step("T03-2", "Check the shelter roll", MissionStepKind.Hold, 3f, 2f),
                        Step("T03-3", "Ring the all clear", MissionStepKind.Hold, 5f, 2f, 90f),
                    },
                    ("ammo.9mm", 45), ("ammo.45acp", 30), ("ammo.12g", 10)),
                Mission("mission.k16", "Last Signal", "Fort Kestrel",
                    new[]
                    {
                        Step("K01", "Start the generator", MissionStepKind.Hold, 6f, 2f, 80f),
                        Step("K02", "Take the recorder", MissionStepKind.Hold, 2f, 2f),
                        Step("K03", "Protect the uplink while it sends", MissionStepKind.Stay, 12f, 6f),
                        Step("K04", "Wait in the orange square", MissionStepKind.Stay, 5f, 4f),
                    },
                    ("ammo.556", 90), ("ammo.762", 30), ("ammo.12g", 20), ("helmet.combat", 1), ("armor.vest_light", 1)),
            };

            var catalog = AssetDatabase.LoadAssetAtPath<MissionCatalog>(CatalogPath);
            if (catalog == null)
            {
                catalog = ScriptableObject.CreateInstance<MissionCatalog>();
                AssetDatabase.CreateAsset(catalog, CatalogPath);
            }

            var missing = missions.Where(m => !catalog.Missions.Contains(m)).ToArray();
            if (missing.Length > 0)
            {
                catalog.Missions = catalog.Missions.Concat(missing).ToArray(); // at the end: the place in the list goes over the wire
                EditorUtility.SetDirty(catalog);
            }

            AssetDatabase.SaveAssets();
            Debug.Log($"[Missions] content ready, {catalog.Missions.Length} missions, hash {StableHash.Format(catalog.ComputeHash())}");
            return catalog;
        }

        public static void CreateFromCommandLine() => EditorTaskRunner.Run("Create Mission Content", () =>
        {
            Ensure();
            var problems = MissionEdits.AllProblems();
            if (problems.Count > 0)
            {
                throw new System.InvalidOperationException(string.Join("\n", problems));
            }
        });

        private static MissionStep Step(string station, string text, MissionStepKind kind, float seconds, float radius, float noise = 0f) =>
            new MissionStep { StationId = station, Text = text, Kind = kind, Seconds = seconds, RadiusM = radius, NoiseM = noise };

        private static MissionDefinition Mission(string id, string title, string place, MissionStep[] steps, params (string Item, int Amount)[] rewards)
        {
            var path = $"{Folder}/{id}.asset";
            var mission = AssetDatabase.LoadAssetAtPath<MissionDefinition>(path);
            if (mission != null)
            {
                return mission;
            }

            mission = ScriptableObject.CreateInstance<MissionDefinition>();
            (mission.Id, mission.Title, mission.Place, mission.Steps) = (id, title, place, steps);
            mission.Rewards = rewards.Select(r => new MissionReward { ItemId = r.Item, Amount = r.Amount }).ToArray();
            AssetDatabase.CreateAsset(mission, path);
            return mission;
        }
    }
}
