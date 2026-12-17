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
    /// Walks every mission on the generated map with the real controller: each place can be reached from the one before, and
    /// F works there. Skipped where the map does not exist.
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
                for (var mission = 0; mission < places.Count; mission++)
                {
                    var steps = catalog.Missions[mission].Steps;
                    var state = PlayerMotorSimulation.Spawn(places.Of(mission, 0) + Vector3.up * 0.05f, 0f, settings);
                    body.Teleport(state.Position);
                    for (var step = 0; step < steps.Length; step++)
                    {
                        var place = places.Of(mission, step);
                        var name = $"{catalog.Missions[mission].Title}, {steps[step].StationId}";
                        state = Walk(state, place, settings, body, name);
                        Assert.That(MissionReach.IsNear(state.Position, place, steps[step].RadiusM), $"{name}: reached {state.Position:F2}, it is at {place:F2}");
                        Assert.That(MissionReach.IsInSight(HitboxLayout.Eye(state.Position, state.Posture), place), $"{name}: something is in the way");
                    }
                }
            }
            finally
            {
                surface.Remove();
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
            }
        }

        private static MotorState Walk(MotorState state, Vector3 to, PlayerMotorSettings settings, CharacterControllerBody body, string name)
        {
            var way = new NavMeshPath();
            Assert.That(NavMesh.SamplePosition(state.Position, out var start, 2f, NavMesh.AllAreas), $"{name}: no ground at the start");
            Assert.That(NavMesh.SamplePosition(to, out var end, 1f, NavMesh.AllAreas), $"{name}: nobody can stand there");
            Assert.That(NavMesh.CalculatePath(start.position, end.position, NavMesh.AllAreas, way) && way.status == NavMeshPathStatus.PathComplete,
                $"{name}: there is no way to it");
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
