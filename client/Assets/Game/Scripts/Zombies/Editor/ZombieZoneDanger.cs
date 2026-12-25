using System;
using System.Collections.Generic;
using System.Linq;
using Game.DevTools.Editor;
using Game.Net;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Game.Zombies.Editor
{
    /// <summary>
    /// "Spread by danger" of the Zombie Spawn Editor (ADR 047): crowds where the map is dangerous, few in its quiet places, and a
    /// lone one now and then in the woods and fields between them. What it writes are the zones' own numbers, to be turned by hand
    /// afterwards.
    /// </summary>
    public static class ZombieZoneDanger
    {
        public const string WoodsId = "the-woods";
        public const string FieldsId = "open-country";

        /// <summary>No lone zombie lives nearer to a player start than this, metres: whoever comes into the world has time to look round.</summary>
        public const float QuietM = 90f;

        /// <summary>A quiet place (tier 1) of at least this size is country, not a house with a yard.</summary>
        private const float CountryHa = 1f;

        /// <summary>This many trees within <see cref="TreesM"/> are a wood.</summary>
        private const int WoodTrees = 5;
        private const float TreesM = 20f;
        private const float FromSafeZonesM = 40f;

        /// <summary>What a place of a tier (0 to 5) gets: zombies per hectare, the fewest however small it is, minutes until it is full again.</summary>
        private static readonly (float PerHectare, int Least, float Minutes)[] ByTier =
        {
            (0.5f, 1, 10f), (0.6f, 1, 10f), (3.5f, 2, 7f), (7.5f, 4, 5f), (15f, 6, 4f), (17f, 12, 4f),
        };

        // A player who runs across the island comes within 25 m of one every few minutes (tested on random routes).
        private const float WoodsPerHectare = 0.6f;
        private const float FieldsPerHectare = 0.2f;
        private const float CountryMinutes = 12f;
        private const float WoodsApartM = 50f;
        private const float FieldsApartM = 70f;

        /// <summary>
        /// Batch: <c>-executeMethod Game.Zombies.Editor.ZombieZoneDanger.SpreadAlderValeFromCommandLine</c>. Replaces the numbers of
        /// all zones and paints the country anew.
        /// </summary>
        public static void SpreadAlderValeFromCommandLine() => EditorTaskRunner.Run("Spread the zombies by danger", () =>
        {
            var mapId = LocalMapGenerator.AlderVale;
            var map = ZombieZoneMap.Open(EditorSceneManager.OpenScene(LocalMapGenerator.ScenePath(mapId), OpenSceneMode.Single));
            var layout = ZombieZoneEdits.Load(mapId); // after the scene: a new one unloads assets
            var bad = ZombieZoneEdits.CheckPlaces(layout, map);
            Spread(layout, map, ZombieZoneEdits.UsualTotal);
            EditorUtility.SetDirty(layout);
            AssetDatabase.SaveAssetIfDirty(layout);
            var cells = ZombieZoneEdits.CellsPerZone(layout);
            var places = ZombieZoneEdits.PlacesPerZone(layout);
            Debug.Log($"[Zombies] {layout.Places.Length} places for map {layout.MapFingerprint}, not good before: {string.Join(", ", bad.Select(b => $"{b.Value} {b.Key}"))}\n" +
                      string.Join("\n", layout.Zones.Select((z, i) => $"{z.Id}: {z.Alive} on {Hectares(layout, cells[i]):0.0} ha, {places[i]} places, lurks {z.Lurks}")));
        });

        /// <summary>
        /// The numbers of every zone from the danger the map gives it, and two zones of lone zombies over all country that has none.
        /// Zones the map does not know keep their numbers. What was painted by hand of those two is gone, and so is quiet country
        /// near a player start.
        /// </summary>
        public static void Spread(ZombieZoneLayout layout, ZombieZoneMap map, int total)
        {
            using var paths = map.LoadPaths();
            var woods = Country(layout, WoodsId, "The woods", new Color32(70, 130, 70, 255));
            var fields = Country(layout, FieldsId, "Open country", new Color32(170, 180, 90, 255));
            for (var cell = 0; cell < layout.Cells.Length; cell++) // anew: the map may have changed
            {
                var zone = layout.ZoneAtCell(cell);
                if (zone == woods || zone == fields) layout.Cells[cell] = 0;
            }

            var tiers = layout.Zones.Select(z => map.Info.Zones.Where(m => !m.IsSafe && m.Id == z.Id).Select(m => (int?)m.Tier).FirstOrDefault()).ToArray();
            var cells = ZombieZoneEdits.CellsPerZone(layout);
            var lone = new HashSet<int> { woods, fields };
            for (var i = 0; i < layout.Zones.Length; i++)
            {
                if (tiers[i] is { } tier && tier <= 1 && Hectares(layout, cells[i]) >= CountryHa) lone.Add(i);
            }

            var trees = new Dictionary<int, (int Woods, int All)>();
            for (var cell = 0; cell < layout.Cells.Length; cell++)
            {
                var zone = layout.ZoneAtCell(cell);
                var centre = layout.CentreOf(cell);
                if (zone >= 0 && !lone.Contains(zone)) continue;
                if (map.FromStarts(centre) < QuietM)
                {
                    layout.Cells[cell] = 0;
                    continue;
                }

                if (zone < 0 && (NearSafeZone(map.Info, centre) || !map.IsWalkable(layout, cell))) continue;
                var isWood = map.Trunks(centre, TreesM).Take(WoodTrees).Count() == WoodTrees;
                if (zone < 0) layout.Cells[cell] = (byte)((isWood ? woods : fields) + 1);
                else
                {
                    trees.TryGetValue(zone, out var count);
                    trees[zone] = (count.Woods + (isWood ? 1 : 0), count.All + 1);
                }
            }

            foreach (var zone in lone)
            {
                var isWood = zone == woods || zone != fields && trees.TryGetValue(zone, out var count) && count.Woods * 2 > count.All;
                layout.Zones[zone].Lurks = isWood;
                layout.Zones[zone].ApartM = isWood ? WoodsApartM : FieldsApartM;
            }

            layout.Places = layout.Places.Where(p => layout.ZoneAt(p) >= 0 && !lone.Contains(layout.ZoneAt(p))).ToArray();
            ZombieZoneEdits.FindPlaces(layout, map, Enumerable.Range(0, layout.Cells.Length).Where(c => lone.Contains(layout.ZoneAtCell(c))).ToList());
            SetNumbers(layout, tiers, woods, fields, total);
        }

        private static void SetNumbers(ZombieZoneLayout layout, int?[] tiers, int woods, int fields, int total)
        {
            var cells = ZombieZoneEdits.CellsPerZone(layout);
            var places = ZombieZoneEdits.PlacesPerZone(layout);
            var wanted = new int[cells.Length]; // in tenths beyond the first one, which every zone with a place has
            var minutes = new float[cells.Length];
            for (var i = 0; i < cells.Length; i++)
            {
                var (perHectare, least, back) = i == woods ? (WoodsPerHectare, 1, CountryMinutes)
                    : i == fields ? (FieldsPerHectare, 1, CountryMinutes)
                    : tiers[i] is { } tier ? ByTier[Mathf.Clamp(tier, 0, ByTier.Length - 1)]
                    : (0f, layout.Zones[i].Alive, 0f); // somebody's own zone
                minutes[i] = back;
                if (places[i] > 0) wanted[i] = Mathf.Max(0, Mathf.RoundToInt(10f * (Mathf.Max(least, perHectare * Hectares(layout, cells[i])) - 1f)));
            }

            var with = places.Count(p => p > 0);
            var share = total > with ? ZombieZones.Share(wanted, total - with) : null;
            for (var i = 0; i < cells.Length; i++)
            {
                if (i != woods && i != fields && tiers[i] == null) continue;
                var zone = layout.Zones[i];
                zone.Alive = places[i] > 0 ? 1 + (share != null ? share[i] : 0) : 0;
                zone.RefillPerMinute = ZombieZoneEdits.RefillFor(zone.Alive, minutes[i]);
            }
        }

        private static float Hectares(ZombieZoneLayout layout, int cells) => cells * layout.CellM * layout.CellM / 10000f;

        private static bool NearSafeZone(MapInfo map, Vector3 place) => map.Zones.Any(z => z.IsSafe &&
            new Vector2(z.Centre.x - place.x, z.Centre.z - place.z).magnitude < z.Radius + FromSafeZonesM);

        /// <summary>The index of the zone with that id, made when there is none.</summary>
        private static int Country(ZombieZoneLayout layout, string id, string name, Color32 colour)
        {
            var index = Array.FindIndex(layout.Zones, z => z.Id == id);
            if (index >= 0)
            {
                return index;
            }

            var zone = ZombieZoneEdits.AddZone(layout, name);
            (zone.Id, zone.Colour) = (id, colour);
            return layout.Zones.Length - 1;
        }
    }
}
