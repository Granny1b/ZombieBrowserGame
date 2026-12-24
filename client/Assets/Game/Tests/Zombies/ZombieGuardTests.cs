using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Core;
using Game.DevTools.Editor;
using Game.Missions;
using Game.Net;
using Game.Net.Combat;
using Game.Zombies;
using Game.Zombies.Editor;
using Game.Zombies.Server;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;
using Object = UnityEngine.Object;

namespace Game.Tests.Zombies
{
    /// <summary>Guards of missions (ADR 038): where they appear, that they come to the station, and that a handle means one life.</summary>
    public sealed class ZombieGuardTests
    {
        private static readonly Vector3 Centre = new Vector3(-900f, 0f, 700f);
        private readonly List<Object> _made = new List<Object>();
        private System.Random _random;
        private ZombieDefinition _kind;

        [SetUp]
        public void SetUp()
        {
            _random = new System.Random(5);
            _kind = ScriptableObject.CreateInstance<ZombieDefinition>();
            _made.Add(_kind);
            ZombieCatalog.RegisterHitShapes(new[] { _kind });
        }

        [TearDown]
        public void TearDown()
        {
            MapInfo.Active = null;
            NavMeshZombiePaths.Unload();
            foreach (var made in _made) Object.DestroyImmediate(made);
            _made.Clear();
        }

        private float Random01() => (float)_random.NextDouble();

        private void Box(Vector3 centre, Vector3 size)
        {
            var box = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _made.Add(box);
            box.layer = GameLayers.Level;
            box.transform.position = Centre + centre;
            box.transform.localScale = size;
            Physics.SyncTransforms();
        }

        private ZombieServer Server(int capacity = 16)
        {
            var server = new ZombieServer();
            server.Begin(new[] { _kind }, capacity, 3u);
            return server;
        }

        private MapInfo Map(params MapZone[] zones)
        {
            var go = new GameObject("Map");
            _made.Add(go);
            var map = go.AddComponent<MapInfo>();
            map.Zones = zones;
            return MapInfo.Active = map;
        }

