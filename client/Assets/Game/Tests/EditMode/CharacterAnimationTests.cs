using System.Collections.Generic;
using System.Linq;
using Game.DevTools.Editor;
using Game.Net;
using Game.Player;
using NUnit.Framework;
using UnityEditor.Animations;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// Animation from gameplay state (ADR 003, round 2): velocity to MoveX/MoveZ/Speed, the remote airborne estimate
    /// from interpolated poses, Jump/Land edges, and the generated controller's parameters and blend tree layout.
    /// No paid clips are needed: the generator tests use empty in-memory clips.
    /// </summary>
    public sealed class CharacterAnimationTests
    {
        private const int TickRate = NetworkTimings.ServerTickRate;
        private const float Dt = 1f / TickRate;

        [Test]
        public void LocalPlanarVelocity_IsRelativeToTheYaw()
        {
            var v = new Vector3(0f, 3f, 4.5f); // forward along +Z, with some vertical speed (ignored)
            Assert.That(CharacterAnimationMath.LocalPlanarVelocity(v, 0f), Is.EqualTo(new Vector2(0f, 4.5f)));

            // Facing +X: moving +X is forward, moving +Z is to the left.
            var forward = CharacterAnimationMath.LocalPlanarVelocity(new Vector3(4.5f, 0f, 0f), 90f);
            Assert.That(forward.x, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(forward.y, Is.EqualTo(4.5f).Within(1e-4f));
            var left = CharacterAnimationMath.LocalPlanarVelocity(new Vector3(0f, 0f, 2f), 90f);
            Assert.That(left.x, Is.EqualTo(-2f).Within(1e-4f));
            Assert.That(left.y, Is.EqualTo(0f).Within(1e-4f));

            // Strafing right while facing 225 degrees.
            var yaw = 225f;
            var right = Quaternion.Euler(0f, yaw, 0f) * Vector3.right * 3f;
            var strafe = CharacterAnimationMath.LocalPlanarVelocity(right, yaw);
            Assert.That(strafe.x, Is.EqualTo(3f).Within(1e-4f));
            Assert.That(strafe.y, Is.EqualTo(0f).Within(1e-4f));
        }

        [Test]
        public void Smooth_ReachesTheTarget_AndSnapsWithoutSmoothTime()
        {
            var velocity = Vector2.zero;
            Assert.That(CharacterAnimationMath.Smooth(Vector2.zero, Vector2.one, ref velocity, 0f, Dt), Is.EqualTo(Vector2.one));

            var current = Vector2.zero;
            velocity = Vector2.zero;
            var previous = 0f;
            for (var i = 0; i < 60; i++)
            {
                current = CharacterAnimationMath.Smooth(current, new Vector2(0f, 4.5f), ref velocity, 0.1f, 1f / 60f);
                Assert.That(current.y, Is.GreaterThanOrEqualTo(previous), "monotonic");
                previous = current.y;
            }

            Assert.That(current.y, Is.EqualTo(4.5f).Within(0.01f));
        }

        [Test]
        public void IsFreeFall_SeesGravity_NotGroundRampsOrSteps()
        {
            const float g = -20f;
            var y0 = 1f;
            var y1 = y0 + 3f * Dt;
            var y2 = y1 + (3f + g * Dt) * Dt;
            Assert.That(CharacterAnimationMath.IsFreeFall(y0, y1, y2, TickRate, g), Is.True, "parabola");
            Assert.That(CharacterAnimationMath.IsFreeFall(0f, 0f, 0f, TickRate, g), Is.False, "flat");
            Assert.That(CharacterAnimationMath.IsFreeFall(0f, 0.1f, 0.2f, TickRate, g), Is.False, "ramp");
            Assert.That(CharacterAnimationMath.IsFreeFall(0f, 0.3f, 0.3f, TickRate, g), Is.False, "step up");
            Assert.That(CharacterAnimationMath.IsFreeFall(0f, 0f, 0f, TickRate, 0f), Is.False, "no gravity");
            var half = y1 + (3f + 0.5f * g * Dt) * Dt; // half of gravity: outside the tolerance
            Assert.That(CharacterAnimationMath.IsFreeFall(y0, y1, half, TickRate, g), Is.False, "half gravity");
        }

        [Test]
        public void SampleRemote_WalkingGivesTheWalkVelocity_OnTheGround()
        {
            var poses = new PoseBuffer();
            var yaw = 30f;
            var step = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward * (4.5f * Dt);
            for (uint t = 100; t < 110; t++)
            {
                poses.Add(t, PoseQuantization.Quantize(step * (t - 100)), yaw);
            }

            Assert.That(CharacterAnimationMath.SampleRemote(poses, new ViewTime(105, 0.4f), TickRate, -20f, 12f,
                out var velocity, out var airborne), Is.True);
            Assert.That(airborne, Is.EqualTo(AirborneEstimate.Grounded));
            var local = CharacterAnimationMath.LocalPlanarVelocity(velocity, yaw);
            Assert.That(local.y, Is.EqualTo(4.5f).Within(0.25f), "1/128 m per tick = 0.23 m/s resolution");
            Assert.That(local.x, Is.EqualTo(0f).Within(0.25f));
        }

        /// <summary>The real simulation on flat ground, quantized like the broadcast: walking forward, jump on tick 20.</summary>
        private static PoseBuffer JumpPoses(out uint firstAir, out uint landed, params uint[] lost)
        {
            var settings = PlayerMotorSettings.Default;
            var state = new MotorState { Grounded = true };
            var poses = new PoseBuffer(64);
            var grounded = new Dictionary<uint, bool>();
            for (uint t = 0; t < 60; t++)
            {
                var input = new PlayerInput { Move = Vector2.up, Buttons = t == 20 ? PlayerButtons.Jump : PlayerButtons.None };
                state = PlayerMotorSimulation.Step(state, input, Dt, settings, FlatGround.Instance);
                if (!lost.Contains(t))
                {
                    poses.Add(t, PoseQuantization.Quantize(state.Position), 0f);
                }

                grounded[t] = state.Grounded;
            }

            firstAir = grounded.Where(p => !p.Value).Min(p => p.Key);
            var air = firstAir;
            landed = grounded.Where(p => p.Key > air && p.Value).Min(p => p.Key);
            return poses;
        }

        private static AirborneEstimate Estimate(PoseBuffer poses, uint tick, float alpha = 0f)
        {
            CharacterAnimationMath.SampleRemote(poses, new ViewTime(tick, alpha), TickRate, PlayerMotorSettings.Default.Gravity,
                12f, out _, out var airborne);
            return airborne;
        }

        /// <summary>
        /// What a remote view shows: the estimate held while Unknown (as <c>FishNetPredictedMotor</c> does), fed to the
        /// edge detector at 60 fps over view ticks [from, to).
        /// </summary>
        private static List<GroundedEdge> RemoteEdges(PoseBuffer poses, uint from, uint to)
        {
            var detector = new GroundedEdgeDetector { UngroundedDelay = 0.12f, JumpSpeed = 1f };
            var edges = new List<GroundedEdge>();
            var held = false;
            for (var view = (double)from; view < to; view += 0.5d)
            {
                var tick = (uint)view;
                CharacterAnimationMath.SampleRemote(poses, new ViewTime(tick, (float)(view - tick)), TickRate,
                    PlayerMotorSettings.Default.Gravity, 12f, out var velocity, out var airborne);
                if (airborne != AirborneEstimate.Unknown)
                {
                    held = airborne == AirborneEstimate.Airborne;
                }

                var edge = detector.Update(!held, velocity.y, Dt / 2f);
                if (edge != GroundedEdge.None)
                {
                    edges.Add(edge);
                }
            }

            return edges;
        }

        [Test]
        public void SampleRemote_AJumpIsAirborne_FromJustAfterTakeOffToJustBeforeLanding()
        {
            var poses = JumpPoses(out var firstAir, out var landed);
            Assert.That(firstAir, Is.EqualTo(20u));

            for (uint t = 5; t < 56; t++)
            {
                var estimate = Estimate(poses, t);
                if (t < firstAir || t >= landed)
                {
                    Assert.That(estimate, Is.EqualTo(AirborneEstimate.Grounded), $"tick {t} is on the ground");
                }
                else if (t >= firstAir + 1 && t <= landed - 3)
                {
                    Assert.That(estimate, Is.EqualTo(AirborneEstimate.Airborne), $"tick {t} is in the air");
                }
            }

            // Rising right after take-off: the driver turns that into a Jump edge.
            CharacterAnimationMath.SampleRemote(poses, new ViewTime(firstAir + 1, 0.5f), TickRate,
                PlayerMotorSettings.Default.Gravity, 12f, out var rising, out _);
            Assert.That(rising.y, Is.GreaterThan(1f));
            Assert.That(RemoteEdges(poses, 5, 56), Is.EqualTo(new[] { GroundedEdge.Jump, GroundedEdge.Land }));
        }

        [Test]
        public void SampleRemote_LostStatesMidAir_AreUnknown_NeverAMidAirLanding()
        {
            // Review finding: two lost states in a row used to report "grounded" in mid-air (Land, then Jump again).
            // Losses after the take-off was seen (states 25+) and before the last airborne windows; an estimate up to a
            // tick earlier than without losses at the very end is a slightly early landing, not a mid-air one.
            for (uint lost = 25; lost <= 31; lost++)
            {
                var poses = JumpPoses(out var firstAir, out var landed, lost, lost + 1);
                for (uint t = firstAir + 1; t <= landed - 4; t++)
                {
                    Assert.That(Estimate(poses, t), Is.Not.EqualTo(AirborneEstimate.Grounded), $"lost {lost}-{lost + 1}, tick {t}");
                }

                Assert.That(RemoteEdges(poses, 5, 56), Is.EqualTo(new[] { GroundedEdge.Jump, GroundedEdge.Land }),
                    $"lost {lost}-{lost + 1}");
            }

            // A stall: the newest states have not arrived. Unknown, not grounded.
            var stalled = JumpPoses(out _, out _, 31, 32, 33, 34, 35, 36, 37, 38, 39);
            Assert.That(Estimate(stalled, 30), Is.Not.EqualTo(AirborneEstimate.Grounded));
        }

        [Test]
        public void SampleRemote_RampCrests_AreNeverAirborne()
        {
            // Review finding: the crest of a ramp (rising, then flat) is one kink in the height curve; with a single
            // window it looked like gravity at sprint speed on the grey-box ramps (14 degrees) and played a jump.
            foreach (var speed in new[] { 1.5f, 3f, 4.5f, 7f })
            foreach (var slope in new[] { 5f, 10f, 14.04f, 20f, 25f, 30f, 35f, 40f, 45f })
            foreach (var crestOffset in new[] { 0f, 0.25f, 0.5f, 0.75f })
            foreach (var down in new[] { false, true })
            foreach (var baseHeight in new[] { 0f, 0.0021f, 0.0039f, 0.0057f })
            {
                var climb = speed * Mathf.Tan(slope * Mathf.Deg2Rad); // m/s
                var crest = 20f + crestOffset;
                var poses = new PoseBuffer(64);
                for (uint t = 0; t < 45; t++)
                {
                    // Up: rise until the crest, then flat. Down: flat until the crest, then descend.
                    var y = down ? -climb * Mathf.Max(0f, t - crest) / TickRate : -climb * Mathf.Max(0f, crest - t) / TickRate;
                    poses.Add(t, PoseQuantization.Quantize(new Vector3(0f, baseHeight + 10f + y, speed * t / TickRate)), 0f);
                }

                for (uint t = 6; t < 41; t++)
                {
                    Assert.That(Estimate(poses, t), Is.Not.EqualTo(AirborneEstimate.Airborne),
                        $"{(down ? "down" : "up")} {slope} deg at {speed} m/s, crest {crest}, base {baseHeight}, tick {t}");
                }

                Assert.That(RemoteEdges(poses, 6, 41), Is.Empty,
                    $"{(down ? "down" : "up")} {slope} deg at {speed} m/s, crest {crest}, base {baseHeight}");
            }
        }

        [Test]
        public void RemoteEstimateLimits_HoldForTheDefaultMovement()
        {
            var g = Mathf.Abs(PlayerMotorSettings.Default.Gravity);
            var noise = CharacterAnimationMath.QuantizationNoise(TickRate);
            var tolerance = CharacterAnimationMath.FreeFallTolerance * g;
            Assert.That(tolerance, Is.GreaterThan(noise), "a real parabola always passes");
            Assert.That(tolerance + noise, Is.LessThan(g / 2f), "four windows in a row are kink-proof");

            // The take-off rule needs a jump that rises faster than the kink bound over its first two ticks.
            var settings = PlayerMotorSettings.Default;
            var firstTwoTicks = settings.JumpSpeed + settings.Gravity * Dt * 1.5f;
            Assert.That(CharacterAnimationMath.TakeOffSpeed(TickRate, settings.Gravity), Is.LessThan(firstTwoTicks - 0.3f));
        }

        [Test]
        public void SampleRemote_FastFallIsAirborne_AndEmptyBufferFails()
        {
            var poses = new PoseBuffer();
            for (uint t = 0; t < 5; t++)
            {
                poses.Add(t, new Vector3(0f, 100f - 40f * Dt * t, 0f), 0f); // terminal speed: no acceleration
            }

            CharacterAnimationMath.SampleRemote(poses, new ViewTime(3, 0f), TickRate, -20f, 12f, out var v, out var airborne);
            Assert.That(airborne, Is.EqualTo(AirborneEstimate.Airborne));
            Assert.That(v.y, Is.EqualTo(-40f).Within(0.5f));
            Assert.That(CharacterAnimationMath.SampleRemote(new PoseBuffer(), new ViewTime(3, 0f), TickRate, -20f, 12f,
                out _, out _), Is.False);
        }

        [Test]
        public void GroundedEdges_JumpAtOnce_FallAfterTheDelay_LandOnce()
        {
            var d = new GroundedEdgeDetector { UngroundedDelay = 0.12f, JumpSpeed = 1f };
            Assert.That(d.Update(true, 0f, Dt), Is.EqualTo(GroundedEdge.None));
            Assert.That(d.Update(false, 5.5f, Dt), Is.EqualTo(GroundedEdge.Jump));
            Assert.That(d.Grounded, Is.False);
            Assert.That(d.Update(false, 2f, Dt), Is.EqualTo(GroundedEdge.None));
            Assert.That(d.Update(true, 0f, Dt), Is.EqualTo(GroundedEdge.Land));
            Assert.That(d.Update(true, 0f, Dt), Is.EqualTo(GroundedEdge.None));

            // A short ungrounded spell going down (a step): ignored, no Land afterwards.
            Assert.That(d.Update(false, -2f, Dt), Is.EqualTo(GroundedEdge.None));
            Assert.That(d.Update(false, -2.6f, Dt), Is.EqualTo(GroundedEdge.None));
            Assert.That(d.Update(true, 0f, Dt), Is.EqualTo(GroundedEdge.None));
            Assert.That(d.Grounded, Is.True);

            // Walking off a ledge: Fall after the delay, then Land.
            var edges = new List<GroundedEdge>();
            for (var i = 0; i < 10; i++)
            {
                edges.Add(d.Update(false, -2f - i, Dt));
            }

            Assert.That(edges.Count(e => e == GroundedEdge.Fall), Is.EqualTo(1));
            Assert.That(edges.IndexOf(GroundedEdge.Fall), Is.EqualTo(3), "0.12 s at 30 Hz");
            Assert.That(d.Update(true, 0f, Dt), Is.EqualTo(GroundedEdge.Land));
        }

        [Test]
        public void ParameterNames_AreTheStableSet()
        {
            Assert.That(CharacterAnimatorParameters.All, Is.EquivalentTo(new[]
                { "MoveX", "MoveZ", "Speed", "Grounded", "Jump", "Land", "Posture", "AimPitch" }));
        }

        [Test]
        public void Generator_EmptyClipSet_StillHasEveryParameterAndState()
        {
            var controller = new AnimatorController();
            var clips = ScriptableObject.CreateInstance<CharacterAnimationClipSet>();
            try
            {
                CharacterAnimatorGenerator.Populate(controller, clips, PlayerMotorSettings.Default);
                var names = controller.parameters.Select(p => p.name).ToArray();
                Assert.That(names, Is.EquivalentTo(CharacterAnimatorParameters.All));
                Assert.That(controller.parameters.First(p => p.name == "Grounded").defaultBool, Is.True);
                Assert.That(controller.parameters.First(p => p.name == "Jump").type, Is.EqualTo(AnimatorControllerParameterType.Trigger));

                var machine = controller.layers[0].stateMachine;
                var states = machine.states.Select(s => s.state.name).ToArray();
                Assert.That(states, Is.EquivalentTo(new[] { "Locomotion", "Jump", "Fall", "Land" }));
                Assert.That(machine.defaultState.name, Is.EqualTo("Locomotion"));
                var tree = (BlendTree)machine.defaultState.motion;
                Assert.That(tree.blendType, Is.EqualTo(BlendTreeType.FreeformDirectional2D));
                Assert.That(tree.blendParameter, Is.EqualTo("MoveX"));
                Assert.That(tree.blendParameterY, Is.EqualTo("MoveZ"));
            }
            finally
            {
                Object.DestroyImmediate(clips);
            }
        }

        [Test]
        public void LocomotionPoints_UseTheMovementSpeeds_AndMatchClipSpeed()
        {
            var clips = ScriptableObject.CreateInstance<CharacterAnimationClipSet>();
            var made = new List<AnimationClip>();
            AnimationClip Clip(string name)
            {
                var c = new AnimationClip { name = name };
                made.Add(c);
                return c;
            }

            try
            {
                clips.Idle = Clip("idle");
                clips.Run.Forward = Clip("run_f");
                clips.Run.Right = Clip("run_r");
                clips.Run.BackLeft = Clip("run_bl");
                clips.Run.NaturalSpeed = 3f;
                clips.Walk.Forward = Clip("walk_f");
                clips.Walk.NaturalSpeed = 1.4f;
                clips.SprintForward = Clip("sprint");
                clips.SprintNaturalSpeed = 7f;

                var motor = PlayerMotorSettings.Default; // walk 4.5, sprint 7
                var points = CharacterAnimatorGenerator.LocomotionPoints(clips, motor);
                Point(points, "idle", Vector2.zero, 1f);
                Point(points, "walk_f", new Vector2(0f, 1.4f), 1f);
                Point(points, "run_f", new Vector2(0f, 4.5f), 1.5f);
                Point(points, "run_r", new Vector2(4.5f, 0f), 1.5f);
                Point(points, "run_bl", new Vector2(-1f, -1f).normalized * 4.5f, 1.5f);
                Point(points, "sprint", new Vector2(0f, 7f), 1f);
                Assert.That(points.Count, Is.EqualTo(6), "missing clips are left out");

                clips.MatchClipSpeed = false;
                Assert.That(CharacterAnimatorGenerator.LocomotionPoints(clips, motor).All(p => p.TimeScale == 1f));
                Assert.That(CharacterAnimatorGenerator.TimeScale(4.5f, 1f, true), Is.EqualTo(CharacterAnimatorGenerator.MaxTimeScale));
                Assert.That(CharacterAnimatorGenerator.TimeScale(1f, 7f, true), Is.EqualTo(CharacterAnimatorGenerator.MinTimeScale));
                Assert.That(CharacterAnimatorGenerator.TimeScale(4.5f, 0f, true), Is.EqualTo(1f), "unknown natural speed");
            }
            finally
            {
                foreach (var c in made)
                {
                    Object.DestroyImmediate(c);
                }

                Object.DestroyImmediate(clips);
            }
        }

        private static void Point(List<CharacterAnimatorGenerator.Point> points, string clip, Vector2 position, float timeScale)
        {
            var p = points.Single(x => x.Clip.name == clip);
            Assert.That(Vector2.Distance(p.Position, position), Is.LessThan(1e-4f), clip);
            Assert.That(p.TimeScale, Is.EqualTo(timeScale).Within(1e-4f), clip);
        }
    }
}
