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
    /// Creates the missions (ADR 013, ADR 029) when they are missing. A mission that exists keeps its values: they belong to the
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

                // ADR 029, in the order of the catalog: the easy loop first.
                Mission("mission.05", "Cold Embers", "Camp Juniper",
                    new[]
                    {
                        Step("05-1", "Recover the dry tinder", MissionStepKind.Hold, 1.5f, 2f),
                        Step("05-2", "Mark the firepit", MissionStepKind.Hold, 3f, 2f),
                    },
                    ("backpack.small", 1), ("food.beans", 1), ("drink.water", 1)),
                Mission("mission.04", "The Last Catch", "Reedwater landing",
                    new[]
                    {
                        Step("04-1", "Find the net knife", MissionStepKind.Hold, 1.5f, 2f),
                        Step("04-2", "Haul in the fish trap", MissionStepKind.Hold, 4f, 2f),
                    },
                    ("food.beans", 3), ("med.bandage", 1)),
                Mission("mission.02", "Smoke on the Lake", "North shore cabin",
                    new[]
                    {
                        Step("02-1", "Read the keeper's journal", MissionStepKind.Hold, 2f, 2f),
                        Step("02-2", "Light the rescue lantern", MissionStepKind.Hold, 3f, 2f),
                    },
                    ("food.beans", 2), ("ammo.12g", 6)),
                Mission("mission.w01", "Lost Trail", "North wood",
                    new[]
                    {
                        Step("W01-1", "Read the trail notes", MissionStepKind.Hold, 2f, 2f),
                        Step("W01-2", "Place the trail light", MissionStepKind.Hold, 3f, 2f),
                    },
                    ("drink.water", 2), ("food.beans", 1), ("med.bandage", 1)),
                Mission("mission.w02", "Fence Line", "Western pasture",
                    new[]
                    {
                        Step("W02-1", "Collect the fence wire", MissionStepKind.Hold, 2f, 2f),
                        Step("W02-2", "Restore the fence alarm", MissionStepKind.Hold, 4f, 2f, 30f),
                    },
                    ("weapon.melee_fireaxe", 1), ("ammo.9mm", 10)),
                Mission("mission.w03", "Woodland Relay", "East wood",
                    new[]
                    {
                        Step("W03-1", "Find the battery tin", MissionStepKind.Hold, 2f, 2f),
                        Step("W03-2", "Listen to the ranger channel", MissionStepKind.Stay, 8f, 4f),
                    },
                    ("ammo.9mm", 20), ("med.bandage", 1), ("drink.water", 1)),
                Mission("mission.03", "Bitter Harvest", "Moss Orchard",
                    new[]
                    {
                        Step("03-1", "Identify the clean rows", MissionStepKind.Hold, 2f, 2f),
                        Step("03-2", "Salvage the sealed fruit", MissionStepKind.Hold, 4f, 2f, 50f),
                    },
                    ("food.beans", 4), ("drink.water", 2), ("ammo.12g", 8)),
                Mission("mission.08", "Dry Season", "Flax farm",
                    new[]
                    {
                        Step("08-1", "Find the pump handle", MissionStepKind.Hold, 2f, 2f),
                        Step("08-2", "Prime the farm well", MissionStepKind.Hold, 5f, 2f, 60f),
                    },
                    ("drink.water", 4), ("food.beans", 2), ("ammo.9mm", 25)),
                Mission("mission.12", "Clear Water", "County water",
                    new[]
                    {
                        Step("12-1", "Flush the intake", MissionStepKind.Hold, 4f, 2f, 70f),
                        Step("12-2", "Wait for the water test", MissionStepKind.Stay, 10f, 4f),
                    },
                    ("drink.water", 4), ("med.bandage", 3), ("ammo.45acp", 20)),
                Mission("mission.t02", "Second Shift", "Mill End",
                    new[]
                    {
                        Step("T02-1", "Take the drive belt", MissionStepKind.Hold, 3f, 2f),
                        Step("T02-2", "Restart the mill motor", MissionStepKind.Hold, 5f, 2f, 90f),
                        Step("T02-3", "Release the flour stock", MissionStepKind.Hold, 4f, 2f),
                    },
                    ("ammo.9mm", 30), ("ammo.556", 30), ("ammo.12g", 10), ("med.medkit", 1)),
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
