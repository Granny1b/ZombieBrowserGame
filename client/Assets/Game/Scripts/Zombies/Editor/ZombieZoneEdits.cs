using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.DevTools.Editor;
using Game.Net;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Game.Zombies.Editor
{
    /// <summary>What the Zombie Spawn Editor does to a <see cref="ZombieZoneLayout"/>. No window, no Undo (ADR 032).</summary>
    public static class ZombieZoneEdits
    {
        /// <summary>What a new layout adds up to. A server with another total keeps the shares.</summary>
        public const int UsualTotal = 340;

        /// <summary>A zone somebody cleared is full again after this many minutes.</summary>
        public const float UsualMinutes = 5f;

        /// <summary>How far around a place the heat map counts, metres: about as far as one zombie sees.</summary>
        public const float HeatRadiusM = 40f;

        private const float MaxCells = 400f; // along one side

        public static string PathOf(string mapId) => $"{ZombieZoneLayout.Folder}/{mapId}.asset";

        /// <summary>The layout of a map, or null.</summary>
        public static ZombieZoneLayout Load(string mapId) => AssetDatabase.LoadAssetAtPath<ZombieZoneLayout>(PathOf(mapId));

        public static ZombieZoneLayout LoadOrCreate(string mapId)
        {
            var layout = Load(mapId);
            if (layout != null)
            {
                return layout;
            }

            if (!AssetDatabase.IsValidFolder(ZombieZoneLayout.Folder))
            {
                AssetDatabase.CreateFolder(Path.GetDirectoryName(ZombieZoneLayout.Folder).Replace('\\', '/'), Path.GetFileName(ZombieZoneLayout.Folder));
            }

            layout = ScriptableObject.CreateInstance<ZombieZoneLayout>();
            layout.MapId = mapId;
            AssetDatabase.CreateAsset(layout, PathOf(mapId));
            return layout;
        }

        public static ZombieDefinition[] Kinds() =>
            ZombieCatalog.Active != null ? ZombieCatalog.Active.Definitions.Where(d => d != null).ToArray() : Array.Empty<ZombieDefinition>();

        /// <summary>What would stop a server build, in words.</summary>
        public static List<string> Problems(ZombieZoneLayout layout)
        {
            var kinds = new HashSet<string>(Kinds().Select(k => k.Id), StringComparer.Ordinal);
            return layout.Problems(kinds.Contains);
        }

        /// <summary>
        /// Batch: <c>-executeMethod Game.Zombies.Editor.ZombieZoneEdits.StartAlderValeFromCommandLine</c>. Never over one that is there.
        /// </summary>
        public static void StartAlderValeFromCommandLine() => EditorTaskRunner.Run("Start the zombie zones", () =>
        {
            var mapId = LocalMapGenerator.AlderVale;
            if (Load(mapId) != null) throw new InvalidOperationException($"{PathOf(mapId)} is there already.");
            var scene = EditorSceneManager.OpenScene(LocalMapGenerator.ScenePath(mapId), OpenSceneMode.Single);
            var map = ZombieZoneMap.Open(scene);
            var layout = LoadOrCreate(mapId);
            StartFromMap(layout, map, UsualTotal);
            EditorUtility.SetDirty(layout);
            AssetDatabase.SaveAssetIfDirty(layout);
            Debug.Log($"[Zombies] {PathOf(mapId)}: {layout.Zones.Length} zones, {layout.Places.Length} places, for map {layout.MapFingerprint}");
        });

        // ------------------------------------------------------------------ the grid

        public static void FitGrid(ZombieZoneLayout layout, Bounds walkable)
        {
            var cell = layout.CellM = ZombieZoneLayout.DefaultCellM;
            while (Mathf.Max(walkable.size.x, walkable.size.z) / cell > MaxCells) cell = layout.CellM *= 2f;
            layout.Origin = new Vector2(Mathf.Floor(walkable.min.x / cell) * cell, Mathf.Floor(walkable.min.z / cell) * cell);
            layout.Width = Mathf.FloorToInt((walkable.max.x - layout.Origin.x) / cell) + 1;
            layout.Height = Mathf.FloorToInt((walkable.max.z - layout.Origin.y) / cell) + 1;
            layout.Cells = new byte[layout.Width * layout.Height];
            layout.Places = Array.Empty<Vector3>();
        }

        /// <summary>The cells whose middle is within a brush; the one under its middle always.</summary>
        public static IEnumerable<int> CellsWithin(ZombieZoneLayout layout, Vector3 middle, float radius)
        {
            var under = layout.CellAt(middle.x, middle.z);
            if (under >= 0) yield return under;
            var reach = Mathf.CeilToInt(radius / layout.CellM);
            var column = Mathf.FloorToInt((middle.x - layout.Origin.x) / layout.CellM);
            var row = Mathf.FloorToInt((middle.z - layout.Origin.y) / layout.CellM);
            for (var z = Mathf.Max(0, row - reach); z <= Mathf.Min(layout.Height - 1, row + reach); z++)
            {
                for (var x = Mathf.Max(0, column - reach); x <= Mathf.Min(layout.Width - 1, column + reach); x++)
                {
                    var cell = z * layout.Width + x;
                    var way = layout.CentreOf(cell) - middle;
                    if (cell != under && way.x * way.x + way.z * way.z <= radius * radius) yield return cell;
                }
            }
        }

        /// <param name="zone">The index of a zone, -1 = rub out.</param>
        /// <param name="changed">Gets the cells that are another zone's now.</param>
        public static void Paint(ZombieZoneLayout layout, IEnumerable<int> cells, int zone, ISet<int> changed)
        {
            foreach (var cell in cells)
            {
                if (layout.Cells[cell] == zone + 1) continue;
                layout.Cells[cell] = (byte)(zone + 1);
                changed.Add(cell);
            }
        }

        /// <summary>
        /// After painting: takes the places out of the cells that were rubbed out and finds one for each new cell. Where lone zombies
        /// live it leaves only some, far apart: else a corner that was a crowded zone before would get most of them.
        /// </summary>
        public static void FindPlaces(ZombieZoneLayout layout, ZombieZoneMap map, ICollection<int> cells)
        {
            using var paths = map.LoadPaths();
            var changed = new HashSet<int>(cells);
            var has = new HashSet<int>();
            bool HasOneNear(int cell) => layout.Zones[layout.ZoneAtCell(cell)].ApartM is var apart && apart > 0f &&
                CellsWithin(layout, layout.CentreOf(cell), apart * PlacesApart).Any(c => has.Contains(c) && layout.Cells[c] == layout.Cells[cell]);
            var places = new List<Vector3>();
            foreach (var place in Sorted(layout, layout.Places.Where(p => layout.ZoneAt(p) >= 0)))
            {
                var cell = layout.CellAt(place.x, place.z);
                if (!HasOneNear(cell)) Add(cell, place);
            }

            var empty = changed.Where(c => layout.ZoneAtCell(c) >= 0 && !has.Contains(c)).OrderBy(c => c).ToList();
            foreach (var cell in empty.Where(c => layout.Zones[layout.ZoneAtCell(c)].Lurks)) // the trees first, then what they leave open
            {
                if (!HasOneNear(cell) && map.TryFindBesideTree(layout, cell, out var place)) Add(cell, place);
            }

            foreach (var cell in empty)
            {
                if (!has.Contains(cell) && !HasOneNear(cell) && map.TryFind(layout, cell, out var place)) Add(cell, place);
            }

            void Add(int cell, Vector3 place)
            {
                places.Add(place);
                has.Add(cell);
            }

            layout.Places = Sorted(layout, places);
            if (string.IsNullOrEmpty(layout.MapFingerprint)) layout.MapFingerprint = map.Fingerprint();
        }

        /// <summary>The places of lone zombies are this share of their distance apart: several to choose from for each one.</summary>
        private const float PlacesApart = 0.4f;

        /// <summary>
        /// Checks every place again, looks for others where one is not good any more or was never found, and remembers the map as it
        /// is now.
        /// </summary>
        /// <returns>How many were not good, by reason.</returns>
        public static Dictionary<string, int> CheckPlaces(ZombieZoneLayout layout, ZombieZoneMap map)
        {
            using var paths = map.LoadPaths();
            var bad = new Dictionary<string, int>();
            var good = new List<Vector3>();
            foreach (var place in layout.Places)
            {
                if (layout.ZoneAt(place) < 0) continue;
                var why = map.WhyNot(place);
                if (why == null)
                {
                    good.Add(place);
                    continue;
                }

                bad.TryGetValue(why, out var count);
                bad[why] = count + 1;
            }

            layout.Places = good.ToArray();
            FindPlaces(layout, map, Enumerable.Range(0, layout.Cells.Length).Where(c => layout.Cells[c] > 0).ToList());
            layout.MapFingerprint = map.Fingerprint();
            return bad;
        }

        private static Vector3[] Sorted(ZombieZoneLayout layout, IEnumerable<Vector3> places) =>
            places.OrderBy(p => layout.CellAt(p.x, p.z)).ThenBy(p => p.x).ThenBy(p => p.z).ThenBy(p => p.y).ToArray();

        // ------------------------------------------------------------------ zones

        public static ZombieZoneLayout.Zone AddZone(ZombieZoneLayout layout, string name)
        {
            var zone = new ZombieZoneLayout.Zone
            {
                Name = name, Id = FreeId(layout, name), Colour = ColourOf(layout.Zones.Length), Alive = 5, RefillPerMinute = 5f / UsualMinutes,
                Kinds = KindsOf(1),
            };
            layout.Zones = layout.Zones.Append(zone).ToArray();
            return zone;
        }

        /// <summary>Its cells are nobody's afterwards; the other zones keep theirs.</summary>
        public static void RemoveZone(ZombieZoneLayout layout, int index)
        {
            for (var i = 0; i < layout.Cells.Length; i++)
            {
                if (layout.Cells[i] == index + 1) layout.Cells[i] = 0;
                else if (layout.Cells[i] > index + 1) layout.Cells[i]--;
            }

            layout.Zones = layout.Zones.Where((_, i) => i != index).ToArray();
            layout.Places = layout.Places.Where(p => layout.ZoneAt(p) >= 0).ToArray();
        }

        public static string FreeId(ZombieZoneLayout layout, string name)
        {
            var id = new string(name.ToLowerInvariant().Select(c => c >= 'a' && c <= 'z' || c >= '0' && c <= '9' ? c : '-').ToArray());
            while (id.Contains("--")) id = id.Replace("--", "-");
            id = id.Trim('-');
            if (id.Length == 0) id = "zone";
            var free = id;
            for (var n = 2; layout.Zones.Any(z => z.Id == free); n++) free = $"{id}-{n}";
            return free;
        }

        /// <summary>The kinds that appear by themselves in a place of that tier, with their usual weights.</summary>
        public static ZombieZoneLayout.Kind[] KindsOf(int tier) => Kinds()
            .Where(k => k.SpawnWeight > 0 && tier >= k.SpawnMinTier && tier <= k.SpawnMaxTier)
            .Select(k => new ZombieZoneLayout.Kind { ZombieId = k.Id, Weight = k.SpawnWeight }).ToArray();

        /// <summary>Colours that neighbours in the list do not share.</summary>
        public static Color32 ColourOf(int index) =>
            Color.HSVToRGB(index * 0.618034f % 1f, 0.75f - 0.2f * (index / 8 % 2), 1f - 0.18f * (index / 4 % 2));

        /// <summary>
        /// Fills an empty layout from the zones the map has itself: the same circles, the kinds of their tier, and the usual total
        /// spread by tier and size, at least one each. Where circles overlap a cell goes to the zone that has a place of the map
        /// there, else to the one whose middle is nearest for its size.
        /// </summary>
        /// <param name="progress">0 to 1.</param>
        public static void StartFromMap(ZombieZoneLayout layout, ZombieZoneMap map, int total, Action<float> progress = null)
        {
            using var paths = map.LoadPaths();
            FitGrid(layout, map.Walkable);
            layout.MapId = map.Info.MapId;
            layout.Zones = Array.Empty<ZombieZoneLayout.Zone>();
            var zones = map.Info.Zones.Where(z => !z.IsSafe && z.PointCount > 0).Take(ZombieZoneLayout.MaxZones).ToArray();
            foreach (var zone in zones) AddZone(layout, zone.Name).Kinds = KindsOf(zone.Tier);

            var points = new int[layout.Cells.Length][];
            for (var z = 0; z < zones.Length; z++)
            {
                for (var p = zones[z].FirstPoint; p < zones[z].FirstPoint + zones[z].PointCount; p++)
                {
                    var at = map.Info.GroundPoints[p];
                    var cell = layout.CellAt(at.x, at.z);
                    if (cell >= 0) (points[cell] ??= new int[zones.Length])[z]++;
                }
            }

            var places = new List<Vector3>();
            for (var cell = 0; cell < layout.Cells.Length; cell++)
            {
                if (cell % 500 == 0) progress?.Invoke(cell / (float)layout.Cells.Length);
                var centre = layout.CentreOf(cell);
                var best = -1;
                var nearest = 1f;
                for (var z = 0; z < zones.Length; z++)
                {
                    var away = new Vector2(centre.x - zones[z].Centre.x, centre.z - zones[z].Centre.z).magnitude / zones[z].Radius;
                    if (away > nearest) continue;
                    (best, nearest) = (z, away);
                }

                if (points[cell] != null) best = Array.IndexOf(points[cell], points[cell].Max());
                if (best < 0) continue;
                if (map.TryFind(layout, cell, out var place)) places.Add(place);
                else if (!map.IsWalkable(layout, cell) || map.Info.IsSafeAt(centre)) continue;
                layout.Cells[cell] = (byte)(best + 1);
            }

            layout.Places = Sorted(layout, places);
            var sizes = PlacesPerZone(layout);
            var weights = sizes.Select((size, z) => size * Mathf.Max(1, zones[z].Tier)).ToArray();
            var least = total >= zones.Length ? 1 : 0;
            var share = ZombieZones.Share(weights, total - least * weights.Count(w => w > 0));
            for (var z = 0; z < zones.Length; z++)
            {
                var alive = weights[z] > 0 ? least + (share != null ? share[z] : 0) : 0;
                layout.Zones[z].Alive = alive;
                layout.Zones[z].RefillPerMinute = RefillFor(alive, UsualMinutes);
            }

            layout.MapFingerprint = map.Fingerprint();
        }

        /// <summary>The rate at which a cleared zone is full again after so many minutes.</summary>
        public static float RefillFor(int alive, float minutes) => Mathf.Round(alive / minutes * 100f) / 100f;

        public static int[] PlacesPerZone(ZombieZoneLayout layout)
        {
            var counts = new int[layout.Zones.Length];
            foreach (var place in layout.Places)
            {
                var zone = layout.ZoneAt(place);
                if (zone >= 0) counts[zone]++;
            }

            return counts;
        }

        public static int[] CellsPerZone(ZombieZoneLayout layout)
        {
            var counts = new int[layout.Zones.Length];
            foreach (var cell in layout.Cells)
            {
                if (cell > 0 && cell <= counts.Length) counts[cell - 1]++;
            }

            return counts;
        }

        /// <summary>How many zombies live in each zone when the server keeps <paramref name="total"/>, as the server works it out.</summary>
        public static int[] Expected(ZombieZoneLayout layout, int total)
        {
            var places = PlacesPerZone(layout);
            return ZombieZones.Share(layout.Zones.Select((z, i) => places[i] > 0 ? Mathf.Max(0, z.Alive) : 0).ToArray(), total) ?? new int[places.Length];
        }

        /// <summary>For each cell the zombies one can expect within <see cref="HeatRadiusM"/> of its middle.</summary>
        public static float[] Heat(ZombieZoneLayout layout, int total)
        {
            var expected = Expected(layout, total);
            var places = PlacesPerZone(layout);
            var here = new float[layout.Cells.Length];
            foreach (var place in layout.Places)
            {
                var zone = layout.ZoneAt(place);
                if (zone >= 0) here[layout.CellAt(place.x, place.z)] += expected[zone] / (float)places[zone];
            }

            var reach = Mathf.CeilToInt(HeatRadiusM / layout.CellM);
            var around = new List<(int X, int Z)>();
            for (var z = -reach; z <= reach; z++)
            {
                for (var x = -reach; x <= reach; x++)
                {
                    if ((x * x + z * z) * layout.CellM * layout.CellM <= HeatRadiusM * HeatRadiusM) around.Add((x, z));
                }
            }

            var heat = new float[here.Length];
            for (var cell = 0; cell < here.Length; cell++)
            {
                if (here[cell] <= 0f) continue;
                int column = cell % layout.Width, row = cell / layout.Width;
                foreach (var (x, z) in around)
                {
                    if (column + x >= 0 && column + x < layout.Width && row + z >= 0 && row + z < layout.Height)
                    {
                        heat[(row + z) * layout.Width + column + x] += here[cell];
                    }
                }
            }

            return heat;
        }
    }
}
