using System;
using System.Collections.Generic;
using System.Linq;
using Game.Net;
using Game.Zombies.Server;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Game.Zombies.Editor
{
    /// <summary>
    /// The open map as the Zombie Spawn Editor needs it: its ground, its paths and the check of a place (ADR 032). What asks
    /// about a place needs the map's paths: <see cref="LoadPaths"/>.
    /// </summary>
    public sealed class ZombieZoneMap
    {
        /// <summary>No zombie lives nearer to a player start, as the map generator has it.</summary>
        public const float FromPlayerStarts = 45f;

        /// <summary>Feet are at least this far above the height at which players drown.</summary>
        private const float AboveDrowning = 2f;

        /// <summary>A zombie has this long to get 5 m away.</summary>
        private const uint WalkTicks = 20 * NetworkTimings.ServerTickRate;

        /// <summary>The object in a map that holds the player starts.</summary>
        private const string StartsName = "SpawnPoints";

        private readonly NavMeshPath _path = new NavMeshPath();
        private readonly Vector3[] _starts;
        private readonly RaycastHit[] _hits = new RaycastHit[64];
        private readonly float _top;
        private readonly float _bottom;
        private IZombiePaths _paths; // while they are loaded
        private int _loads;
        private readonly ZombieServer _walker = new ZombieServer(new PhysicsZombieLevel());
        private readonly ZombieDefinition[] _kinds = new ZombieDefinition[1];
        private readonly List<ZombiePrey> _nobody = new List<ZombiePrey>();
        private string _fingerprint;

        private ZombieZoneMap(MapInfo info)
        {
            Info = info;
            using var loaded = LoadPaths();
            HasPaths = _paths != null;
            var root = info.gameObject.scene.GetRootGameObjects().FirstOrDefault(r => r.name == StartsName);
            _starts = root != null ? root.transform.Cast<Transform>().Select(t => t.position).ToArray() : Array.Empty<Vector3>();
            var corners = NavMesh.CalculateTriangulation().vertices;
            var bounds = new Bounds(corners.Length > 0 ? corners[0] : Vector3.zero, Vector3.zero);
            foreach (var corner in corners) bounds.Encapsulate(corner);
            Walkable = bounds;
            (_top, _bottom) = (bounds.max.y + 60f, bounds.min.y - 20f);
        }

        public MapInfo Info { get; }

        /// <summary>False when nothing says where zombies can walk: then no place can be checked.</summary>
        public bool HasPaths { get; }

        /// <summary>Around everything zombies can walk on.</summary>
        public Bounds Walkable { get; }

        /// <summary>Null when the scene is no map with rules.</summary>
        public static ZombieZoneMap Open(Scene scene)
        {
            var info = scene.IsValid() && scene.isLoaded
                ? scene.GetRootGameObjects().Select(r => r.GetComponent<MapInfo>()).FirstOrDefault(m => m != null)
                : null;
            if (info == null || string.IsNullOrEmpty(info.MapId))
            {
                return null;
            }

            Physics.SyncTransforms();
            return new ZombieZoneMap(info);
        }

        /// <summary>
        /// The paths until it is disposed. Not for longer than needed: Unity draws loaded paths over the whole Scene view.
        /// </summary>
        public IDisposable LoadPaths()
        {
            if (_loads++ == 0) _paths = NavMeshZombiePaths.ForLevel(Info);
            return new Loaded(this);
        }

        private sealed class Loaded : IDisposable
        {
            private ZombieZoneMap _map;

            public Loaded(ZombieZoneMap map) => _map = map;

            public void Dispose()
            {
                if (_map != null && --_map._loads == 0)
                {
                    NavMeshZombiePaths.Unload();
                    _map._paths = null;
                }

                _map = null;
            }
        }

        /// <summary>
        /// Another text when the ground, something solid, a zone of the map or a player start is not where it was. The same for a
        /// map that was made again and did not change.
        /// </summary>
        public string Fingerprint()
        {
            if (_fingerprint != null)
            {
                return _fingerprint;
            }

            // Added up, so the order of the objects does not matter.
            var sum = 0u;
            var count = 0;
            foreach (var collider in Object.FindObjectsByType<Collider>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (!collider.enabled || collider.isTrigger || (GameLayers.LevelMask & (1 << collider.gameObject.layer)) == 0) continue;
                var bounds = collider.bounds;
                sum += Add(Add(StableHash.Begin(), bounds.center), bounds.size);
                count++;
                if (collider is TerrainCollider terrain && terrain.terrainData != null)
                {
                    var size = terrain.terrainData.heightmapResolution;
                    var hash = StableHash.Begin();
                    var heights = terrain.terrainData.GetHeights(0, 0, size, size);
                    for (var z = 0; z < size; z += 2)
                    {
                        for (var x = 0; x < size; x += 2) hash = StableHash.Add(hash, (int)(heights[z, x] * 65535f));
                    }

                    sum += hash;
                }
            }

            foreach (var start in _starts) sum += Add(StableHash.Begin(), start);
            return _fingerprint = $"{StableHash.Format(StableHash.Add(Info.ComputeHash(), unchecked((int)sum)))} {count}";
        }

        private static uint Add(uint hash, Vector3 v)
        {
            for (var i = 0; i < 3; i++) hash = StableHash.Add(hash, Mathf.RoundToInt(v[i] * 20f)); // 5 cm
            return hash;
        }

        /// <summary>The lowest level surface at a place (under roofs and bridges), as the picture on the ground needs it.</summary>
        public bool Ground(float x, float z, out float height)
        {
            var count = Physics.RaycastNonAlloc(new Vector3(x, _top, z), Vector3.down, _hits, _top - _bottom, GameLayers.LevelMask,
                QueryTriggerInteraction.Ignore);
            height = float.PositiveInfinity;
            for (var i = 0; i < count; i++) height = Mathf.Min(height, _hits[i].point.y);
            return count > 0;
        }

        /// <summary>
        /// Everything a place needs, null = fine: ground, room, not under water, on the paths and with a way to where players start,
        /// not in a safe zone and not near a player start.
        /// </summary>
        public string WhyNot(Vector3 feet)
        {
            if (Info.IsSafeAt(feet)) return "in a safe zone";
            if (feet.y < Info.DrownHeight + AboveDrowning) return "under water";
            if (_starts.Any(s => (s - feet).sqrMagnitude < FromPlayerStarts * FromPlayerStarts)) return "near a player start";
            if (!ZombiePlaceCheck.HasRoom(feet)) return "no room to stand";
            if (HasPaths && !ZombiePlaceCheck.OnPaths(feet)) return "nobody can walk there";
            if (HasPaths && !Reaches(feet)) return "no way to the players";
            return HasPaths && !WalksAway(feet) ? "a zombie gets stuck there" : null;
        }

        /// <summary>Whether one can walk from a player start to the place: so never a roof or a closed yard.</summary>
        private bool Reaches(Vector3 feet)
        {
            if (_starts.Length == 0)
            {
                return true;
            }

            foreach (var start in _starts.OrderBy(s => (s - feet).sqrMagnitude).Take(3))
            {
                if (NavMesh.SamplePosition(start, out var from, 3f, NavMesh.AllAreas) && NavMesh.SamplePosition(feet, out var to, 1f, NavMesh.AllAreas) &&
                    NavMesh.CalculatePath(from.position, to.position, NavMesh.AllAreas, _path) && _path.status == NavMeshPathStatus.PathComplete)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Puts a zombie there and calls it along the way that <see cref="Reaches"/> found. The paths are made for a round body and
        /// know nothing of steps and edges the real one cannot take: of 5279 places six looked good and were not.
        /// </summary>
        private bool WalksAway(Vector3 feet)
        {
            var kind = ZombieCatalog.Active != null ? ZombieCatalog.Active.Get(0) : null;
            if (kind == null || _starts.Length == 0)
            {
                return true;
            }

            var corners = _path.corners; // to a player start, from there
            var goal = corners[0];
            for (var i = corners.Length - 2; i >= 0; i--) // backwards from the place, to about 8 m along the way
            {
                goal = corners[i];
                var way = goal - feet;
                if (way.magnitude < 8f) continue;
                goal = corners[i + 1] + Vector3.ClampMagnitude(goal - corners[i + 1], 8f);
                break;
            }

            _kinds[0] = kind;
            _walker.Begin(_kinds, 1, 5u);
            _walker.Paths = _paths;
            if (!_walker.TrySpawn(0, feet, 0f, 1u, out _))
            {
                return false;
            }

            for (var tick = 2u; tick < WalkTicks; tick++)
            {
                if (tick % 90 == 2) _walker.MakeNoise(1, goal, 60f);
                _walker.Step(tick, _nobody, null, null);
                var at = _walker.Zombies[0].To.Position;
                if ((at - feet).sqrMagnitude > 25f || (at - goal).sqrMagnitude < 1f) return true;
            }

            return false;
        }

        /// <summary>A place in a cell, the same one every time. Upper floors count where one can walk up to them.</summary>
        public bool TryFind(ZombieZoneLayout layout, int cell, out Vector3 place)
        {
            place = default;
            var centre = layout.CentreOf(cell);
            if (!HasPaths || !Ground(centre.x, centre.z, out _))
            {
                return false;
            }

            var random = new System.Random(cell * 7919 + 17);
            for (var i = 0; i < 8; i++)
            {
                var half = layout.CellM * 0.5f;
                var x = centre.x + ((float)random.NextDouble() * 2f - 1f) * half;
                var z = centre.z + ((float)random.NextDouble() * 2f - 1f) * half;
                if (!Ground(x, z, out var height)) continue;
                var above = i % 2 == 0 ? 0.5f : (float)random.NextDouble() * 9f;
                if (!NavMesh.SamplePosition(new Vector3(x, height + above, z), out var hit, 4f, NavMesh.AllAreas) ||
                    layout.CellAt(hit.position.x, hit.position.z) != cell ||
                    !Physics.Raycast(hit.position + Vector3.up, Vector3.down, out var ground, 3f, GameLayers.LevelMask, QueryTriggerInteraction.Ignore))
                {
                    continue;
                }

                // Whole centimetres, so that saving twice changes nothing in git.
                var feet = new Vector3(Round(ground.point.x), Round(ground.point.y), Round(ground.point.z));
                if (layout.CellAt(feet.x, feet.z) == cell && WhyNot(feet) == null)
                {
                    place = feet;
                    return true;
                }
            }

            return false;
        }

        /// <summary>Whether anybody can walk in the cell at all.</summary>
        public bool IsWalkable(ZombieZoneLayout layout, int cell)
        {
            var centre = layout.CentreOf(cell);
            return Ground(centre.x, centre.z, out var height) && height > Info.DrownHeight + AboveDrowning &&
                   NavMesh.SamplePosition(new Vector3(centre.x, height, centre.z), out _, layout.CellM * 0.6f, NavMesh.AllAreas);
        }

        private static float Round(float metres) => Mathf.Round(metres * 100f) / 100f + 0f;
    }
}
