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
    /// Creates the missions (ADR 013, ADR 029, ADR 033) when they are missing. A mission that exists keeps its values: they belong to the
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

                // ADR 033, again from low to high risk. Mission 21 is missing: both its places are inside the safe zone.
                Mission("mission.11", "Collision Report", "Jackknife bend",
                    new[]
                    {
                        Step("11-1", "Find the driver's papers", MissionStepKind.Hold, 2f, 2f),
                        Step("11-2", "Set the warning lamp", MissionStepKind.Hold, 3f, 2f, 40f),
                    },
                    ("ammo.9mm", 20), ("med.bandage", 2), ("food.beans", 1), ("drink.water", 1)),
                Mission("mission.13", "One More Order", "Relay café",
                    new[]
                    {
                        Step("13-1", "Check the final order", MissionStepKind.Hold, 2f, 2f),
                        Step("13-2", "Signal the food pickup", MissionStepKind.Hold, 3f, 2f, 50f),
                    },
                    ("food.beans", 5), ("drink.water", 3), ("ammo.9mm", 10)),
                Mission("mission.15", "Keep the Light", "West Light",
                    new[]
                    {
                        Step("15-1", "Recover the spare lens", MissionStepKind.Hold, 2f, 2f),
                        Step("15-2", "Relight the coast signal", MissionStepKind.Hold, 4f, 2f, 40f),
                    },
                    ("ammo.12g", 10), ("food.beans", 2), ("drink.water", 2)),
                Mission("mission.20", "Storm Window", "Weather Ridge",
                    new[]
                    {
                        Step("20-1", "Read the pressure gauge", MissionStepKind.Hold, 2f, 2f),
                        Step("20-2", "Send the storm warning", MissionStepKind.Stay, 8f, 4f, 60f),
                    },
                    ("ammo.9mm", 25), ("med.bandage", 2), ("drink.water", 2)),
                Mission("mission.01", "Dead Air", "Signal Peak",
                    new[]
                    {
                        Step("01-1", "Collect the antenna leads", MissionStepKind.Hold, 3f, 2f),
                        Step("01-2", "Tune the valley channel", MissionStepKind.Stay, 10f, 4f, 70f),
                    },
                    ("ammo.9mm", 30), ("ammo.556", 20), ("med.medkit", 1)),
                Mission("mission.09", "Running on Empty", "Last Chance",
                    new[]
                    {
                        Step("09-1", "Recover the till code", MissionStepKind.Hold, 2f, 2f),
                        Step("09-2", "Fill the reserve can", MissionStepKind.Hold, 5f, 2f, 70f),
                    },
                    ("ammo.45acp", 25), ("ammo.12g", 10), ("food.beans", 3), ("drink.water", 2)),
                Mission("mission.10", "Loose Load", "Timber cut",
                    new[]
                    {
                        Step("10-1", "Take the ratchet straps", MissionStepKind.Hold, 2f, 2f),
                        Step("10-2", "Lock the log winch", MissionStepKind.Hold, 5f, 2f, 80f),
                    },
                    ("ammo.12g", 15), ("ammo.9mm", 25), ("med.medkit", 1)),
                Mission("mission.17", "Flight 07", "Cargo 07",
                    new[]
                    {
                        Step("17-1", "Read the cargo numbers", MissionStepKind.Hold, 3f, 2f),
                        Step("17-2", "Silence the locator", MissionStepKind.Hold, 4f, 2f, 90f),
                    },
                    ("ammo.556", 30), ("ammo.762", 10), ("food.beans", 2), ("med.bandage", 2)),
                Mission("mission.19", "Red Seal", "Tide Yard",
                    new[]
                    {
                        Step("19-1", "Match the container number", MissionStepKind.Hold, 3f, 2f),
                        Step("19-2", "Break the red seal", MissionStepKind.Hold, 4f, 2f, 80f),
                    },
                    ("ammo.556", 30), ("ammo.9mm", 40), ("ammo.45acp", 20), ("med.medkit", 1)),
                Mission("mission.22", "Final Boarding", "South terminal",
                    new[]
                    {
                        Step("22-1", "Stamp the last ticket", MissionStepKind.Hold, 2f, 2f),
                        Step("22-2", "Call the ferry crew", MissionStepKind.Stay, 8f, 4f, 90f),
                    },
                    ("ammo.556", 20), ("ammo.45acp", 20), ("food.beans", 3), ("drink.water", 3)),
                Mission("mission.06", "Bonded Cargo", "Western freight",
                    new[]
                    {
                        Step("06-1", "Trace the missing seal", MissionStepKind.Hold, 3f, 2f),
                        Step("06-2", "Take the bolt cutters", MissionStepKind.Hold, 2f, 2f),
                        Step("06-3", "Open the bonded freight", MissionStepKind.Hold, 6f, 2f, 100f, guard: "zombie.freight_auditor"),
                    },
                    ("ammo.556", 45), ("ammo.9mm", 30), ("ammo.12g", 15), ("med.medkit", 1)),
                Mission("mission.14", "No Through Road", "Broken Narrows",
                    new[]
                    {
                        Step("14-1", "Find the jumper leads", MissionStepKind.Hold, 2f, 2f),
                        Step("14-2", "Charge the warning circuit", MissionStepKind.Stay, 12f, 4f, 80f),
                        Step("14-3", "Mark the broken span", MissionStepKind.Hold, 4f, 2f, guard: "zombie.bridge_guard"),
                    },
                    ("ammo.556", 60), ("ammo.762", 15), ("med.medkit", 1), ("med.bandage", 3)),
                Mission("mission.18", "Cold Chain", "Birch triage",
                    new[]
                    {
                        Step("18-1", "Identify the patient code", MissionStepKind.Hold, 3f, 2f),
                        Step("18-2", "Seal a specimen", MissionStepKind.Hold, 4f, 2f),
                        Step("18-3", "Pack the cold case", MissionStepKind.Hold, 5f, 2f, 70f, guard: "zombie.isolation_orderly"),
                    },
                    ("med.medkit", 3), ("med.bandage", 6), ("ammo.45acp", 30)),
                Mission("mission.23", "Black Start", "Power exchange",
                    new[]
                    {
                        Step("23-1", "Collect the insulated tools", MissionStepKind.Hold, 2f, 2f),
                        Step("23-2", "Isolate the damaged feed", MissionStepKind.Hold, 4f, 2f, 60f),
                        Step("23-3", "Close the main breaker", MissionStepKind.Hold, 5f, 2f, 110f, guard: "zombie.flashover"),
                    },
                    ("ammo.556", 45), ("ammo.762", 20), ("ammo.45acp", 30), ("med.medkit", 1)),
                Mission("mission.25", "Salvage Rights", "West Harbour",
                    new[]
                    {
                        Step("25-1", "Collect the berth permit", MissionStepKind.Hold, 3f, 2f),
                        Step("25-2", "Power the reefer bank", MissionStepKind.Hold, 4f, 2f, 80f),
                        Step("25-3", "Winch the cargo clear", MissionStepKind.Stay, 12f, 4f, 100f),
                        Step("25-4", "Claim the sealed salvage", MissionStepKind.Hold, 4f, 2f, guard: "zombie.salvage_diver"),
                    },
                    ("ammo.556", 60), ("ammo.762", 20), ("ammo.12g", 20), ("med.medkit", 2), ("food.beans", 3)),
                Mission("mission.t01", "Last Dispatch", "Alder Crossing",
                    new[]
                    {
                        Step("T01-1", "Find the missing patrols", MissionStepKind.Hold, 3f, 2f),
                        Step("T01-2", "Match the incident reports", MissionStepKind.Hold, 3f, 2f),
                        Step("T01-3", "Collect the clinic tags", MissionStepKind.Hold, 2f, 2f),
                        Step("T01-4", "Broadcast the names", MissionStepKind.Stay, 12f, 4f, 120f, guard: "zombie.watch_commander"),
                    },
                    ("ammo.9mm", 60), ("ammo.556", 60), ("ammo.12g", 20), ("med.medkit", 2)),
                Mission("mission.07", "The Wrong Lane", "East evacuation",
                    new[]
                    {
                        Step("07-1", "Check the clearance list", MissionStepKind.Hold, 3f, 2f),
                        Step("07-2", "Switch the intake lane", MissionStepKind.Hold, 4f, 2f, 80f),
                        Step("07-3", "Call the convoy", MissionStepKind.Stay, 15f, 5f, 120f, guard: "zombie.cordon_marshal"),
                    },
                    ("ammo.556", 75), ("ammo.762", 25), ("med.medkit", 2), ("med.bandage", 4)),
                Mission("mission.24", "Shutter Time", "Pacific Mall",
                    new[]
                    {
                        Step("24-1", "Read the van log", MissionStepKind.Hold, 3f, 2f),
                        Step("24-2", "Find the staff code", MissionStepKind.Hold, 3f, 2f),
                        Step("24-3", "Reset the shutters", MissionStepKind.Hold, 5f, 2f, 90f),
                        Step("24-4", "Cancel the mall alarm", MissionStepKind.Hold, 6f, 2f, 130f, guard: "zombie.floor_manager"),
                    },
                    ("ammo.9mm", 60), ("ammo.45acp", 60), ("ammo.762", 20), ("med.medkit", 2), ("food.beans", 4), ("drink.water", 4)),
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

        private static MissionStep Step(string station, string text, MissionStepKind kind, float seconds, float radius, float noise = 0f, string guard = null) =>
            new MissionStep
            {
                StationId = station, Text = text, Kind = kind, Seconds = seconds, RadiusM = radius, NoiseM = noise,

                // One of its own (ADR 038). It is called when only the last step is left, so that it can be there first.
                Guard = guard == null ? new MissionGuard() : new MissionGuard { ZombieId = guard, Number = 1, When = MissionGuardWhen.AtLastStep },
            };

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