        private static float Flat(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        // ------------------------------------------------------------------ where

        [Test]
        public void AGuard_AppearsInTheRing_OutsideSafeZones_WhereNobodyNoticesIt()
        {
            Box(Vector3.down * 0.5f, new Vector3(140f, 1f, 140f));
            var map = Map(new MapZone { Id = "safe", Centre = Centre + Vector3.right * 35f, Radius = 12f, IsSafe = true });
            var server = Server();
            var guards = new ZombieGuards();
            bool Noticed(Vector3 at) => at.z < Centre.z; // somebody looks at the southern half
            var found = new List<Vector3>();
            for (var tick = 1u; tick <= 200u; tick++)
            {
                if (!guards.TryFind(server, tick, Centre, 25f, 45f, Random01, Noticed, out var feet, out var home)) continue;
                found.Add(feet);
                Assert.That(Flat(home, Centre), Is.LessThan(0.5f), "it goes to the station");
            }

            Assert.That(found.Count, Is.GreaterThan(190));
            Assert.That(found.All(f => Flat(f, Centre) >= 25f && Flat(f, Centre) <= 45f), Is.True);
            Assert.That(found.Any(f => map.IsSafeAt(f)), Is.False);
            Assert.That(found.All(f => f.z >= Centre.z), Is.True);
            Assert.That(found.Count(f => Flat(f, Centre) > 35.5f), Is.InRange(found.Count * 0.4f, found.Count * 0.65f), "as many per square metre");
        }

        [Test]
        public void NoWayToTheStation_OrTooLongAWay_IsNoPlace()
        {
            Box(new Vector3(0f, -0.5f, 0f), new Vector3(20f, 1f, 20f));
            Box(new Vector3(40f, -0.5f, 0f), new Vector3(30f, 1f, 60f)); // an island of its own
            var server = Server();
            var guards = new ZombieGuards();
            for (var tick = 1u; tick <= 60u; tick++)
            {
                Assert.That(guards.TryFind(server, tick, Centre, 26f, 50f, Random01, _ => false, out _, out _), Is.False);
            }

            Assert.That(guards.NoPlace, Is.EqualTo(60));
            Assert.That(server.TryWay(Centre + Vector3.left * 8f, Centre + Vector3.right * 8f, 20f, out _), Is.True);
            Assert.That(server.TryWay(Centre + Vector3.left * 8f, Centre + Vector3.right * 8f, 10f, out _), Is.False, "too long");
        }

        /// <summary>However many missions ask in one tick, the tick looks at so many places and no more; the next one starts anew.</summary>
        [Test]
        public void AllWhoAskInOneTick_ShareItsLooks()
        {
            Box(Vector3.down * 0.5f, new Vector3(140f, 1f, 140f));
            var server = Server();
            var guards = new ZombieGuards();
            var looks = 0;
            bool Noticed(Vector3 _)
            {
                looks++;
                return true;
            }

            for (var asked = 0; asked < 10; asked++) guards.TryFind(server, 7u, Centre, 25f, 45f, Random01, Noticed, out _, out _);
            Assert.That(looks, Is.InRange(1, ZombieGuards.LooksPerTick));
            Assert.That(guards.TryFind(server, 7u, Centre, 25f, 45f, Random01, _ => false, out _, out _), Is.False, "nothing left in this tick");
            Assert.That(guards.TryFind(server, 8u, Centre, 25f, 45f, Random01, _ => false, out _, out _), Is.True);
            Assert.That(guards.TryFind(server, 9u, Centre, 45f, 25f, Random01, _ => false, out _, out _), Is.False, "a ring the wrong way round");
        }

        // ------------------------------------------------------------------ whose life

        [Test]
        public void AHandle_MeansOneLife_AlsoWhenThePlaceIsUsedAgain()
        {
            using var world = new Disposing(new ZombieTestWorld(1));
            var server = world.World.Server;
            var index = world.World.Spawn(Vector3.zero);
            var first = server.GenerationOf(index);
            Assert.That(first, Is.GreaterThan(0u));
            Assert.That(server.GenerationOf(index + 1), Is.EqualTo(0u));
            Assert.That(server.GenerationOf(-1), Is.EqualTo(0u));
            world.World.Hit(index, ZombiePart.Head, 1000);
            world.World.Step();
            Assert.That(world.World.Zombie(index).Alive, Is.False);
            Assert.That(server.GenerationOf(index), Is.EqualTo(0u), "a corpse does not live");
            world.World.Step(30 * 30);
            Assert.That(world.World.Spawn(Vector3.zero), Is.EqualTo(index), "the same place");
            Assert.That(server.GenerationOf(index), Is.Not.EqualTo(0u).And.Not.EqualTo(first));
            var second = server.GenerationOf(index);
            server.Begin(new[] { world.World.Definition }, 1, 7u);
            Assert.That(server.TrySpawn(0, Vector3.zero, 0f, 1u, out _), Is.True);
            Assert.That(server.GenerationOf(0), Is.Not.EqualTo(first).And.Not.EqualTo(second), "after a new start too");
        }

        private sealed class Disposing : IDisposable
        {
            public readonly ZombieTestWorld World;
            public Disposing(ZombieTestWorld world) => World = world;
            public void Dispose() => World.Dispose();
        }

        [Test]
        public void AGuard_CountsInTheTotal_AndInNoZone()
        {
            using var world = new Disposing(new ZombieTestWorld(8));
            var server = world.World.Server;
            var alive = new int[2];
            server.SetZone(world.World.Spawn(Vector3.zero), 1);
            var guard = world.World.Spawn(Vector3.right * 5f);
            server.CountZones(alive);
            Assert.That(alive, Is.EqualTo(new[] { 0, 1 }));
            Assert.That(server.Alive, Is.EqualTo(2));
            var refill = new ZombieRefill();
            for (var i = 0; i < 300; i++) Assert.That(refill.Due(server.Alive, 2, 6f), Is.False, "the crowd is full with it");
            world.World.Hit(guard, ZombiePart.Head, 1000);
            world.World.Step();
            server.CountZones(alive);
            Assert.That(alive, Is.EqualTo(new[] { 0, 1 }), "no zone misses it");
        }

        // ------------------------------------------------------------------ who

        /// <summary>The types that only missions ask for: never by themselves, no helmet to shoot off, and no bought art in git.</summary>
        [Test]
        public void TheGuards_NeverAppearByThemselves_AndHaveALookOnlyOnThisPc()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<ZombieCatalog>(ZombieContentGenerator.CatalogPath);
            var guards = catalog.Definitions.Where(d => d.SpawnWeight == 0).ToList();
            Assert.That(guards, Is.Not.Empty);
            Assert.That(catalog.Definitions.Take(4).Select(d => d.Id), Is.EqualTo(new[]
                { "zombie.infected", "zombie.military_sentry", "zombie.military_corpsman", "zombie.military_breacher" }), "the order is on the wire");
            foreach (var guard in guards)
            {
                Assert.That(guard.Validate(), Is.Empty, guard.Id);
                Assert.That(guard.Settings.HelmetHits, Is.EqualTo(0), guard.Id);
                Assert.That(guard.AssetId, Is.EqualTo(guard.Id));
                Assert.That(catalog.Assets.TryGet(guard.AssetId, out var entry), Is.True, guard.Id);
                Assert.That(entry.Prefab, Is.Null, guard.Id);
            }

            for (var tier = 0; tier <= ZombieSpawnRules.MaxTier; tier++)
            for (var i = 0; i < 200; i++)
                Assert.That(catalog.Definitions[ZombieSpawnRules.Pick(catalog.Definitions, tier, i / 200f)].SpawnWeight, Is.GreaterThan(0));
        }

