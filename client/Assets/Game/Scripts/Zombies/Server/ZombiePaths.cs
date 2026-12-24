using System;
using System.Collections.Generic;
using System.Diagnostics;
using Game.Net;
using UnityEngine;
using UnityEngine.AI;
using Debug = UnityEngine.Debug;

namespace Game.Zombies.Server
{
    /// <summary>Where zombies can walk. Places are feet positions; a body is one size everywhere.</summary>
    public interface IZombiePaths
    {
        /// <summary>Whether a body can walk in a straight line from one place to the other.</summary>
        bool Straight(Vector3 from, Vector3 to);

        /// <summary>
        /// The corners of the way, without the start, ending as near to <paramref name="to"/> as one can walk. 0 = no way known.
        /// </summary>
        int Find(Vector3 from, Vector3 to, Vector3[] corners);
    }

    /// <summary>
    /// <see cref="IZombiePaths"/> on Unity's navigation mesh. A generated map brings its mesh (<see cref="MapInfo.ZombiePaths"/>,
    /// baked by the map generator with <see cref="Agent"/>); any other level, like the grey box, gets one built from its
    /// colliders when the server starts. Both leave out the safe zones (<see cref="AddSafeZones"/>).
    /// </summary>
    public sealed class NavMeshZombiePaths : IZombiePaths
    {
        /// <summary>More colliders than this belong to a real map, which must bring its own mesh.</summary>
        private const int MaxRuntimeColliders = 3000;

        private const float SameFloor = 0.8f;

        private static NavMeshDataInstance _instance;
        private static NavMeshData _built; // made here, so it is ours to destroy; a map's is an asset
        private readonly NavMeshPath _path = new NavMeshPath();

        /// <summary>The body the mesh is made for: a little wider than a zombie, so a path keeps it off the walls.</summary>
        public static NavMeshBuildSettings Agent
        {
            get
            {
                var agent = NavMesh.GetSettingsByIndex(0);
                agent.agentRadius = 0.4f;
                agent.agentHeight = 1.75f;
                agent.agentClimb = 0.34f; // ZombieSettings.StepHeightCm
                agent.agentSlope = 48f;
                agent.overrideVoxelSize = true;
                agent.voxelSize = 0.1f;
                agent.minRegionArea = 1f;
                return agent;
            }
        }

        /// <summary>The paths of the loaded level, or null when it has none (zombies then walk straight and slide along walls).</summary>
        public static IZombiePaths ForLevel(MapInfo map)
        {
            Unload(); // a server that starts again in the same process
            // Only a generated map has places for zombies. The grey box has rules of a map and nothing baked.
            if (map != null && (map.ZombiePaths != null || map.GroundPoints.Length > 0))
            {
                if (!(map.ZombiePaths is NavMeshData baked))
                {
                    Debug.LogWarning("[Zombies] the map has no paths: zombies will not find their way around walls. Create the map again.");
                    return null;
                }

                _instance = NavMesh.AddNavMeshData(baked);
                Debug.Log($"[Zombies] paths: from the map, {baked.sourceBounds.size.x:0} x {baked.sourceBounds.size.z:0} m");
                return new NavMeshZombiePaths();
            }

            var watch = Stopwatch.StartNew();
            var data = Build(map, out var colliders);
            if (data == null)
            {
                return null;
            }

            _built = data;
            _instance = NavMesh.AddNavMeshData(data);
            Debug.Log($"[Zombies] paths: built from {colliders} colliders in {watch.ElapsedMilliseconds} ms");
            return new NavMeshZombiePaths();
        }

        /// <summary>Takes the paths of <see cref="ForLevel"/> away again.</summary>
        public static void Unload()
        {
            _instance.Remove();
            if (_built != null)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(_built);
                else UnityEngine.Object.DestroyImmediate(_built);
                _built = null;
            }
        }

