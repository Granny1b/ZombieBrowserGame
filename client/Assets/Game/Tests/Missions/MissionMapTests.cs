using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.DevTools.Editor;
using Game.Missions;
using Game.Missions.Editor;
using Game.Net;
using Game.Player;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;

namespace Game.Tests.Missions
{
    /// <summary>
    /// Walks every mission on the generated map with the real controller: the first place from the edge of the safe zone, where
    /// the quest giver is, each other one from the one before, and F works there. All places are tried before it fails, so that it names
    /// every bad one. Skipped where the map does not exist.
    /// </summary>
    public sealed class MissionMapTests
    {
        [Test]
        public void EveryMission_CanBeWalked_AndItsKeysWork()
        {
            var path = LocalMapGenerator.ScenePath(LocalMapGenerator.AlderVale);
            if (!File.Exists(path))
            {
                Assert.Ignore("No local map here.");
            }

            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            var surface = default(NavMeshDataInstance);
            try
            {
                var map = scene.GetRootGameObjects().Select(o => o.GetComponent<MapInfo>()).Single(i => i != null);
                surface = NavMesh.AddNavMeshData((NavMeshData)map.ZombiePaths);
                Physics.SyncTransforms();
                var catalog = MissionCatalog.Load();
                Assert.That(MissionEdits.MapProblems(catalog, MissionEdits.StationsIn(scene).Keys), Is.Empty);
                var places = MissionPlaces.OfScene(catalog);
                Assert.That(places.Available, Is.EqualTo(catalog.Missions.Length));
                var settings = PlayerMotorSettings.Default;
                var body = Body();
                var client = new ClientMissions();
                client.Begin(places);
                var home = map.Zones.Single(z => z.IsSafe); // the paths are the zombies': they end at its edge
                Assert.That(NavMesh.SamplePosition(home.Centre, out var start, home.Radius + 15f, NavMesh.AllAreas), "no ground at the safe zone");
                var problems = new List<string>();
                for (var mission = 0; mission < places.Count; mission++)
                {
                    var steps = catalog.Missions[mission].Steps;
                    var state = PlayerMotorSimulation.Spawn(start.position + Vector3.up * 0.05f, 0f, settings);
                    body.Teleport(state.Position);
                    for (var step = 0; step < steps.Length; step++)
                    {
                        var place = places.Of(mission, step);
                        var name = $"{catalog.Missions[mission].Title}, {steps[step].StationId}";
                        state = Walk(state, place, settings, body, name, problems);
                        if (!MissionReach.IsNear(state.Position, place, steps[step].RadiusM))
                        {
                            problems.Add($"{name}: reached {state.Position:F2}, it is at {place:F2}");
                            state = PlayerMotorSimulation.Spawn(place + Vector3.up * 0.05f, 0f, settings); // the next ones may still be fine
                            body.Teleport(state.Position);
                        }

                        var eye = HitboxLayout.Eye(state.Position, state.Posture);
                        if (!MissionReach.IsInSight(eye, place))
                        {
                            problems.Add($"{name}: something is in the way");
                        }

                        var news = new MissionMessage();
                        news.States.Add(new MissionState { Mission = (byte)mission, Step = (byte)step });
                        client.Apply(news, 0f);
                        var offered = client.FindHold(state.Position, eye, 0f, MissionReach.IsInSight);
                        if (offered != (steps[step].Kind == MissionStepKind.Hold ? mission : -1))
                        {
                            problems.Add($"{name}: F is for mission {offered} here");
                        }
                    }

                    client.Clear();
                }

                Assert.That(problems, Is.Empty, string.Join("\n", problems));
            }
            finally
            {
                surface.Remove();
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
            }
        }

        /// <summary>Every mission has a zone, or the list says that nobody knows how risky it is.</summary>
        [Test]
        public void EveryMission_HasARisk()
        {
            var path = LocalMapGenerator.ScenePath(LocalMapGenerator.AlderVale);
            if (!File.Exists(path))
            {
                Assert.Ignore("No local map here.");
            }

            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            try
            {
                var map = scene.GetRootGameObjects().Select(o => o.GetComponent<MapInfo>()).Single(i => i != null);
                var catalog = MissionCatalog.Load();
                var list = new MissionList();
                list.Begin(MissionPlaces.OfScene(catalog), map);
                for (var i = 0; i < catalog.Missions.Length; i++)
                {
                    Assert.That(list.RiskOf(i), Is.InRange(1, 5), catalog.Missions[i].Title);
                    TestContext.WriteLine($"{catalog.Missions[i].Title}: {map.Zones[list.ZoneOf(i)].Id}, risk {list.RiskOf(i)}");
                }
            }
            finally
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
            }
        }

        /// <summary>One search covers only part of the island: then it goes on from where that one ended.</summary>
        private static MotorState Walk(MotorState state, Vector3 to, PlayerMotorSettings settings, CharacterControllerBody body, string name, List<string> problems)
        {
            if (!NavMesh.SamplePosition(to, out var end, 1f, NavMesh.AllAreas))
            {
                problems.Add($"{name}: nobody can stand there");
                return state;
            }

            var way = new NavMeshPath();
            for (var part = 0; part < 30; part++)
            {
                var before = state.Position;
                if (!NavMesh.SamplePosition(before, out var start, 2f, NavMesh.AllAreas) ||
                    !NavMesh.CalculatePath(start.position, end.position, NavMesh.AllAreas, way) || way.status == NavMeshPathStatus.PathInvalid)
                {
                    break;
                }

                state = Follow(state, way, settings, body);
                if (way.status == NavMeshPathStatus.PathComplete)
                {
                    return state;
                }

                if ((state.Position - before).sqrMagnitude < 4f)
                {
                    break;
                }
            }

            problems.Add($"{name}: there is no way to it from {state.Position:F1}");
            return state;
        }

        private static MotorState Follow(MotorState state, NavMeshPath way, PlayerMotorSettings settings, CharacterControllerBody body)
        {
            foreach (var corner in way.corners)
            {
                for (var tick = 0; tick < 30 * 60; tick++)
                {
                    var offset = corner - state.Position;
                    offset.y = 0f;
                    if (offset.magnitude < 0.3f)
                    {
                        break;
                    }

                    var input = new PlayerInput { Move = Vector2.up, Yaw = Mathf.Atan2(offset.x, offset.z) * Mathf.Rad2Deg };
                    state = PlayerMotorSimulation.Step(state, input, 1f / 30f, settings, body);
                }
            }

            return state;
        }

        private static CharacterControllerBody Body()
        {
            var player = new GameObject("Player") { layer = GameLayers.Player };
            var controller = player.AddComponent<CharacterController>();
            CharacterMovementDefinition.Apply(null, controller, Posture.Stand);
            return new CharacterControllerBody(controller);
        }
    }
}
