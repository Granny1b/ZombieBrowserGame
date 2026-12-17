using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.DevTools.Editor;
using Game.Net;
using Game.Zombies;
using Game.Zombies.Server;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;

namespace Game.Tests.Zombies
{
    /// <summary>Zombies on the generated map find the way to a shot they heard. Skipped where the map does not exist.</summary>
    public sealed class ZombieMapWalkTests
    {
        private const int PlayerId = 9, Walks = 80, MaxSeconds = 60;

        [Test]
        public void OnTheMap_AZombieReachesWhoItHeard()
        {
            var path = LocalMapGenerator.ScenePath(LocalMapGenerator.AlderVale);
            if (!File.Exists(path))
            {
                Assert.Ignore("No local map here.");
            }

            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            var definition = ScriptableObject.CreateInstance<ZombieDefinition>();
            try
            {
                var map = scene.GetRootGameObjects().Select(o => o.GetComponent<MapInfo>()).Single(i => i != null);
                Physics.SyncTransforms();
                ZombieCatalog.RegisterHitShapes(new[] { definition });
                var paths = NavMeshZombiePaths.ForLevel(map);
                Assert.That(paths, Is.Not.Null);
                var random = new System.Random(11);
                var players = new List<ZombiePrey>();
                int reached = 0, hidden = 0, hiddenReached = 0;
                var failed = new List<string>();
                var watch = new System.Diagnostics.Stopwatch();
                var ticks = 0;
                for (var walk = 0; walk < Walks; walk++)
                {
                    var from = map.GroundPoints[random.Next(map.GroundPoints.Length)];
                    var near = map.PointsNear(from.x, from.z, 25f).Where(p => (p - from).magnitude > 8f).ToList();
                    if (near.Count == 0)
                    {
                        continue;
                    }

                    var to = near[random.Next(near.Count)];
                    var server = new ZombieServer(new PhysicsZombieLevel());
                    server.Begin(new[] { definition }, 1, (uint)walk + 1u);
                    server.Paths = paths;
                    Assert.That(server.TrySpawn(0, from, random.Next(360), 1u, out _), Is.True);
                    players.Clear();
                    players.Add(new ZombiePrey { EntityId = PlayerId, Feet = to });
                    var hits = new HitLog();
                    var wall = !paths.Straight(from, to);
                    hidden += wall ? 1 : 0;
                    for (var tick = 2u; tick < 30u * MaxSeconds && hits.Hits.Count == 0; tick++)
                    {
                        if (tick % 150 == 2)
                        {
                            server.OnShotResolved(new FireSubmission { ShooterId = PlayerId }, new FireResult
                            {
                                Verdict = FireVerdict.Evaluated, HasOrigin = true, Origin = to + Vector3.up * 1.6f, NoiseRadiusCm = 20000,
                            });
                        }

                        watch.Start();
                        server.Step(tick, players, null, hits);
                        watch.Stop();
                        ticks++;
                    }

                    if (hits.Hits.Count > 0)
                    {
                        reached++;
                        hiddenReached += wall ? 1 : 0;
                    }
                    else
                    {
                        failed.Add($"{from:F1} -> {to:F1}, ended at {server.Zombies[0].To.Position:F1}, wall {wall}");
                    }
                }

                var all = reached + failed.Count;
                Debug.Log($"[ZombieMapWalk] {reached} of {all} reached the player ({hiddenReached} of {hidden} with something in the way), " +
                          $"{watch.Elapsed.TotalMilliseconds * 1000 / ticks:0} us per zombie tick\n{string.Join("\n", failed)}");
                Assert.That(failed.Count, Is.LessThanOrEqualTo(all / 25), string.Join("\n", failed));
            }
            finally
            {
                NavMesh.RemoveAllNavMeshData();
                Object.DestroyImmediate(definition);
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
            }
        }
    }
}
