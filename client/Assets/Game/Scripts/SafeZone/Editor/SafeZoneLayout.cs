using System;
using System.Collections.Generic;
using System.Linq;
using Game.Inventory;
using Game.Net;
using UnityEditor;
using UnityEngine;

namespace Game.SafeZone.Editor
{
    /// <summary>
    /// The safe zones of one map, with their chest and their quest giver (ADR 020). One file per map in
    /// <c>Content/SafeZones</c>, named after its map id. It goes into the map when the map is made, so after a change the map
    /// has to be made again, and server and web build published together.
    /// </summary>
    public sealed class SafeZoneLayout : ScriptableObject
    {
        public const string Folder = "Assets/Game/Content/SafeZones";

        [Serializable]
        public struct Spot
        {
            [Tooltip("Height included: the ground just below (or a little above) is used.")]
            public Vector3 Position;

            [Tooltip("Which way its front looks, degrees. 0 = north.")]
            public float Yaw;
        }

        [Serializable]
        public sealed class Zone
        {
            [Tooltip("Stable, e.g. safe.camp")]
            public string Id = string.Empty;

            [Tooltip("What players read")]
            public string Name = string.Empty;

            public Vector3 Centre;

            [Tooltip("Metres. A circle seen from above.")]
            public float Radius = 30f;

            public Spot Stash;
            public Spot QuestGiver;

            [Tooltip("What players read")]
            public string QuestGiverName = string.Empty;
        }

        public Zone[] Zones = Array.Empty<Zone>();

        /// <summary>The one of a map, or null.</summary>
        public static SafeZoneLayout Load(string mapId) => AssetDatabase.LoadAssetAtPath<SafeZoneLayout>($"{Folder}/{mapId}.asset");

        /// <summary>In words for the owner. Empty = fine.</summary>
        public List<string> Problems()
        {
            var problems = new List<string>();
            foreach (var zone in Zones)
            {
                var name = string.IsNullOrWhiteSpace(zone.Name) ? "A safe zone without a name" : $"\"{zone.Name}\"";
                if (string.IsNullOrWhiteSpace(zone.Id) || Zones.Count(z => z.Id == zone.Id) > 1)
                {
                    problems.Add($"{name}: the id is empty or used twice.");
                }

                if (string.IsNullOrWhiteSpace(zone.Name) || string.IsNullOrWhiteSpace(zone.QuestGiverName))
                {
                    problems.Add($"{name}: the zone or its quest giver has no name.");
                }

                if (!(zone.Radius >= 8f && zone.Radius <= 200f))
                {
                    problems.Add($"{name}: the radius must be between 8 and 200 metres.");
                    continue;
                }

                // Standing at them one must be well inside, or the stash closes at a step back.
                if (Flat(zone.Stash.Position, zone.Centre) > zone.Radius - 4f)
                {
                    problems.Add($"{name}: the stash is not at least 4 metres inside the zone.");
                }

                if (Flat(zone.QuestGiver.Position, zone.Centre) > zone.Radius - 4f)
                {
                    problems.Add($"{name}: the quest giver is not at least 4 metres inside the zone.");
                }

                if (Flat(zone.QuestGiver.Position, zone.Stash.Position) < 3f)
                {
                    problems.Add($"{name}: the stash and the quest giver are closer than 3 metres. F could mean either.");
                }
            }

            return problems;
        }

        /// <summary>What a made map has that is not what this says: the map must be made again. Empty = the same.</summary>
        public static List<string> Differences(SafeZoneLayout layout, MapInfo map)
        {
            var wanted = (layout != null ? layout.Zones : Array.Empty<Zone>()).Select(Describe).OrderBy(s => s, StringComparer.Ordinal).ToList();
            var there = map.Zones.Where(z => z.IsSafe).Select(Describe).OrderBy(s => s, StringComparer.Ordinal).ToList();
            var differences = wanted.Except(there).Select(z => $"The map does not have {z}.")
                .Concat(there.Except(wanted).Select(z => $"The map still has {z}.")).ToList();

            // The chest and the quest giver have a collider each, so server and web build must have them at the same place.
            var things = map.gameObject.scene.GetRootGameObjects().Where(r => r.GetComponent<StashChest>() != null || r.GetComponent<QuestGiver>() != null)
                .ToList();
            foreach (var zone in layout != null ? layout.Zones : Array.Empty<Zone>())
            {
                Compare(things, SafeZoneBuilder.StashName(zone), zone.Stash, null, differences);
                Compare(things, SafeZoneBuilder.QuestGiverName(zone), zone.QuestGiver, zone.QuestGiverName, differences);
            }

            differences.AddRange(things.Select(t => $"The map still has \"{t.name}\"."));
            return differences;
        }

        private static void Compare(List<GameObject> things, string name, Spot spot, string shown, List<string> differences)
        {
            var thing = things.Find(t => t.name == name);
            if (thing == null)
            {
                differences.Add($"The map does not have \"{name}\".");
                return;
            }

            things.Remove(thing);
            var giver = thing.GetComponent<QuestGiver>();
            if (Flat(thing.transform.position, spot.Position) > 0.02f || Mathf.Abs(Mathf.DeltaAngle(thing.transform.eulerAngles.y, spot.Yaw)) > 0.5f ||
                giver != null && giver.Name != shown)
            {
                differences.Add($"\"{name}\" stands elsewhere in the map, or has another name.");
            }
        }

        private static string Describe(Zone zone) => Describe(SafeZoneBuilder.ZoneOf(zone));

        private static string Describe(MapZone zone) =>
            FormattableString.Invariant($"the safe zone {zone.Id} at {zone.Centre.x:0.00}, {zone.Centre.z:0.00} with a radius of {zone.Radius:0.00} m");

        private static float Flat(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;
    }
}
