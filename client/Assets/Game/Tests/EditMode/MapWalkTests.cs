using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.DevTools.Editor;
using Game.Net;
using Game.Player;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// Walks the generated map (ADR 008) with the real controller. Every step is done twice from the same state: by the body
    /// that walked there, as on the server, and by one that was just put there, as in a client's replay. They must agree, or
    /// the player is corrected for as long as it keeps walking there. Skipped where the map does not exist.
    /// </summary>
    public sealed class MapWalkTests
    {
        private const int Walks = 150, Ticks = 240;

        [Test]
        public void AStepOnTheMap_IsTheSameWhenRepeated()
        {
            var path = LocalMapGenerator.ScenePath(LocalMapGenerator.AlderVale);
            if (!File.Exists(path))
            {
                Assert.Ignore("No local map here.");
            }

            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            try
            {
                var points = scene.GetRootGameObjects().Select(o => o.GetComponent<MapInfo>()).Single(i => i != null).GroundPoints;
                Physics.SyncTransforms();
                var settings = PlayerMotorSettings.Default;
                var walked = Body();
                var placed = Body();
                var random = new System.Random(5);
                var bad = new List<string>();
                var off = 0;
                for (var walk = 0; walk < Walks; walk++)
                {
                    var start = points[random.Next(points.Length)];
                    var state = PlayerMotorSimulation.Spawn(start + Vector3.up * 0.05f, random.Next(360), settings);
                    walked.Teleport(state.Position);
                    var input = new PlayerInput();
                    var inBurst = false;
                    for (var tick = 0; tick < Ticks; tick++)
                    {
                        if (tick % 60 == 0)
                        {
                            input = new PlayerInput
                            {
                                Move = Vector2.up, Yaw = random.Next(360), Buttons = random.Next(3) == 0 ? PlayerButtons.Sprint : PlayerButtons.None,
                            };
                        }

                        placed.Teleport(state.Position);
                        var replayed = PlayerMotorSimulation.Step(state, input, 1f / 30f, settings, placed);
                        var next = PlayerMotorSimulation.Step(state, input, 1f / 30f, settings, walked);
                        var error = Vector3.Distance(next.Position, replayed.Position);
                        if (error > 0.001f || next.Grounded != replayed.Grounded)
                        {
                            off++;
                            if (!inBurst)
                            {
                                bad.Add($"walk {walk} tick {tick} at {state.Position:F3} yaw {input.Yaw}: {error:0.000} m apart, " +
                                        $"grounded {state.Grounded} -> {next.Grounded}/{replayed.Grounded}, " +
                                        $"moved {(next.Position - state.Position).ToString("F3")} / {(replayed.Position - state.Position).ToString("F3")}");
                            }
                        }

                        inBurst = error > 0.001f;
                        state = next;
                    }
                }

                Debug.Log($"[MapWalk] {off} of {Walks * Ticks} steps differ, {bad.Count} places\n" + string.Join("\n", bad.Take(40)));
                Assert.That(off, Is.LessThan(Walks * Ticks / 1000), string.Join("\n", bad.Take(10)));
            }
            finally
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
            }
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