        /// <summary>What a page would load for a guard: plain material, no second UVs or tangents, two bones. Skipped without the art.</summary>
        [Test]
        public void TheLocalLooks_HoldOnlyWhatIsDrawn()
        {
            var local = AssetDatabase.LoadAssetAtPath<AssetRegistry>(LocalAssetRegistrySetup.RegistryPath);
            var catalog = AssetDatabase.LoadAssetAtPath<ZombieCatalog>(ZombieContentGenerator.CatalogPath);
            var looks = 0;
            foreach (var guard in catalog.Definitions.Where(d => d.SpawnWeight == 0))
            {
                if (local == null || !local.TryGet(guard.Id, out var entry) || entry.Prefab == null) continue;
                looks++;
                foreach (var path in AssetDatabase.GetDependencies(AssetDatabase.GetAssetPath(entry.Prefab)))
                {
                    Assert.That(path, Does.Not.Contain("Bloody").And.Not.Contain("/Districts/"), $"{guard.Id} brings the original along");
                }

                var body = entry.Prefab.GetComponent<ModularZombie>();
                Assert.That(body.Ready, Is.True, guard.Id);
                Assert.That(entry.Data, Is.InstanceOf<ZombieMeshBank>(), guard.Id);
                Assert.That(body.Fits((ZombieMeshBank)entry.Data), Is.True, guard.Id);
                foreach (var skin in entry.Prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    Assert.That(skin.sharedMaterials.All(m => m.shader.name == "Universal Render Pipeline/Lit" && m.GetTexture("_BaseMap") != null), Is.True, $"{guard.Id} {skin.name}");
                    Assert.That(skin.sharedMesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Tangent) ||
                                skin.sharedMesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord1), Is.False, $"{guard.Id} {skin.name}");
                    Assert.That(skin.bones.Length, Is.EqualTo(skin.sharedMesh.bindposes.Length), $"{guard.Id} {skin.name}");
                }
            }

