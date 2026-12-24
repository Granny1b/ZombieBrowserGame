using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.DevTools.Editor;
using Game.Net;
using Game.Zombies;
using Game.Zombies.Editor;
using Game.Zombies.Server;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Tests.Zombies
{
    /// <summary>The saved zones on the generated map: every place is good, and a zombie there gets away. Skipped where the map does not exist.</summary>
    public sealed class ZombieZoneMapTests
    {
        private const int PlayerId = 9;
        private const uint MaxTicks = 30 * 25;

        private ZombieZoneMap _map;
        private ZombieZoneLayout _layout;
        private IDisposable _paths;

        [OneTimeSetUp]
        public void OpenTheMap()
        {
            var path = LocalMapGenerator.ScenePath(LocalMapGenerator.AlderVale);
            if (!File.Exists(path))
            {
                Assert.Ignore("No local map here.");
            }

            _map = ZombieZoneMap.Open(EditorSceneManager.OpenScene(path, OpenSceneMode.Single));
            _layout = ZombieZoneEdits.Load(LocalMapGenerator.AlderVale);
            _paths = _map.LoadPaths();
        }

        [OneTimeTearDown]
        public void CloseTheMap()
        {
            _paths?.Dispose();
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
        }

        [Test]
        public void EveryPlace_PassesTheCheck_OnTheMapItWasMadeFor()
        {
            Assert.That(_map.HasPaths, Is.True);
            if (_layout.MapFingerprint != _map.Fingerprint())
            {
                Assert.Ignore($"The map here ({_map.Fingerprint()}) is not the one the places were checked on ({_layout.MapFingerprint}). " +
                              "Tools > Zombie Spawn Editor > Check the places.");
            }

            var bad = _layout.Places.Select(p => (p, _map.WhyNot(p))).Where(p => p.Item2 != null).Select(p => $"{p.p:F1} {p.Item2}").ToList();
            Assert.That(bad, Is.Empty);
            Assert.That(_layout.Places.All(p => _layout.ZoneAt(p) >= 0), Is.True);
        }

        /// <summary>The walk itself, with the real motor: from every place to a sound at another one near it.</summary>
        [Test]
        public void FromEveryPlace_AZombieWalksAway()
        {
            var definition = ScriptableObject.CreateInstance<ZombieDefinition>();
            try
            {
                ZombieCatalog.RegisterHitShapes(new[] { definition });
                var paths = NavMeshZombiePaths.ForLevel(_map.Info);
                var players = new List<ZombiePrey>();
                var hits = new HitLog();
                var stuck = new List<string>();
                var alone = 0;
                var cells = _layout.Places.ToLookup(p => _layout.CellAt(p.x, p.z));
                foreach (var from in _layout.Places)
                {
                    var goals = ZombieZoneEdits.CellsWithin(_layout, from, 26f).SelectMany(c => cells[c]).Where(p => (p - from).magnitude > 6f)
                        .OrderBy(p => (p - from).sqrMagnitude).Take(3).ToList();
                    if (goals.Count == 0) alone++;
                    var left = goals.Count == 0;
                    foreach (var goal in goals)
                    {
                        var server = new ZombieServer(new PhysicsZombieLevel());
                        server.Begin(new[] { definition }, 1, 5u);
                        server.Paths = paths;
                        Assert.That(server.TrySpawn(0, from, 0f, 1u, out _), Is.True);
                        for (var tick = 2u; tick < MaxTicks && !left; tick++)
                        {
                            if (tick % 90 == 2) server.MakeNoise(PlayerId, goal, 60f);
                            server.Step(tick, players, null, hits);
                            left = (server.Zombies[0].To.Position - from).magnitude > 5f || (server.Zombies[0].To.Position - goal).magnitude < 2f;
                        }

                        if (left) break;
                    }

                    if (!left) stuck.Add($"{from:F1} in {_layout.Zones[_layout.ZoneAt(from)].Name}");
                }

                Debug.Log($"[ZombieZones] {_layout.Places.Length} places, {alone} without another near, {stuck.Count} stuck\n{string.Join("\n", stuck)}");
                Assert.That(stuck, Is.Empty, string.Join("\n", stuck));
            }
            finally
            {
                Object.DestroyImmediate(definition);
            }
        }

        [Test]
        public void TheMapsFingerprint_ChangesWithAWall_AndOnlyThen()
        {
            Assert.That(ZombieZoneMap.Open(_map.Info.gameObject.scene).Fingerprint(), Is.EqualTo(_map.Fingerprint()));
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.layer = GameLayers.Level;
            try
            {
                var changed = ZombieZoneMap.Open(_map.Info.gameObject.scene);
                Assert.That(changed.Fingerprint(), Is.Not.EqualTo(_map.Fingerprint()));
            }
            finally
            {
                Object.DestroyImmediate(wall);
                NavMeshZombiePaths.ForLevel(_map.Info); // the others put it away
            }
        }

        [Test]
        public void APlaceThatIsBlocked_IsReplaced()
        {
            var layout = Object.Instantiate(_layout);
            var zone = _layout.ZoneAt(_layout.Places[0]);
            var blocked = _layout.Places.First(p => _layout.ZoneAt(p) == zone);
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.layer = GameLayers.Level;
            wall.transform.position = blocked + Vector3.up;
            wall.transform.localScale = new Vector3(1.5f, 2f, 1.5f);
            Physics.SyncTransforms();
            try
            {
                var map = ZombieZoneMap.Open(_map.Info.gameObject.scene);
                using var paths = map.LoadPaths();
                Assert.That(map.WhyNot(blocked), Is.EqualTo("no room to stand"));
                var bad = ZombieZoneEdits.CheckPlaces(layout, map);
                Assert.That(bad.Values.Sum(), Is.EqualTo(1));
                Assert.That(layout.Places, Has.No.Member(blocked));
                Assert.That(layout.MapFingerprint, Is.Not.EqualTo(_layout.MapFingerprint));
                Assert.That(layout.Places.Length, Is.GreaterThanOrEqualTo(_layout.Places.Length - 1));
            }
            finally
            {
                Object.DestroyImmediate(wall);
                Object.DestroyImmediate(layout);
                NavMeshZombiePaths.ForLevel(_map.Info);
            }
        }
    }
}
