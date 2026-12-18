using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Inventory;
using Game.Missions;
using Game.Net;
using Game.Net.FishNet.Editor;
using Game.Player;
using Game.Zombies.Server;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.Video;
using Object = UnityEngine.Object;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Makes the playable copy of a map built from paid packs (ADR 008). The map itself and the copy are git-ignored and
    /// exist on the owner's PC only; this code knows the map by path and by the names of its markers, never by reference.
    /// The source scene is never saved. Run it again after the map changed.
    /// <para>The copy loses the survey tools and the markers, and gets what the grey box has: player starts, loot spots,
    /// a camera and the NetworkManager, plus <see cref="MapInfo"/> with checked places for zombies. <c>-map aldervale</c>
    /// builds it (<see cref="BuildTools.MapFlag"/>); <see cref="MapSceneProcessor"/> then makes the server's and the client's version.</para>
    /// Batch: <c>-executeMethod Game.DevTools.Editor.LocalMapGenerator.CreateFromCommandLine</c>
    /// </summary>
    public static class LocalMapGenerator
    {
        public const string AlderVale = "aldervale";
        public const string MapFolder = LocalAssetRegistrySetup.LocalFolder + "/Maps";

        private const string Source = "Assets/ThirdParty/GrandZ/FieldArt/AlderVale/AlderValeIsland.unity";
        private const string LightPipeline = "Assets/ThirdParty/GrandZ/FieldArt/AlderVale/IslandBuilt/Alder survey.asset";
        private const string MarkerType = "AlderVale.ValeMarker";

        /// <summary>What the map had on 2026-12-17. It may grow; with fewer, something of it got lost.</summary>
        private const int MinArrivals = 22, MinSearches = 104, MinZones = 31;
        private const float SeaLevel = 12f;

        /// <summary>Feet this deep is a player with its head under water.</summary>
        private const float DrownHeight = SeaLevel - 1.7f;

        private const int ZombiePoints = 900;
        private const float ZombiesFromArrivals = 45f;

        /// <summary>The generated scene of a map.</summary>
        public static string ScenePath(string mapId) => $"{MapFolder}/{mapId}.unity";

        /// <summary>The terrain's shape without its looks, for the server.</summary>
        public static string ServerTerrainPath(string mapId) => $"{MapFolder}/{mapId}_terrain.asset";

        [MenuItem("Tools/Setup/Create Alder Vale Map", priority = 3)]
        public static void CreateFromMenu() => EditorTaskRunner.Run("Create Alder Vale Map", () =>
        {
            if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            {
                LootLayout.WhileGenerating(Generate);
            }
        });

        public static void CreateFromCommandLine() =>
            EditorTaskRunner.Run("Create Alder Vale Map", () => LootLayout.WhileGenerating(Generate));

        /// <summary>
        /// What a search marker of the map becomes. <paramref name="goods"/> is the marker's kind of goods by name. Medical
        /// places (the clinic, the pharmacy, the triage tents) give the clinic's list (ADR 023 S3).
        /// </summary>
        public static (string Table, int Tier, int CrateSlots) LootFor(string goods, int risk)
        {
            var rare = goods == "Military" || goods == "Rare";
            var medical = goods == "Medical";
            var crate = rare ? 8 : risk >= 4 && (medical || goods == "Industrial") ? 6 : 0;
            var table = rare ? "loot.military" : medical ? "loot.clinic" : "loot.house";
            return (table, Mathf.Clamp(risk - 1, 1, rare ? 4 : 3), crate);
        }

        private static void Generate()
        {
            if (!File.Exists(Source))
            {
                throw new FileNotFoundException($"{Source} is not here. The map is made of paid packs and exists on the owner's PC only.");
            }

            NetSceneSetup.CheckLayers();
            Directory.CreateDirectory(MapFolder);
            var path = ScenePath(AlderVale);
            File.Copy(Source, path, overwrite: true);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            var world = scene.GetRootGameObjects().Single(o => o.name == "World").transform;

            RemoveSurveyTools(world);
            AddRoadColliders(world);
            // Below the world until the loot is in: LootLayout takes a map with its rules at the root for a finished one.
            var info = new GameObject("Map").AddComponent<MapInfo>();
            info.transform.SetParent(world, false);
            info.MapId = AlderVale;
            info.DrownHeight = DrownHeight;
            foreach (var step in Steps())
            {
                step.Add(world, info);
                Debug.Log($"[Create Map] {step.GetType().Name} done");
            }

            Physics.SyncTransforms();

            var markers = ReadMarkers(world);
            var arrivals = markers.Where(m => m.Kind == "Arrival").ToList();
            var searches = markers.Where(m => m.Kind == "Search").ToList();
            var zones = markers.Where(m => m.Kind == "Population").ToList();
            if (arrivals.Count < MinArrivals || searches.Count < MinSearches || zones.Count < MinZones)
            {
                throw new InvalidOperationException($"Expected at least {MinArrivals} arrivals, {MinSearches} searches and {MinZones} zones, found " +
                                                    $"{arrivals.Count}, {searches.Count} and {zones.Count}. Parts of the map are missing.");
            }

            var spawnPoints = AddPlayerStarts(arrivals);
            var lootSpots = AddLoot(searches);
            var stations = AddMissionStations(Find(world, "Gameplay"));
            info.transform.SetParent(null, false);
            (info.GroundPoints, info.Zones) = FindZombiePoints(world, zones, arrivals, info);
            info.ZombiePaths = BakeZombiePaths(world, info);
            var pipeline = AssetDatabase.LoadAssetAtPath<RenderPipelineAsset>(LightPipeline);
            if (pipeline == null)
            {
                throw new FileNotFoundException($"{LightPipeline}: the map's render settings for the browser are missing.");
            }

            info.gameObject.AddComponent<ScenePipelineOverride>().Pipeline = pipeline;

            Object.DestroyImmediate(Find(world, "Gameplay").gameObject);
            Object.DestroyImmediate(Find(world, "Navigation").gameObject);
            SaveServerTerrain(world);
            AddCamera();
            NetSceneSetup.AddNetworkManager(spawnPoints);

            var low = spawnPoints.Select(p => p.position).Concat(info.GroundPoints).Min(p => p.y);
            if (low < SeaLevel)
            {
                throw new InvalidOperationException($"A player start or zombie place is under water (height {low:0.0}).");
            }

            if (!EditorSceneManager.SaveScene(scene, path))
            {
                throw new InvalidOperationException($"Could not save {path}.");
            }

            if (LootLayout.Load(AlderVale) != null)
            {
                // The ground moved some a little. The scene and its layout must say the same, or a server build stops.
                LootLayout.Save(AlderVale, LootLayout.Read(LootLayout.SpotsIn(scene)));
            }

            AssetDatabase.SaveAssets();
            var colliders = Object.FindObjectsByType<Collider>(FindObjectsInactive.Exclude, FindObjectsSortMode.None).Length;
            Debug.Log($"[Create Map] saved {path}: {colliders} active colliders, {spawnPoints.Length} player starts, " +
                      $"{lootSpots} loot spots, {stations} mission places, {info.GroundPoints.Length} zombie places in {zones.Count} zones");
        }

        /// <summary>What the features add to the map, in the order they ask for.</summary>
        public static IEnumerable<IMapStep> Steps() => TypeCache.GetTypesDerivedFrom<IMapStep>().Where(t => !t.IsAbstract)
            .Select(t => (IMapStep)Activator.CreateInstance(t))
            .OrderBy(s => s.Order).ThenBy(s => s.GetType().FullName, StringComparer.Ordinal);

        private static Transform Find(Transform world, string name)
        {
            var found = world.Find(name);
            return found != null ? found : throw new InvalidOperationException($"The map has no '{name}' group any more.");
        }

        private static void RemoveSurveyTools(Transform world)
        {
            Object.DestroyImmediate(Find(world, "Survey rig").gameObject);
            foreach (var video in world.GetComponentsInChildren<VideoPlayer>(true))
            {
                Object.DestroyImmediate(video); // browsers cannot play them, and they are big
            }
        }

        /// <summary>The roads lie a few centimetres above the terrain without a collider: feet and dropped things would sink in.</summary>
        private static void AddRoadColliders(Transform world)
        {
            var added = 0;
            foreach (var filter in Find(world, "Roads").GetComponentsInChildren<MeshFilter>())
            {
                if (filter.sharedMesh != null && filter.GetComponent<Collider>() == null)
                {
                    filter.gameObject.AddComponent<MeshCollider>().sharedMesh = filter.sharedMesh;
                    added++;
                }
            }

            Debug.Log($"[Create Map] {added} road colliders");
        }

        // ---------------------------------------------------------------- markers

        private struct Marker
        {
            public string Name, Kind, Goods;
            public Vector3 Position;
            public float Yaw, Radius;
            public int Risk, Density;
        }

        /// <summary>The map's own marker script is not in git, so it is read by name.</summary>
        private static List<Marker> ReadMarkers(Transform world)
        {
            var markers = new List<Marker>();
            foreach (var behaviour in world.GetComponentsInChildren<MonoBehaviour>())
            {
                if (behaviour == null || behaviour.GetType().FullName != MarkerType)
                {
                    continue;
                }

                var so = new SerializedObject(behaviour);
                string Name(string property)
                {
                    var p = so.FindProperty(property);
                    return p.enumNames[p.enumValueIndex];
                }

                markers.Add(new Marker
                {
                    Name = behaviour.name,
                    Kind = Name("kind"),
                    Goods = Name("goods"),
                    Position = behaviour.transform.position,
                    Yaw = behaviour.transform.eulerAngles.y,
                    Radius = so.FindProperty("radius").floatValue,
                    Risk = so.FindProperty("risk").intValue,
                    Density = so.FindProperty("density").intValue,
                });
            }

            return markers;
        }

        private static bool Ground(Vector3 near, out Vector3 ground, float above = 1f, float below = 3f)
        {
            var hit = Physics.Raycast(near + Vector3.up * above, Vector3.down, out var found, above + below, GameLayers.LevelMask,
                QueryTriggerInteraction.Ignore);
            ground = hit ? found.point : near;
            return hit;
        }

        private static Vector3 Snap(Marker marker) => Ground(marker.Position, out var ground)
            ? ground
            : throw new InvalidOperationException($"There is no ground under the marker '{marker.Name}' at {marker.Position}.");

        private static Transform[] AddPlayerStarts(List<Marker> arrivals)
        {
            var root = new GameObject("SpawnPoints").transform;
            return arrivals.Select(marker =>
            {
                var start = new GameObject(marker.Name).transform;
                start.SetParent(root, false);
                start.SetPositionAndRotation(Snap(marker), Quaternion.Euler(0f, marker.Yaw, 0f));
                return start;
            }).ToArray();
        }

        /// <summary>The spots of the Loot Editor when there are any (ADR 012 E3), else one for every search marker.</summary>
        private static int AddLoot(List<Marker> searches)
        {
            var layout = LootLayout.Load(AlderVale);
            if (layout != null)
            {
                layout.Build(OnGround);
                return layout.Spots.Length;
            }

            var root = new GameObject(LootLayout.RootName).transform;
            foreach (var marker in searches)
            {
                var spot = new GameObject(marker.Name).AddComponent<LootSpot>();
                spot.transform.SetParent(root, false);
                spot.transform.SetPositionAndRotation(Snap(marker), Quaternion.Euler(0f, marker.Yaw, 0f));
                (spot.TableId, spot.Tier, spot.CrateSlots) = LootFor(marker.Goods, marker.Risk);
                spot.SpreadM = Mathf.Max(0.1f, marker.Radius);
            }

            return searches.Count;
        }

        /// <summary>
        /// A <see cref="MissionStation"/> for every marker in an "Objectives" group ("T03-1 Recover donated food" is T03-1):
        /// also the ones no mission uses yet, so the Mission Editor can offer them.
        /// </summary>
        private static int AddMissionStations(Transform gameplay)
        {
            var root = new GameObject("Missions").transform;
            var ids = new HashSet<string>();
            foreach (var group in gameplay.GetComponentsInChildren<Transform>(true).Where(t => t.name == "Objectives"))
            {
                foreach (Transform marker in group)
                {
                    var id = marker.name.Split(' ')[0];
                    if (!ids.Add(id))
                    {
                        throw new InvalidOperationException($"Two mission places are called {id}.");
                    }

                    var station = new GameObject(marker.name).AddComponent<MissionStation>();
                    station.StationId = id;
                    station.transform.SetParent(root, false);
                    station.transform.SetPositionAndRotation(
                        Ground(marker.position, out var ground) ? ground : throw new InvalidOperationException($"There is no ground under {marker.name}."),
                        Quaternion.Euler(0f, marker.eulerAngles.y, 0f));
                }
            }

            foreach (var id in MissionStationsInUse().Where(id => !ids.Contains(id)))
            {
                throw new InvalidOperationException($"A mission needs the place {id}, and the map does not have it.");
            }

            return ids.Count;
        }

        private static IEnumerable<string> MissionStationsInUse()
        {
            var catalog = MissionCatalog.Load();
            return catalog != null ? catalog.Missions.Where(m => m != null).SelectMany(m => m.Steps).Select(s => s.StationId) : Enumerable.Empty<string>();
        }

        /// <summary>The map may have changed a little under a saved spot. Looks close by first: a spot under a table must not end up on it.</summary>
        private static Vector3 OnGround(LootLayout.Spot spot)
        {
            if (Ground(spot.Position, out var ground, 0.1f, 0.1f) || Ground(spot.Position, out ground))
            {
                return ground;
            }

            Debug.LogWarning($"[Create Map] there is no ground under the loot spot '{spot.Name}' at {spot.Position}. It stays where it was: " +
                             "check it in Tools > Loot Editor.");
            return spot.Position;
        }

        /// <summary>
        /// Places in the zones where a zombie can stand and from where it can walk to the zone's centre (so never a roof or a
        /// closed yard), not near a player start. A bigger and denser zone gets more of them, and so more zombies. With them the
        /// zones of the game: those the map steps made and one for each of these. A zone whose centre is in a safe zone is left
        /// out whole, and so is every place in a safe zone.
        /// </summary>
        private static (Vector3[] Points, MapZone[] Zones) FindZombiePoints(Transform world, List<Marker> zones, List<Marker> arrivals, MapInfo info)
        {
            zones = zones.Where(z => !info.IsSafeAt(z.Position)).ToList();
            var made = info.Zones.ToList();
            var surface = world.GetComponents<MonoBehaviour>().Single(b => b != null && b.GetType().Name == "NavMeshSurface");
            var data = (NavMeshData)new SerializedObject(surface).FindProperty("m_NavMeshData").objectReferenceValue;
            Object.DestroyImmediate(surface); // only used here: BakeZombiePaths makes the game's own, for our body size
            var mesh = NavMesh.AddNavMeshData(data);
            try
            {
                var random = new System.Random(1);
                var weight = zones.Sum(z => z.Radius * z.Radius * z.Density);
                var all = new List<Vector3>();
                var path = new NavMeshPath();
                foreach (var zone in zones)
                {
                    var wanted = Mathf.Max(5, Mathf.RoundToInt(ZombiePoints * zone.Radius * zone.Radius * zone.Density / weight));
                    var mine = new List<Vector3>();
                    if (!NavMesh.SamplePosition(zone.Position, out var centre, 8f, NavMesh.AllAreas))
                    {
                        throw new InvalidOperationException($"Nobody can walk at the centre of the zone '{zone.Name}'.");
                    }

                    for (var attempt = 0; attempt < wanted * 60 && mine.Count < wanted; attempt++)
                    {
                        var angle = (float)random.NextDouble() * Mathf.PI * 2f;
                        var away = Mathf.Sqrt((float)random.NextDouble()) * zone.Radius;
                        // From a height within the zone's hills; the walk to the centre sorts out the wrong floors.
                        var at = zone.Position + new Vector3(Mathf.Cos(angle) * away, ((float)random.NextDouble() - 0.5f) * 12f, Mathf.Sin(angle) * away);
                        if (!NavMesh.SamplePosition(at, out var hit, 6f, NavMesh.AllAreas) || !Ground(hit.position, out var feet) ||
                            feet.y < SeaLevel + 0.3f || info.IsSafeAt(feet) ||
                            Physics.CheckCapsule(feet + Vector3.up * 0.7f, feet + Vector3.up * 1.6f, 0.5f, GameLayers.LevelMask, QueryTriggerInteraction.Ignore) ||
                            mine.Any(p => (p - feet).sqrMagnitude < 9f) ||
                            arrivals.Any(a => (a.Position - feet).sqrMagnitude < ZombiesFromArrivals * ZombiesFromArrivals) ||
                            !NavMesh.CalculatePath(centre.position, hit.position, NavMesh.AllAreas, path) || path.status != NavMeshPathStatus.PathComplete)
                        {
                            continue;
                        }

                        mine.Add(feet);
                    }

                    if (mine.Count < 5)
                    {
                        throw new InvalidOperationException($"Only {mine.Count} zombie places found in the zone '{zone.Name}'.");
                    }

                    Debug.Log($"[Create Map] zone '{zone.Name}': {mine.Count} of {wanted} zombie places");
                    made.Add(new MapZone
                    {
                        Id = zone.Name.ToLowerInvariant().Replace(' ', '-'), Name = zone.Name, Centre = zone.Position, Radius = zone.Radius,
                        Tier = zone.Risk, FirstPoint = all.Count, PointCount = mine.Count,
                    });
                    all.AddRange(mine);
                }

                return (all.ToArray(), made.ToArray());
            }
            finally
            {
                mesh.Remove();
            }
        }

        /// <summary>
        /// Where our zombies can walk, from the same colliders the game has (the map's own mesh is for another body size). Not
        /// under water and not in safe zones.
        /// </summary>
        private static NavMeshData BakeZombiePaths(Transform world, MapInfo info)
        {
            var bounds = new Bounds(world.position, Vector3.zero);
            foreach (var collider in world.GetComponentsInChildren<Collider>())
            {
                if (collider.enabled) bounds.Encapsulate(collider.bounds);
            }

            var sources = new List<NavMeshBuildSource>();
            UnityEngine.AI.NavMeshBuilder.CollectSources(bounds, GameLayers.LevelMask, NavMeshCollectGeometry.PhysicsColliders, 0,
                new List<NavMeshBuildMarkup>(), sources);
            var depth = SeaLevel - 0.6f - bounds.min.y;
            sources.Add(new NavMeshBuildSource
            {
                shape = NavMeshBuildSourceShape.ModifierBox,
                size = new Vector3(bounds.size.x, depth, bounds.size.z),
                transform = Matrix4x4.TRS(new Vector3(bounds.center.x, bounds.min.y + depth * 0.5f, bounds.center.z), Quaternion.identity, Vector3.one),
                area = 1, // not walkable
            });
            NavMeshZombiePaths.AddSafeZones(sources, info, bounds);
            var agent = NavMeshZombiePaths.Agent;
            var data = UnityEngine.AI.NavMeshBuilder.BuildNavMeshData(agent, sources, bounds, Vector3.zero, Quaternion.identity);
            var path = $"{MapFolder}/{AlderVale}_paths.asset";
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(data, path);
            Debug.Log($"[Create Map] zombie paths from {sources.Count} shapes, {new FileInfo(path).Length / 1024} kB");
            return data;
        }

        // ---------------------------------------------------------------- the rest

        private static void SaveServerTerrain(Transform world)
        {
            var source = world.GetComponentsInChildren<TerrainCollider>().Single().terrainData;
            if (source.treeInstanceCount > 0)
            {
                throw new InvalidOperationException("The terrain has trees of its own now; the server's copy would lose their colliders.");
            }

            var size = source.heightmapResolution;
            var heights = source.GetHeights(0, 0, size, size);
            var copy = new TerrainData { heightmapResolution = size, size = source.size };
            copy.SetHeights(0, 0, heights);
            var check = copy.GetHeights(0, 0, size, size);
            for (var z = 0; z < size; z++)
            {
                for (var x = 0; x < size; x++)
                {
                    if (check[z, x] != heights[z, x])
                    {
                        throw new InvalidOperationException($"The server's terrain differs from the map's at {x}, {z}.");
                    }
                }
            }

            var holes = source.GetHoles(0, 0, source.holesResolution, source.holesResolution);
            if (holes.Cast<bool>().Any(solid => !solid))
            {
                copy.SetHoles(0, 0, holes);
            }

            AssetDatabase.DeleteAsset(ServerTerrainPath(AlderVale));
            AssetDatabase.CreateAsset(copy, ServerTerrainPath(AlderVale));
        }

        private static void AddCamera()
        {
            var definition = NetSceneSetup.LoadOrCreateDefinition<ThirdPersonCameraDefinition>(GreyBoxSceneGenerator.CameraDefinitionPath);
            var camera = GreyBoxSceneGenerator.BuildCamera(definition);
            camera.farClipPlane = 450f; // the fog is closed at 392 m
            // What the visitor sees before joining: Alder Crossing from above.
            camera.transform.position = new Vector3(-95f, 75f, -215f);
            camera.transform.LookAt(new Vector3(0f, 25f, -85f));
            var data = camera.GetUniversalAdditionalCameraData();
            data.renderPostProcessing = true; // the map's colours are a post-processing volume
            data.antialiasing = AntialiasingMode.FastApproximateAntialiasing;
        }
    }
}