            if (looks == 0) Assert.Ignore("No local art here.");
        }

        // ------------------------------------------------------------------ on the map

        /// <summary>
        /// A player stands at each step of each mission and looks everywhere. A guard has to appear 20 to 60 m away within 10 s, unseen,
        /// and to come to the station. Skipped where the map does not exist.
        /// </summary>
        [Test]
        public void AtEveryStation_AGuardAppearsUnseen_AndComes()
        {
            var path = LocalMapGenerator.ScenePath(LocalMapGenerator.AlderVale);
            if (!File.Exists(path)) Assert.Ignore("No local map here.");
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            try
            {
                _kind = ScriptableObject.CreateInstance<ZombieDefinition>(); // opening a scene takes the unused ones away
                _made.Add(_kind);
                ZombieCatalog.RegisterHitShapes(new[] { _kind });
                MapInfo.Active = scene.GetRootGameObjects().Select(o => o.GetComponent<MapInfo>()).Single(i => i != null);
                Physics.SyncTransforms();
                var catalog = MissionCatalog.Load();
                var places = MissionPlaces.OfScene(catalog);
                var server = Server(4);
                var guards = new ZombieGuards();
                var nobody = new List<ZombiePrey>();
                List<string> none = new List<string>(), lost = new List<string>();
                var seconds = new List<float>();
                var watch = new System.Diagnostics.Stopwatch();
                double worst = 0d;
                int stations = 0, looks = 0, seen = 0;
                var walks = new List<float>();
                var tick = 1u;
                for (var mission = 0; mission < places.Count; mission++)
                {
                    for (var step = 0; places.Has(mission) && step < catalog.Missions[mission].Steps.Length; step++)
                    {
                        var station = places.Of(mission, step);
                        var name = $"{catalog.Missions[mission].Id} {catalog.Missions[mission].Steps[step].StationId}";
                        stations++;
                        bool Noticed(Vector3 at)
                        {
                            looks++;
                            if ((at - station).sqrMagnitude >= 400f && !ZombieSpawnRules.InView(station, at, GameLayers.LevelMask)) return false;
                            seen++;
                            return true;
                        }

                        var found = false;
                        Vector3 feet = default, home = default;
                        var asked = 0;
                        for (; asked < 300 && !found; asked++)
                        {
                            watch.Restart();
                            found = guards.TryFind(server, ++tick, station, 20f, 60f, Random01, Noticed, out feet, out home);
                            worst = Math.Max(worst, watch.Elapsed.TotalMilliseconds);
                        }

                        if (!found)
                        {
                            none.Add(name);
                            continue;
                        }

                        seconds.Add(asked / 30f);
                        Assert.That(server.TrySpawn(0, feet, 0f, tick, out var index), Is.True, name);
                        server.SetHome(index, home);
                        var nearest = float.PositiveInfinity;
                        var t = 0;
                        for (; t < 30 * 180 && nearest > 12f; t++)
                        {
                            server.Zombies[index].AwakeUntil = tick + 100u; // nobody is there to keep it awake
                            server.Step(++tick, nobody, null, null);
                            nearest = Mathf.Min(nearest, Vector3.Distance(server.Zombies[index].To.Position, station));
                        }

                        walks.Add(t / 30f);
                        if (nearest > 12f) lost.Add($"{name}: from {feet:F1} to {nearest:0} m");
                        server.Begin(new[] { _kind }, 4, tick);
                    }
                }

                seconds.Sort();
                walks.Sort();
                Debug.Log($"[Guards] {stations} steps, {seconds.Count} with a guard; asked for {seconds[seconds.Count / 2]:0.00} s in the middle, {seconds.Last():0.00} s at most; " +
                          $"slowest ask {worst:0.00} ms; {seen} of {looks} places were in view; walked {walks[walks.Count / 2]:0} s in the middle, {walks.Last():0} s at most; none at: {string.Join("; ", none)}; did not come: {string.Join("; ", lost)}");
                Assert.That(seen, Is.GreaterThan(stations / 2), "or nobody looked");
                Assert.That(lost, Is.Empty);
                Assert.That(none, Is.Empty);
            }
            finally
            {
                MapInfo.Active = null;
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
            }
        }
    }
}