        /// <summary>
        /// Makes the ground of every safe zone not walkable. There are only boxes for that, so a zone becomes a polygon of 16
        /// sides around its circle: eight long boxes through its centre, each as wide as one side.
        /// </summary>
        /// <param name="level">Everything that is walked on.</param>
        public static void AddSafeZones(List<NavMeshBuildSource> sources, MapInfo map, Bounds level)
        {
            if (map == null)
            {
                return;
            }

            const int boxes = 8;
            foreach (var zone in map.Zones)
            {
                for (var i = 0; zone.IsSafe && i < boxes; i++)
                {
                    sources.Add(new NavMeshBuildSource
                    {
                        shape = NavMeshBuildSourceShape.ModifierBox,
                        size = new Vector3(2f * zone.Radius * Mathf.Tan(Mathf.PI / (2 * boxes)), level.size.y + 4f, 2f * zone.Radius),
                        transform = Matrix4x4.TRS(new Vector3(zone.Centre.x, level.center.y, zone.Centre.z),
                            Quaternion.Euler(0f, i * 180f / boxes, 0f), Vector3.one),
                        area = 1, // not walkable
                    });
                }
            }
        }

        private static NavMeshData Build(MapInfo map, out int colliders)
        {
            var bounds = new Bounds();
            colliders = 0;
            foreach (var collider in UnityEngine.Object.FindObjectsByType<Collider>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (!collider.enabled || collider.isTrigger || (GameLayers.LevelMask & (1 << collider.gameObject.layer)) == 0)
                {
                    continue;
                }

                if (colliders++ == 0) bounds = collider.bounds;
                else bounds.Encapsulate(collider.bounds);
            }

            if (colliders == 0 || colliders > MaxRuntimeColliders)
            {
                Debug.LogWarning($"[Zombies] no paths: {colliders} colliders, at most {MaxRuntimeColliders} are handled at the start.");
                return null;
            }

            bounds.Expand(2f);
            var sources = new List<NavMeshBuildSource>(colliders);
            NavMeshBuilder.CollectSources(bounds, GameLayers.LevelMask, NavMeshCollectGeometry.PhysicsColliders, 0,
                new List<NavMeshBuildMarkup>(), sources);
            AddSafeZones(sources, map, bounds);
            return NavMeshBuilder.BuildNavMeshData(Agent, sources, bounds, Vector3.zero, Quaternion.identity);
        }

        /// <remarks>The ray runs along the ground it starts on and does not look at the height of the goal, so one that ends
        /// under (or over) the goal's floor is not a way there.</remarks>
        public bool Straight(Vector3 from, Vector3 to) =>
            OnMesh(from, 1.2f, out var a) && OnMesh(to, 1.5f, out var b) && Flat(b - to) < 0.6f * 0.6f &&
            !NavMesh.Raycast(a, b, out var end, NavMesh.AllAreas) && Mathf.Abs(end.position.y - b.y) < SameFloor;

        public int Find(Vector3 from, Vector3 to, Vector3[] corners)
        {
            if (!OnMesh(from, 2.5f, out var a) || !OnMesh(to, 4f, out var b) ||
                !NavMesh.CalculatePath(a, b, NavMesh.AllAreas, _path) || _path.status == NavMeshPathStatus.PathInvalid)
            {
                return 0;
            }

            var count = _path.GetCornersNonAlloc(Buffer);
            var kept = Math.Min(count - 1, corners.Length); // a long way: the rest is asked for on the way there
            for (var i = 0; i < kept; i++)
            {
                corners[i] = Buffer[i + 1];
            }

            return Math.Max(0, kept);
        }

        private static readonly Vector3[] Buffer = new Vector3[64];

        private static bool OnMesh(Vector3 place, float within, out Vector3 at)
        {
            var found = NavMesh.SamplePosition(place, out var hit, within, NavMesh.AllAreas);
            at = hit.position;
            return found;
        }

        private static float Flat(Vector3 way) => way.x * way.x + way.z * way.z;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => (_instance, _built) = (default, null);
    }
}
