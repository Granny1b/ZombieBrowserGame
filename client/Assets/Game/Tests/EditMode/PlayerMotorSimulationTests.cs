using System.Linq;
using Game.Net;
using Game.Player;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>The shared movement rules: prediction only works if they are deterministic and behave as tuned.</summary>
    public sealed class PlayerMotorSimulationTests
    {
        private const float Dt = NetworkTimings.ServerTickInterval;
        private static readonly PlayerMotorSettings Settings = PlayerMotorSettings.Default;

        private static MotorState Grounded(Vector3 position, float yaw = 0f) =>
            new MotorState { Position = position, Yaw = yaw, Grounded = true };

        /// <summary>A spawned player (full stamina) standing on the ground.</summary>
        private static MotorState Fresh(Vector3 position = default, float yaw = 0f)
        {
            var state = PlayerMotorSimulation.Spawn(position, yaw, Settings);
            state.Grounded = true;
            return state;
        }

        /// <summary>Distance covered in <paramref name="ticks"/> ticks from rest towards <paramref name="speed"/> at the default acceleration.</summary>
        private static float DistanceFromRest(float speed, int ticks)
        {
            var step = Settings.RunSpeed / Settings.AccelerationTime * Dt;
            float v = 0f, distance = 0f;
            for (var i = 0; i < ticks; i++)
            {
                v = Mathf.Min(speed, v + step);
                distance += v * Dt;
            }

            return distance;
        }

        private static MotorState Run(MotorState state, PlayerInput input, int ticks)
        {
            for (var i = 0; i < ticks; i++)
            {
                state = PlayerMotorSimulation.Step(state, input, Dt);
            }

            return state;
        }

        [Test]
        public void SameInputs_GiveBitIdenticalStates()
        {
            // A long, varied input sequence, simulated twice (like server and client): no drift at all. Every input
            // field varies over more than its valid range: every 16-bit button pattern (unknown bits included), moves
            // longer than 1, pitch beyond the limits and sometimes NaN, and requested postures beyond the defined ones.
            // Each 1000-tick cycle has three blocks: anything for 300 ticks (the random jumps keep stamina near 0), rest
            // for 300 (no Jump or Sprint: stamina regenerates to full), then Sprint held forward for 400 with sideways
            // noise, a few jumps and rare aim taps, so the stamina rules are exercised too: drain to exhaustion, the
            // regen delay, regen, and bursts restarted at the threshold. Step S8: the body has a 1.3 m ceiling over
            // diagonal stripes (half of the ground, 1 m wide), so crouching, standing up and stand-ups refused under the ceiling all happen
            // (the sprint block requests Stand; under a ceiling Sprint cannot stand a crouched player up).
            // Step S12: a field of level boxes (thin walls of 0.45-1.5 m both ways, deep 1 m boxes) around the walk, and a
            // fourth block per cycle (300 ticks) that runs forward with a slowly drifting yaw (turned back towards the
            // middle beyond 15 m), presses Jump on every other tick with an obstacle ahead (a third body probes, so the
            // simulated bodies' counters stay untouched) and rarely elsewhere: it vaults over and onto obstacles, jumps at
            // ones too high or too low, and states mid-vault meet the noise of every other field (which a vault
            // ignores). The ceiling covers the ground only (feet below 0.3 m), not the box tops.
            MotorState a = Fresh(new Vector3(3f, 0f, -2f)), b = a;
            var random = new System.Random(1234);
            bool Stripes(Vector3 feet) => feet.y < 0.3f && Mathf.Repeat(feet.x + feet.z, 2f) < 1f; // dense: wherever the walk wanders
            var bodyA = ObstacleField(new FakeCeilingBody { IsUnderCeiling = Stripes });
            var bodyB = ObstacleField(new FakeCeilingBody { IsUnderCeiling = Stripes });
            var probe = ObstacleField(new FakeCeilingBody { IsUnderCeiling = Stripes });
            int pitches = 0, sprints = 0, exhaustions = 0, regens = 0, restarts = 0, crouched = 0, postureChanges = 0;
            int vaults = 0, mantles = 0, vaultTicks = 0;
            var driftYaw = 0f;
            long reconcileBytes = 0;
            for (var tick = 0; tick < 3900; tick++)
            {
                var phase = tick % 1300;
                var block = phase < 300 ? 0 : phase < 600 ? 1 : phase < 1000 ? 2 : 3;
                var anyButtons = (PlayerButtons)random.Next(0, 0x10000);
                if (block == 3)
                {
                    var flat = new Vector2(a.Position.x, a.Position.z);
                    driftYaw = flat.magnitude > 15f
                        ? Mathf.Atan2(-flat.x, -flat.y) * Mathf.Rad2Deg + (float)random.NextDouble() * 40f - 20f
                        : driftYaw + (float)random.NextDouble() * 30f - 15f;
                }

                var obstacleAhead = block == 3 &&
                    PlayerMotorSimulation.CheckVault(probe, a.Position, driftYaw, Settings, out _) != VaultCheck.NoObstacle;
                var input = block == 3 ? new PlayerInput
                {
                    Move = new Vector2((float)random.NextDouble() * 0.4f - 0.2f, 0.6f + (float)random.NextDouble() * 0.4f),
                    Yaw = driftYaw,
                    Pitch = random.Next(0, 20) == 0 ? float.NaN : (float)random.NextDouble() * 400f - 200f,
                    Buttons = (random.Next(0, obstacleAhead ? 2 : 30) == 0 ? PlayerButtons.Jump : PlayerButtons.None) |
                              (random.Next(0, 3) == 0 ? PlayerButtons.Sprint : PlayerButtons.None) |
                              (random.Next(0, 50) == 0 ? PlayerButtons.Aim : PlayerButtons.None) |
                              (random.Next(0, 20) == 0 ? PlayerButtons.Trigger : PlayerButtons.None),
                    RequestedPosture = Posture.Stand,
                } : new PlayerInput
                {
                    Move = block == 2
                        ? new Vector2((float)random.NextDouble() * 0.6f - 0.3f, 0.55f + (float)random.NextDouble() * 0.7f)
                        : new Vector2((float)random.NextDouble() * 3f - 1.5f, (float)random.NextDouble() * 3f - 1.5f),
                    Yaw = (float)random.NextDouble() * 720f - 360f,
                    Pitch = random.Next(0, 20) == 0 ? float.NaN : (float)random.NextDouble() * 400f - 200f,
                    Buttons = block == 0 ? anyButtons
                        : block == 1 ? anyButtons & ~(PlayerButtons.Jump | PlayerButtons.Sprint)
                        : PlayerButtons.Sprint | (random.Next(0, 100) == 0 ? PlayerButtons.Jump : PlayerButtons.None) |
                          (random.Next(0, 300) == 0 ? PlayerButtons.Aim : PlayerButtons.None),
                    RequestedPosture = block == 2 ? Posture.Stand : (Posture)random.Next(0, 5),
                };
                var before = a;
                a = PlayerMotorSimulation.Step(a, input, Dt, Settings, bodyA);
                // Step S13: b is the owner, reset every tick to the state as the reconcile carries it (MotorStateCodec).
                b = PlayerMotorSimulation.Step(MotorStateCodecTests.RoundTrip(b), input, Dt, Settings, bodyB);
                AssertBitIdentical(b, a, $"tick {tick}");
                MotorStateCodecTests.AssertBitwise(MotorStateCodecTests.RoundTrip(a), a, $"tick {tick}: reconcile round trip");
                reconcileBytes += MotorStateCodec.Size(a);
                Assert.That(bodyA.Height, Is.EqualTo(Settings.Capsule(a.Posture).Height), $"tick {tick}: the body has the posture's capsule");
                if (a.Posture == Posture.Crouch) crouched++;
                if (a.Posture != before.Posture) postureChanges++;
                Assert.That(a.Pitch, Is.InRange(-60f, 70f), $"tick {tick}");
                Assert.That((int)a.Stamina, Is.InRange(0, Settings.StaminaMax), $"tick {tick}");
                if (a.Pitch > -60f && a.Pitch < 70f) pitches++;
                if (a.Sprinting) sprints++;
                if (before.Sprinting && before.Stamina > 0 && a.Stamina == 0) exhaustions++;
                if (before.VaultTicksLeft == 0 && a.VaultTicksLeft > 0)
                {
                    vaults++;
                    if (a.VaultEnd.y > before.Position.y + 0.4f) mantles++;
                }

                if (PlayerMotorSimulation.IsVaultTick(before, a)) vaultTicks++;
                if (a.Stamina > before.Stamina) regens++;
                if (a.Sprinting && !before.Sprinting && before.Stamina < Settings.StaminaMax) restarts++;
            }

            TestContext.WriteLine($"pitches {pitches} sprints {sprints} exhaustions {exhaustions} regens {regens} restarts {restarts} crouched {crouched} postureChanges {postureChanges} allowed {bodyA.StandUpChecks - bodyA.BlockedStandUps}");
            Assert.That(pitches, Is.GreaterThan(100), "the pitch range was exercised, not only clamped");
            Assert.That(sprints, Is.GreaterThan(300), "sprinted");
            Assert.That(exhaustions, Is.GreaterThan(2), "sprinted to exhaustion");
            Assert.That(regens, Is.GreaterThan(300), "regenerated");
            Assert.That(restarts, Is.GreaterThan(2), "restarted a sprint with less than full stamina");
            Assert.That(crouched, Is.GreaterThan(100), "crouched"); // random requests: mostly in the rest block (Sprint stands up)
            Assert.That(postureChanges, Is.GreaterThan(100), "crouched and stood up");
            Assert.That(bodyA.BlockedStandUps, Is.GreaterThan(20), "stand-ups were refused under the ceiling");
            Assert.That(bodyA.StandUpChecks - bodyA.BlockedStandUps, Is.GreaterThan(20), "stand-ups were allowed");
            TestContext.WriteLine($"vaults {vaults}, mantles {mantles}, vault ticks {vaultTicks}, blocked stand-ups {bodyA.BlockedStandUps}");
            TestContext.WriteLine($"reconcile mean {reconcileBytes / 3900.0:0.00} B (MotorStateCodec; {MotorStateCodec.AutoSerializedBytes} B auto-serialized)");
            Assert.That(vaults, Is.GreaterThanOrEqualTo(6), "vaulted"); // 9 at the time of writing
            Assert.That(mantles, Is.GreaterThan(0), "mantled onto a deep box");
            Assert.That(vaults - mantles, Is.GreaterThan(0), "vaulted over a thin wall");
            Assert.That(vaultTicks, Is.GreaterThanOrEqualTo(6 * PlayerMotorSimulation.VaultDuration(Settings)), "whole vaults ran");
        }

        /// <summary>
        /// Step S12: level boxes on a 2.5 m grid over +-20 m: thin walls (0.3 m deep, 1.6 m wide, along x or z) of 0.45,
        /// 0.5, 0.8, 1.0, 1.2 and 1.5 m, and deep 1 m boxes (1.4 m square). Grounded feet rest 2 cm above the ground
        /// (<see cref="FakeCeilingBody.RestHeight"/>, like a CharacterController's skin), so the vaults measure from the
        /// ground under them and start from floating feet (review round 4).
        /// </summary>
        private static FakeCeilingBody ObstacleField(FakeCeilingBody body)
        {
            body.RestHeight = 0.02f;
            var heights = new[] { 0.45f, 0.5f, 0.8f, 1.0f, 1.2f, 1.5f };
            var i = 0;
            for (var x = -20f; x <= 20f; x += 2.5f)
            {
                for (var z = -20f; z <= 20f; z += 2.5f, i++)
                {
                    var centre = new Vector3(x + 1.25f, 0f, z + 1.25f);
                    if (i % 7 == 3)
                    {
                        body.AddBox(centre, new Vector3(1.4f, 1f, 1.4f));
                    }
                    else
                    {
                        var h = heights[i % heights.Length];
                        body.AddBox(centre, i % 2 == 0 ? new Vector3(1.6f, h, 0.3f) : new Vector3(0.3f, h, 1.6f));
                    }
                }
            }

            return body;
        }

        [Test]
        public void ReplayFromAReconciledState_ReproducesTheStates()
        {
            // What prediction relies on: everything a step depends on is in MotorState (velocity, stamina, regen delay),
            // so replaying the same inputs from a state the server sent reproduces every later state bit for bit.
            // Step S8: with crouch spells (Sprint and Jump released, so they do not stand the player up) and a ceiling
            // over every other 2 m of z, some reconciled states are crouched, some under the ceiling with a stand-up
            // pending; the replay must take the same capsule and the same stand-up decisions.
            var random = new System.Random(99);
            var inputs = new PlayerInput[400];
            for (var i = 0; i < inputs.Length; i++)
            {
                var crouchSpell = (i / 40) % 2 == 1;
                inputs[i] = new PlayerInput
                {
                    Move = new Vector2((float)random.NextDouble() * 0.6f - 0.3f, (float)random.NextDouble() * 2f - 0.6f),
                    Yaw = (float)random.NextDouble() * 20f,
                    Buttons = (random.Next(0, 4) != 0 && !crouchSpell ? PlayerButtons.Sprint : PlayerButtons.None) |
                              (random.Next(0, 8) == 0 && !crouchSpell ? PlayerButtons.Jump : PlayerButtons.None) |
                              (random.Next(0, 10) == 0 ? PlayerButtons.Walk : PlayerButtons.None),
                    RequestedPosture = crouchSpell ? Posture.Crouch : Posture.Stand,
                };
            }

            // Step S12: 1 m walls across the way every 4 m (near faces at z = 4k + 2.9: the spot in front of one, its top
            // and the landing are outside the ceiling stripes), so the walk runs into them and the Jump presses vault
            // over them; some reconciled states are mid-vault.
            var body = new FakeCeilingBody { IsUnderCeiling = feet => Mathf.Repeat(feet.z, 4f) < 2f };
            for (var k = 0; k < 40; k++)
            {
                body.AddBox(new Vector3(0f, 0f, 4f * k + 3.05f), new Vector3(100f, 1f, 0.3f));
            }

            var states = new MotorState[inputs.Length + 1];
            states[0] = Fresh();
            for (var i = 0; i < inputs.Length; i++)
            {
                states[i + 1] = PlayerMotorSimulation.Step(states[i], inputs[i], Dt, Settings, body);
            }

            Assert.That(states.Skip(41).Take(39).Any(s => s.Posture == Posture.Crouch), Is.True, "the first crouch spell crouched");
            Assert.That(body.BlockedStandUps, Is.GreaterThan(0), "a stand-up was refused under the ceiling");
            var midVault = new System.Collections.Generic.List<int>();
            for (var i = 1; i < states.Length && midVault.Count < 4; i++)
            {
                if (states[i].VaultTicksLeft > 1 && states[i].VaultTicksLeft < PlayerMotorSimulation.VaultDuration(Settings) - 1)
                {
                    midVault.Add(i);
                    i += PlayerMotorSimulation.VaultDuration(Settings); // the next vault
                }
            }

            TestContext.WriteLine($"mid-vault reconciled states at {string.Join(", ", midVault)}");
            Assert.That(midVault.Count, Is.GreaterThanOrEqualTo(2), "vaulted over the walls; some reconciled states are mid-vault");

            foreach (var reconciled in new[] { 37, 55, 150, 211, 333 }.Concat(midVault))
            {
                var replay = MotorStateCodecTests.RoundTrip(states[reconciled]); // as the reconcile carries it (step S13)
                MotorStateCodecTests.AssertBitwise(replay, states[reconciled], $"reconcile {reconciled}");
                for (var i = reconciled; i < inputs.Length; i++)
                {
                    replay = PlayerMotorSimulation.Step(replay, inputs[i], Dt, Settings, body);
                    AssertBitIdentical(replay, states[i + 1], $"replay from {reconciled}, tick {i}");
                }
            }
        }

        internal static void AssertBitIdentical(in MotorState actual, in MotorState expected, string at)
        {
            Assert.That(actual.Position, Is.EqualTo(expected.Position).Using(BitwiseVector3.Comparer), at);
            Assert.That(actual.Yaw, Is.EqualTo(expected.Yaw), at);
            Assert.That(actual.VerticalVelocity, Is.EqualTo(expected.VerticalVelocity), at);
            Assert.That(actual.Grounded, Is.EqualTo(expected.Grounded), at);
            Assert.That(actual.HorizontalVelocity.x.Equals(expected.HorizontalVelocity.x) &&
                        actual.HorizontalVelocity.y.Equals(expected.HorizontalVelocity.y), Is.True,
                $"{at}: velocity {actual.HorizontalVelocity} vs {expected.HorizontalVelocity}");
            Assert.That(actual.Pitch, Is.EqualTo(expected.Pitch), at);
            Assert.That(actual.Posture, Is.EqualTo(expected.Posture), at);
            Assert.That(actual.PostureTicks, Is.EqualTo(expected.PostureTicks), at);
            Assert.That(actual.Aiming, Is.EqualTo(expected.Aiming), at);
            Assert.That(actual.Sprinting, Is.EqualTo(expected.Sprinting), at);
            Assert.That(actual.Stamina, Is.EqualTo(expected.Stamina), at);
            Assert.That(actual.RegenDelayTicks, Is.EqualTo(expected.RegenDelayTicks), at);
            Assert.That(actual.VaultTicksLeft, Is.EqualTo(expected.VaultTicksLeft), at);
            Assert.That(actual.VaultStart, Is.EqualTo(expected.VaultStart).Using(BitwiseVector3.Comparer), at);
            Assert.That(actual.VaultEnd, Is.EqualTo(expected.VaultEnd).Using(BitwiseVector3.Comparer), at);
            Assert.That(actual.VaultArcHeight, Is.EqualTo(expected.VaultArcHeight), at);
            Assert.That(actual.VaultRise, Is.EqualTo(expected.VaultRise), at);
            Assert.That(actual.Armed, Is.EqualTo(expected.Armed), at);
            Assert.That(actual.Weapon, Is.EqualTo(expected.Weapon), $"{at}: weapon"); // every field (WeaponState.Equals)
        }

        [Test]
        public void RunForward_AcceleratesToRunSpeed_AlongFacing()
        {
            var end = Run(Grounded(Vector3.zero), new PlayerInput { Move = Vector2.up }, NetworkTimings.ServerTickRate);
            Assert.That(end.Position.z, Is.EqualTo(DistanceFromRest(Settings.RunSpeed, 30)).Within(1e-3f));
            Assert.That(end.HorizontalVelocity.y, Is.EqualTo(Settings.RunSpeed).Within(1e-4f));
            Assert.That(end.Position.x, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(end.Position.y, Is.EqualTo(0f));
            Assert.That(end.Grounded, Is.True);
        }

        [Test]
        public void Yaw90_ForwardIsPlusX()
        {
            var end = Run(Grounded(Vector3.zero), new PlayerInput { Move = Vector2.up, Yaw = 90f }, NetworkTimings.ServerTickRate);
            Assert.That(end.Position.x, Is.EqualTo(DistanceFromRest(Settings.RunSpeed, 30)).Within(1e-3f));
            Assert.That(end.Position.z, Is.EqualTo(0f).Within(1e-3f));
            Assert.That(end.HorizontalVelocity.x, Is.EqualTo(Settings.RunSpeed).Within(1e-4f));
            Assert.That(end.Yaw, Is.EqualTo(90f));
        }

        [Test]
        public void Acceleration_FollowsTheConfiguredRamp_UpAndDown()
        {
            // 0.12 s to run speed: 4.5 / 0.12 = 37.5 m/s^2, 1.25 m/s per tick, so 1.25, 2.5, 3.75, then capped at 4.5.
            var perTick = Settings.RunSpeed / Settings.AccelerationTime * Dt;
            Assert.That(perTick, Is.EqualTo(1.25f).Within(1e-4f));
            var run = new PlayerInput { Move = Vector2.up };
            var state = Grounded(Vector3.zero);
            foreach (var expected in new[] { 1.25f, 2.5f, 3.75f, 4.5f, 4.5f })
            {
                state = PlayerMotorSimulation.Step(state, run, Dt);
                Assert.That(state.HorizontalVelocity.y, Is.EqualTo(expected).Within(1e-4f));
                Assert.That(state.HorizontalVelocity.x, Is.EqualTo(0f));
            }

            // Released: 0.12 s back to standing, at the same rate.
            foreach (var expected in new[] { 3.25f, 2f, 0.75f, 0f, 0f })
            {
                state = PlayerMotorSimulation.Step(state, default, Dt);
                Assert.That(state.HorizontalVelocity.y, Is.EqualTo(expected).Within(1e-4f));
            }

            Assert.That(state.HorizontalVelocity, Is.EqualTo(Vector2.zero), "stops exactly");

            // Sprint from rest: the same rate up to 7 m/s (6 ticks).
            state = Fresh();
            var sprint = new PlayerInput { Move = Vector2.up, Buttons = PlayerButtons.Sprint };
            foreach (var expected in new[] { 1.25f, 2.5f, 3.75f, 5f, 6.25f, 7f, 7f })
            {
                state = PlayerMotorSimulation.Step(state, sprint, Dt);
                Assert.That(state.HorizontalVelocity.y, Is.EqualTo(expected).Within(1e-4f));
                Assert.That(state.Sprinting, Is.True);
            }

            // Instant when the times are 0 (the Phase 1 behaviour).
            var instant = Settings;
            instant.AccelerationTime = 0f;
            instant.DecelerationTime = 0f;
            state = PlayerMotorSimulation.Step(Grounded(Vector3.zero), run, Dt, instant, FlatGround.Instance);
            Assert.That(state.HorizontalVelocity.y, Is.EqualTo(Settings.RunSpeed));
            state = PlayerMotorSimulation.Step(state, default, Dt, instant, FlatGround.Instance);
            Assert.That(state.HorizontalVelocity, Is.EqualTo(Vector2.zero));
        }

        [Test]
        public void Turning_SwingsTheVelocityOver_NoFasterThanTheAccelerationRate()
        {
            // Running north, then the stick says right (east): the velocity swings over at the acceleration rate.
            var state = Run(Grounded(Vector3.zero), new PlayerInput { Move = Vector2.up }, 10);
            var east = new PlayerInput { Move = Vector2.right };
            var previous = state.HorizontalVelocity;
            for (var i = 0; i < 10; i++)
            {
                state = PlayerMotorSimulation.Step(state, east, Dt);
                Assert.That((state.HorizontalVelocity - previous).magnitude,
                    Is.LessThanOrEqualTo(Settings.RunSpeed / Settings.AccelerationTime * Dt + 1e-4f));
                previous = state.HorizontalVelocity;
            }

            Assert.That(state.HorizontalVelocity.x, Is.EqualTo(Settings.RunSpeed * Settings.BackStrafeMultiplier).Within(1e-4f));
            Assert.That(state.HorizontalVelocity.y, Is.EqualTo(0f).Within(1e-4f));
        }

        // Steady speed (after 1 s) of each gait with a full stick. Moves are local: x right, y forward.
        [TestCase(0f, 1f, PlayerButtons.None, 4.5f, TestName = "Gait_Run")]
        [TestCase(0f, 1f, PlayerButtons.Walk, 2f, TestName = "Gait_Walk")]
        [TestCase(0f, 1f, PlayerButtons.Aim, 2.7f, TestName = "Gait_RunAiming")]
        [TestCase(0f, 1f, PlayerButtons.Walk | PlayerButtons.Aim, 1.2f, TestName = "Gait_WalkAiming")]
        [TestCase(0f, -1f, PlayerButtons.None, 3.375f, TestName = "Gait_RunBackwards")]
        [TestCase(1f, 0f, PlayerButtons.None, 3.375f, TestName = "Gait_RunSideways")]
        [TestCase(-1f, 0f, PlayerButtons.Walk, 1.5f, TestName = "Gait_WalkSideways")]
        [TestCase(-1f, -1f, PlayerButtons.None, 3.375f, TestName = "Gait_RunBackDiagonal")]
        [TestCase(1f, 1f, PlayerButtons.None, 4.170495f, TestName = "Gait_RunForwardDiagonal")] // 4.5 x lerp(0.75, 1, 0.7071)
        [TestCase(0f, 1f, PlayerButtons.Sprint, 7f, TestName = "Gait_Sprint")]
        [TestCase(0f, 1f, PlayerButtons.Sprint | PlayerButtons.Walk, 7f, TestName = "Gait_SprintBeatsWalk")]
        [TestCase(0f, 1f, PlayerButtons.Sprint | PlayerButtons.Aim, 2.7f, TestName = "Gait_AimStopsSprint")]
        [TestCase(0f, -1f, PlayerButtons.Sprint, 3.375f, TestName = "Gait_NoSprintBackwards")]
        [TestCase(0f, 0.5f, PlayerButtons.None, 2.25f, TestName = "Gait_HalfStickHalfSpeed")]
        public void Gait_SteadySpeed(float x, float y, PlayerButtons buttons, float expected)
        {
            var end = Run(Fresh(), new PlayerInput { Move = new Vector2(x, y), Buttons = buttons }, NetworkTimings.ServerTickRate);
            Assert.That(end.HorizontalVelocity.magnitude, Is.EqualTo(expected).Within(1e-3f));
        }

        [Test]
        public void Crouched_MovesAtMostCrouchSpeed_AndNeverSprints()
        {
            var crouched = Fresh();
            crouched.Posture = Posture.Crouch;
            var run = Run(crouched, new PlayerInput { Move = Vector2.up, RequestedPosture = Posture.Crouch }, 30);
            Assert.That(run.Posture, Is.EqualTo(Posture.Crouch));
            Assert.That(run.HorizontalVelocity.magnitude, Is.EqualTo(Settings.CrouchSpeed).Within(1e-4f));
            var walk = Run(crouched,
                new PlayerInput { Move = Vector2.up, Buttons = PlayerButtons.Walk, RequestedPosture = Posture.Crouch }, 30);
            Assert.That(walk.HorizontalVelocity.magnitude, Is.EqualTo(Settings.WalkSpeed).Within(1e-4f));

            // Sprint held under a ceiling: the stand-up it asks for is refused, so no sprint and no stamina spent.
            var tunnel = new FakeCeilingBody();
            var sprint = crouched;
            for (var i = 0; i < 30; i++)
            {
                sprint = PlayerMotorSimulation.Step(sprint,
                    new PlayerInput { Move = Vector2.up, Buttons = PlayerButtons.Sprint, RequestedPosture = Posture.Crouch },
                    Dt, Settings, tunnel);
            }

            Assert.That(sprint.Posture, Is.EqualTo(Posture.Crouch));
            Assert.That(sprint.Sprinting, Is.False, "no sprint while crouched");
            Assert.That(sprint.Stamina, Is.EqualTo((ushort)Settings.StaminaMax));
            Assert.That(sprint.HorizontalVelocity.magnitude, Is.EqualTo(Settings.CrouchSpeed).Within(1e-4f));
        }

        [Test]
        public void Crouch_GoesDownAlways_StandsUpOnlyWhereTheStandingCapsuleFits()
        {
            // A 1.3 m tunnel over 0 <= x < 10: the 1.2 m crouched capsule fits, the 1.8 m standing one does not.
            var tunnel = new FakeCeilingBody();
            var state = Fresh(new Vector3(5f, 0f, 0f));
            MotorState StepWith(PlayerInput input) => state = PlayerMotorSimulation.Step(state, input, Dt, Settings, tunnel);

            StepWith(new PlayerInput { RequestedPosture = Posture.Crouch });
            Assert.That(state.Posture, Is.EqualTo(Posture.Crouch), "going down is always allowed");
            Assert.That(state.PostureTicks, Is.EqualTo(0));
            Assert.That(tunnel.Height, Is.EqualTo(Settings.CrouchCapsule.Height));

            for (var i = 0; i < 5; i++)
            {
                StepWith(new PlayerInput());
                Assert.That(state.Posture, Is.EqualTo(Posture.Crouch), "under the ceiling the stand-up is refused");
            }

            Assert.That(state.PostureTicks, Is.EqualTo(5));
            Assert.That(tunnel.BlockedStandUps, Is.EqualTo(5));

            // Walk out of the tunnel (+x) still asking to stand: up on the first tick outside.
            var outside = 0;
            for (var i = 0; i < 200 && state.Posture == Posture.Crouch; i++)
            {
                var wasInside = tunnel.IsUnderCeiling(state.Position);
                StepWith(new PlayerInput { Move = Vector2.right });
                if (!wasInside) outside++;
            }

            Assert.That(state.Posture, Is.EqualTo(Posture.Stand));
            Assert.That(outside, Is.EqualTo(1), "stood up on the first tick that started outside the tunnel");
            Assert.That(state.Position.x, Is.GreaterThanOrEqualTo(10f));
            Assert.That(tunnel.Height, Is.EqualTo(Settings.StandCapsule.Height));
            Assert.That(state.PostureTicks, Is.EqualTo(0));
        }

        [Test]
        public void Posture_DoesNotChangeInTheAir()
        {
            var airborne = Fresh(new Vector3(20f, 3f, 0f));
            airborne.Grounded = false;
            var state = PlayerMotorSimulation.Step(airborne, new PlayerInput { RequestedPosture = Posture.Crouch }, Dt);
            Assert.That(state.Posture, Is.EqualTo(Posture.Stand), "no crouch in the air");

            airborne.Posture = Posture.Crouch;
            state = PlayerMotorSimulation.Step(airborne, new PlayerInput(), Dt);
            Assert.That(state.Posture, Is.EqualTo(Posture.Crouch), "no stand-up in the air");

            // Landed: the next grounded tick changes it.
            state = Run(state, new PlayerInput(), 60);
            Assert.That(state.Grounded, Is.True);
            Assert.That(state.Posture, Is.EqualTo(Posture.Stand));
        }

        [Test]
        public void JumpWhileCrouched_StandsUpInstead_OrIsIgnoredUnderACeiling()
        {
            var crouched = Fresh(new Vector3(20f, 0f, 0f));
            crouched.Posture = Posture.Crouch;
            var jump = new PlayerInput { Buttons = PlayerButtons.Jump, RequestedPosture = Posture.Crouch };

            var tunnel = new FakeCeilingBody { IsUnderCeiling = _ => false };
            var outside = PlayerMotorSimulation.Step(crouched, jump, Dt, Settings, tunnel);
            Assert.That(outside.Posture, Is.EqualTo(Posture.Stand), "a jump stands a crouched player up");
            Assert.That(outside.Grounded, Is.True, "but does not jump in the same tick");
            Assert.That(outside.Stamina, Is.EqualTo((ushort)Settings.StaminaMax), "and costs nothing");

            tunnel.IsUnderCeiling = _ => true;
            var inside = PlayerMotorSimulation.Step(crouched, jump, Dt, Settings, tunnel);
            Assert.That(inside.Posture, Is.EqualTo(Posture.Crouch), "under a ceiling the jump is ignored");
            Assert.That(inside.Grounded, Is.True);
            Assert.That(inside.VerticalVelocity, Is.LessThanOrEqualTo(0f));
        }

        [Test]
        public void CrouchToggle_FollowsTheSimulation_SoARefusedJumpLeavesNoHiddenStandUp()
        {
            // The sampler's toggle (PostureToggle) as the owner drives it: Sample, Step, FollowSimulated. Crouch-walk
            // along +x through a tunnel (ceiling over 0 <= x < 10) and press Jump in it: refused, and at the exit the
            // player stays crouched; the next C press stands up (the opposite of what the player sees).
            var body = new FakeCeilingBody();
            var toggle = new PostureToggle();
            var state = Fresh(new Vector3(-1f, 0f, 0f), yaw: 90f);
            MotorState Tick(PlayerButtons buttons, Vector2 move)
            {
                state = PlayerMotorSimulation.Step(state,
                    new PlayerInput { Move = move, Yaw = 90f, Buttons = buttons, RequestedPosture = toggle.Requested }, Dt,
                    Settings, body);
                toggle.FollowSimulated(state.Posture);
                return state;
            }

            Tick(PlayerButtons.None, Vector2.zero);
            toggle.Toggle(); // C
            Assert.That(Tick(PlayerButtons.None, Vector2.zero).Posture, Is.EqualTo(Posture.Crouch));
            Assert.That(toggle.Requested, Is.EqualTo(Posture.Crouch), "a press between ticks is not undone by the old posture");

            while (state.Position.x < 5f)
            {
                Tick(PlayerButtons.None, Vector2.up);
            }

            Assert.That(Tick(PlayerButtons.Jump, Vector2.up).Posture, Is.EqualTo(Posture.Crouch), "refused under the ceiling");
            Assert.That(toggle.Requested, Is.EqualTo(Posture.Crouch), "the refused jump leaves no stand-up request");
            while (state.Position.x < 11f)
            {
                Tick(PlayerButtons.None, Vector2.up);
            }

            Assert.That(Tick(PlayerButtons.None, Vector2.zero).Posture, Is.EqualTo(Posture.Crouch), "still crouched outside");
            toggle.Toggle(); // C: stand up
            Assert.That(Tick(PlayerButtons.None, Vector2.zero).Posture, Is.EqualTo(Posture.Stand));

            // Outside, a crouched Jump stands up and the toggle follows, so the next C crouches again.
            toggle.Toggle();
            Assert.That(Tick(PlayerButtons.None, Vector2.zero).Posture, Is.EqualTo(Posture.Crouch));
            Assert.That(Tick(PlayerButtons.Jump, Vector2.zero).Posture, Is.EqualTo(Posture.Stand));
            Assert.That(toggle.Requested, Is.EqualTo(Posture.Stand), "the toggle follows the stand-up");
            Assert.That(Tick(PlayerButtons.None, Vector2.zero).Posture, Is.EqualTo(Posture.Stand), "and it stays standing");
            toggle.Toggle();
            Assert.That(Tick(PlayerButtons.None, Vector2.zero).Posture, Is.EqualTo(Posture.Crouch));

            // A C press under the ceiling asks to stand up once it fits; a second press cancels it.
            state.Position = new Vector3(2f, 0f, 0f);
            toggle.Toggle();
            Assert.That(Tick(PlayerButtons.None, Vector2.zero).Posture, Is.EqualTo(Posture.Crouch), "does not fit yet");
            Assert.That(toggle.Requested, Is.EqualTo(Posture.Stand));
            toggle.Toggle();
            Assert.That(toggle.Requested, Is.EqualTo(Posture.Crouch), "cancelled");
        }

        [Test]
        public void SprintWhileCrouched_StandsUpAndSprints()
        {
            var crouched = Fresh();
            crouched.Posture = Posture.Crouch;
            var state = PlayerMotorSimulation.Step(crouched,
                new PlayerInput { Move = Vector2.up, Buttons = PlayerButtons.Sprint, RequestedPosture = Posture.Crouch }, Dt);
            Assert.That(state.Posture, Is.EqualTo(Posture.Stand));
            Assert.That(state.Sprinting, Is.True, "sprints from the tick it stood up");

            // Sprint held keeps the player standing even while the request says crouch.
            state = PlayerMotorSimulation.Step(state,
                new PlayerInput { Move = Vector2.up, Buttons = PlayerButtons.Sprint, RequestedPosture = Posture.Crouch }, Dt);
            Assert.That(state.Posture, Is.EqualTo(Posture.Stand));
            state = PlayerMotorSimulation.Step(state, new PlayerInput { Move = Vector2.up, RequestedPosture = Posture.Crouch }, Dt);
            Assert.That(state.Posture, Is.EqualTo(Posture.Crouch), "released: crouches as requested");
        }

        [Test]
        public void Step_GivesTheBodyTheStatesCapsuleFirst_ThenTheNewPostures()
        {
            // A replay after a reconcile, or another player simulated on the same controller, must collide with the
            // state's capsule: Step sets it every tick before deciding the posture.
            var body = new FakeCeilingBody { RecordShapes = true, IsUnderCeiling = _ => false };
            var crouch = new Vector2(Settings.CrouchCapsule.Height, Settings.CrouchCapsule.Radius);
            var stand = new Vector2(Settings.StandCapsule.Height, Settings.StandCapsule.Radius);
            var state = PlayerMotorSimulation.Step(Fresh(), new PlayerInput(), Dt, Settings, body);
            Assert.That(body.Shapes, Is.EqualTo(new[] { stand }));

            body.Shapes.Clear();
            state = PlayerMotorSimulation.Step(state, new PlayerInput { RequestedPosture = Posture.Crouch }, Dt, Settings, body);
            Assert.That(body.Shapes, Is.EqualTo(new[] { stand, crouch }), "the state's capsule, then the new posture's");

            body.Shapes.Clear();
            PlayerMotorSimulation.Step(state, new PlayerInput { RequestedPosture = Posture.Crouch }, Dt, Settings, body);
            Assert.That(body.Shapes, Is.EqualTo(new[] { crouch }));
        }

        [Test]
        public void Crouch_AppliesItsPitchLimits_AndCountsPostureTicks()
        {
            var settings = Settings;
            settings.CrouchPitch = new PitchLimits(-30f, 40f);
            var state = PlayerMotorSimulation.Step(Fresh(), new PlayerInput { Pitch = 65f, RequestedPosture = Posture.Crouch },
                Dt, settings, FlatGround.Instance);
            Assert.That(state.Posture, Is.EqualTo(Posture.Crouch));
            Assert.That(state.Pitch, Is.EqualTo(40f), "the new posture's limits apply in the tick it changes");

            for (var i = 0; i < 300; i++)
            {
                state = PlayerMotorSimulation.Step(state, new PlayerInput { Pitch = -80f, RequestedPosture = Posture.Crouch },
                    Dt, settings, FlatGround.Instance);
            }

            Assert.That(state.Pitch, Is.EqualTo(-30f));
            Assert.That(state.PostureTicks, Is.EqualTo(byte.MaxValue), "saturates");
            state = PlayerMotorSimulation.Step(state, new PlayerInput { Pitch = -80f }, Dt, settings, FlatGround.Instance);
            Assert.That(state.Posture, Is.EqualTo(Posture.Stand));
            Assert.That(state.Pitch, Is.EqualTo(-60f));
            Assert.That(state.PostureTicks, Is.EqualTo(0));
        }

        // Sprint gating with full stamina, on the ground, standing.
        [TestCase(0f, 1f, true, TestName = "Sprint_Forward")]
        [TestCase(0f, 0.51f, true, TestName = "Sprint_JustAboveMinForward")]
        [TestCase(0f, 0.5f, false, TestName = "Sprint_AtMinForward")]
        [TestCase(0.70710677f, 0.70710677f, true, TestName = "Sprint_KeyboardDiagonal45")]
        [TestCase(-1f, 1f, true, TestName = "Sprint_KeyboardDiagonalUnclamped")]
        [TestCase(0.6f, 0.8f, true, TestName = "Sprint_37Degrees")]
        [TestCase(0.8f, 0.6f, false, TestName = "Sprint_53Degrees")]
        [TestCase(1f, 0f, false, TestName = "Sprint_Sideways")]
        [TestCase(0f, -1f, false, TestName = "Sprint_Backwards")]
        [TestCase(0f, 0f, false, TestName = "Sprint_StandingStill")]
        public void Sprint_OnlyMostlyForward(float x, float y, bool expected)
        {
            var state = PlayerMotorSimulation.Step(Fresh(),
                new PlayerInput { Move = new Vector2(x, y), Buttons = PlayerButtons.Sprint }, Dt);
            Assert.That(state.Sprinting, Is.EqualTo(expected));
            Assert.That(state.Stamina, Is.EqualTo((ushort)(Settings.StaminaMax - (expected ? Settings.SprintDrainPerTick : 0))));
        }

        [Test]
        public void Sprint_IsDenied_WhenAimingAirborneCrouchedOrBelowTheRestartThreshold()
        {
            var forward = new PlayerInput { Move = Vector2.up, Buttons = PlayerButtons.Sprint };
            bool Sprints(MotorState from, PlayerInput input) => PlayerMotorSimulation.Step(from, input, Dt).Sprinting;

            Assert.That(Sprints(Fresh(), forward), Is.True);
            var aiming = forward;
            aiming.Buttons |= PlayerButtons.Aim;
            Assert.That(Sprints(Fresh(), aiming), Is.False, "aiming");

            var airborne = Fresh(new Vector3(0f, 3f, 0f));
            airborne.Grounded = false;
            Assert.That(Sprints(airborne, forward), Is.False, "a sprint does not start in the air");

            // Crouched under a ceiling (the stand-up that Sprint asks for is refused). Outside one, Sprint stands up
            // and sprints (SprintWhileCrouched_StandsUpAndSprints).
            var crouched = Fresh(new Vector3(5f, 0f, 0f));
            crouched.Posture = Posture.Crouch;
            Assert.That(PlayerMotorSimulation.Step(crouched, forward, Dt, Settings, new FakeCeilingBody()).Sprinting, Is.False,
                "crouched");

            // Starting needs the restart threshold; a running sprint goes on with less.
            var low = Fresh();
            low.Stamina = (ushort)(Settings.SprintRestartStamina - 1);
            Assert.That(Sprints(low, forward), Is.False, "below the threshold");
            low.Stamina = (ushort)Settings.SprintRestartStamina;
            Assert.That(Sprints(low, forward), Is.True, "at the threshold");
            var running = Fresh();
            running.Stamina = 1;
            running.Sprinting = true;
            Assert.That(Sprints(running, forward), Is.True, "a running sprint uses the last bit");
            running.Stamina = 0;
            Assert.That(Sprints(running, forward), Is.False, "empty");
        }

        [Test]
        public void Stamina_DrainRegenAndHysteresis_TakeExactTickCounts()
        {
            // Defaults: 10000 full, 50 per sprint tick, regen 40 per tick after a 30-tick delay, restart at 2000.
            var timings = PlayerMotorSimulation.Timings(Settings);
            Assert.That(timings.SprintTicksFromFull, Is.EqualTo(200));
            Assert.That(timings.ExhaustedToRestartTicks, Is.EqualTo(30 + 50));
            Assert.That(timings.EmptyToFullTicks, Is.EqualTo(30 + 250));

            // Hold Sprint forward for 1000 ticks and record which ticks sprinted.
            var input = new PlayerInput { Move = Vector2.up, Buttons = PlayerButtons.Sprint };
            var state = Fresh();
            var sprinted = new bool[1000];
            var stamina = new int[1000];
            for (var tick = 0; tick < sprinted.Length; tick++)
            {
                state = PlayerMotorSimulation.Step(state, input, Dt);
                sprinted[tick] = state.Sprinting;
                stamina[tick] = state.Stamina;
            }

            // Full bar: 200 sprint ticks, the last one ends at exactly 0.
            for (var tick = 0; tick < 200; tick++)
            {
                Assert.That(sprinted[tick], Is.True, $"tick {tick}");
                Assert.That(stamina[tick], Is.EqualTo(10000 - 50 * (tick + 1)), $"tick {tick}");
            }

            // Exhausted: 30 ticks of regen delay (stamina stays 0), then 50 ticks of regen up to the threshold, then
            // sprint again, in bursts of 40 ticks (2000 / 50), each followed by the same 80-tick recovery.
            var at = 200;
            for (var burst = 0; burst < 4; burst++)
            {
                for (var i = 0; i < 30; i++, at++)
                {
                    Assert.That(sprinted[at], Is.False, $"delay tick {at}");
                    Assert.That(stamina[at], Is.EqualTo(0), $"delay tick {at}");
                }

                for (var i = 1; i <= 50; i++, at++)
                {
                    Assert.That(sprinted[at], Is.False, $"regen tick {at}");
                    Assert.That(stamina[at], Is.EqualTo(40 * i), $"regen tick {at}");
                }

                for (var i = 1; i <= 40; i++, at++)
                {
                    Assert.That(sprinted[at], Is.True, $"burst tick {at}");
                    Assert.That(stamina[at], Is.EqualTo(2000 - 50 * i), $"burst tick {at}");
                }
            }

            Assert.That(at, Is.EqualTo(200 + 4 * 120));
        }

        [Test]
        public void Stamina_RegenDelayCountsDown_ThenRegeneratesToFull()
        {
            // One sprint tick, then running: the delay restarts at 30 and counts down, then 40 per tick up to full.
            var state = PlayerMotorSimulation.Step(Fresh(), new PlayerInput { Move = Vector2.up, Buttons = PlayerButtons.Sprint }, Dt);
            Assert.That(state.Stamina, Is.EqualTo((ushort)9950));
            Assert.That(state.RegenDelayTicks, Is.EqualTo((byte)30));
            var run = new PlayerInput { Move = Vector2.up };
            for (var i = 29; i >= 0; i--)
            {
                state = PlayerMotorSimulation.Step(state, run, Dt);
                Assert.That(state.RegenDelayTicks, Is.EqualTo((byte)i));
                Assert.That(state.Stamina, Is.EqualTo((ushort)9950));
            }

            state = PlayerMotorSimulation.Step(state, run, Dt);
            Assert.That(state.Stamina, Is.EqualTo((ushort)9990));
            state = PlayerMotorSimulation.Step(state, run, Dt);
            Assert.That(state.Stamina, Is.EqualTo((ushort)10000), "capped at full");

            // From empty (a tick that spent the last stamina): exactly EmptyToFullTicks until full again.
            var empty = Fresh();
            empty.Stamina = 0;
            empty.RegenDelayTicks = (byte)Settings.StaminaRegenDelayTicks;
            var ticks = 0;
            while (empty.Stamina < Settings.StaminaMax && ticks < 1000)
            {
                empty = PlayerMotorSimulation.Step(empty, default, Dt);
                ticks++;
            }

            Assert.That(ticks, Is.EqualTo(PlayerMotorSimulation.Timings(Settings).EmptyToFullTicks));
        }

        [Test]
        public void Jump_CostsStamina_AndIsNeverRefused()
        {
            var state = PlayerMotorSimulation.Step(Fresh(), new PlayerInput { Buttons = PlayerButtons.Jump }, Dt);
            Assert.That(state.Grounded, Is.False);
            Assert.That(state.Stamina, Is.EqualTo((ushort)(Settings.StaminaMax - Settings.JumpStaminaCost)));
            Assert.That(state.RegenDelayTicks, Is.EqualTo((byte)Settings.StaminaRegenDelayTicks));

            // Holding Jump in the air is not another jump: no second cost, the delay counts down.
            state = PlayerMotorSimulation.Step(state, new PlayerInput { Buttons = PlayerButtons.Jump }, Dt);
            Assert.That(state.Stamina, Is.EqualTo((ushort)(Settings.StaminaMax - Settings.JumpStaminaCost)));
            Assert.That(state.RegenDelayTicks, Is.EqualTo((byte)(Settings.StaminaRegenDelayTicks - 1)));

            var tired = Fresh();
            tired.Stamina = 300;
            tired = PlayerMotorSimulation.Step(tired, new PlayerInput { Buttons = PlayerButtons.Jump }, Dt);
            Assert.That(tired.Grounded, Is.False, "jumps anyway");
            Assert.That(tired.Stamina, Is.EqualTo((ushort)0), "stops at 0");
        }

        [Test]
        public void SprintJump_KeepsSprintingInTheAir_AndPaysForBoth()
        {
            var state = Run(Fresh(), new PlayerInput { Move = Vector2.up, Buttons = PlayerButtons.Sprint }, 10);
            Assert.That(state.HorizontalVelocity.y, Is.EqualTo(Settings.SprintSpeed).Within(1e-4f));
            var before = state.Stamina;
            state = PlayerMotorSimulation.Step(state,
                new PlayerInput { Move = Vector2.up, Buttons = PlayerButtons.Sprint | PlayerButtons.Jump }, Dt);
            Assert.That(state.Grounded, Is.False);
            Assert.That(state.Sprinting, Is.True);
            Assert.That(state.Stamina, Is.EqualTo((ushort)(before - Settings.SprintDrainPerTick - Settings.JumpStaminaCost)));
            state = PlayerMotorSimulation.Step(state, new PlayerInput { Move = Vector2.up, Buttons = PlayerButtons.Sprint }, Dt);
            Assert.That(state.Grounded, Is.False);
            Assert.That(state.Sprinting, Is.True, "a sprint that left the ground goes on in the air");
            Assert.That(state.HorizontalVelocity.y, Is.EqualTo(Settings.SprintSpeed).Within(1e-4f));
        }

        [Test]
        public void Spawn_IsAtRest_WithFullStamina()
        {
            var state = PlayerMotorSimulation.Spawn(new Vector3(1f, 2f, 3f), 45f, Settings);
            Assert.That(state.Position, Is.EqualTo(new Vector3(1f, 2f, 3f)));
            Assert.That(state.Yaw, Is.EqualTo(45f));
            Assert.That(state.Stamina, Is.EqualTo((ushort)Settings.StaminaMax));
            Assert.That(state.RegenDelayTicks, Is.EqualTo((byte)0));
            Assert.That(state.HorizontalVelocity, Is.EqualTo(Vector2.zero));
        }

        [Test]
        public void ExternalPush_MovesTheBody_ButIsNotStoredAsVelocity()
        {
            // The server's soft-separation push must not accelerate or linger (and the owner does not predict it).
            var push = new Vector3(1.2f, 0f, 0f);
            var state = PlayerMotorSimulation.Step(Fresh(), default, Dt, Settings, FlatGround.Instance, push);
            Assert.That(state.Position.x, Is.EqualTo(1.2f * Dt).Within(1e-6f));
            Assert.That(state.HorizontalVelocity, Is.EqualTo(Vector2.zero));
        }

        [Test]
        public void Jump_RisesThenLandsGrounded()
        {
            var state = PlayerMotorSimulation.Step(Grounded(Vector3.zero), new PlayerInput { Buttons = PlayerButtons.Jump }, Dt);
            Assert.That(state.Grounded, Is.False);
            Assert.That(state.Position.y, Is.GreaterThan(0f));

            var peak = 0f;
            var ticks = 0;
            while (!state.Grounded && ticks++ < 300)
            {
                state = PlayerMotorSimulation.Step(state, default, Dt);
                peak = Mathf.Max(peak, state.Position.y);
            }

            Assert.That(state.Grounded, Is.True, "never landed");
            Assert.That(state.Position.y, Is.EqualTo(0f));
            Assert.That(state.VerticalVelocity, Is.EqualTo(0f));
            // v²/2g = 5.5² / 40 ≈ 0.76 m; discrete steps land close to it.
            Assert.That(peak, Is.EqualTo(Settings.JumpSpeed * Settings.JumpSpeed / (-2f * Settings.Gravity)).Within(0.1f));
        }

        [Test]
        public void HeldJump_DoesNotJumpInTheAir()
        {
            var jump = new PlayerInput { Buttons = PlayerButtons.Jump };
            var state = PlayerMotorSimulation.Step(Grounded(Vector3.zero), jump, Dt);
            var velocityAfterTakeOff = state.VerticalVelocity;
            state = PlayerMotorSimulation.Step(state, jump, Dt);
            Assert.That(state.VerticalVelocity, Is.LessThan(velocityAfterTakeOff));
        }

        [Test]
        public void Falling_IsCappedAtMaxFallSpeed()
        {
            var state = new MotorState { Position = new Vector3(0f, 1000f, 0f) };
            state = Run(state, default, 300);
            Assert.That(state.VerticalVelocity, Is.EqualTo(-Settings.MaxFallSpeed));
            Assert.That(state.Grounded, Is.False);
        }

        [TestCase(float.NaN, 0f, 0f)]
        [TestCase(float.PositiveInfinity, 0f, 0f)]
        [TestCase(float.NegativeInfinity, 0f, 1f)]
        [TestCase(0f, float.PositiveInfinity, 0f)]
        [TestCase(0f, 0f, float.NaN)]
        [TestCase(float.NaN, float.NegativeInfinity, float.NaN)]
        public void NonFiniteInput_GivesFiniteState_AndKeepsFacing(float yaw, float moveX, float moveY)
        {
            // A modified client can send anything; the server's authoritative state must stay finite.
            var start = Grounded(new Vector3(1f, 0f, 2f), yaw: 30f);
            var input = new PlayerInput { Yaw = yaw, Move = new Vector2(moveX, moveY), Buttons = (PlayerButtons)0xFF };
            var state = start;
            for (var i = 0; i < 10; i++)
            {
                state = PlayerMotorSimulation.Step(state, input, Dt);
                Assert.That(IsFinite(state.Position.x) && IsFinite(state.Position.y) && IsFinite(state.Position.z),
                    Is.True, $"position {state.Position} at step {i}");
                Assert.That(IsFinite(state.Yaw) && IsFinite(state.VerticalVelocity), Is.True,
                    $"yaw {state.Yaw}, vertical velocity {state.VerticalVelocity} at step {i}");
            }

            if (!IsFinite(yaw))
            {
                Assert.That(state.Yaw, Is.EqualTo(start.Yaw), "a non-finite yaw keeps the current facing");
            }

            if (!IsFinite(moveX) || !IsFinite(moveY))
            {
                Assert.That(new Vector2(state.Position.x, state.Position.z),
                    Is.EqualTo(new Vector2(start.Position.x, start.Position.z)), "a non-finite move stands still");
            }
        }

        [Test]
        public void Sanitize_ClearsUnknownButtons_AndKeepsValidInput()
        {
            var input = new PlayerInput
            {
                Yaw = 45f, Move = new Vector2(0.5f, -1f), Pitch = 12.5f, Buttons = (PlayerButtons)0xFFFF,
                RequestedPosture = Posture.Crouch,
            };
            var state = new MotorState { Yaw = 10f };
            var safe = PlayerMotorSimulation.Sanitize(input, state, Settings);
            // ADR 005: Sprint counts as released while Trigger is held.
            Assert.That(safe.Buttons, Is.EqualTo(PlayerMotorSimulation.KnownButtons & ~PlayerButtons.Sprint));
            Assert.That(PlayerMotorSimulation.KnownButtons, Is.EqualTo((PlayerButtons)31), "Jump, Sprint, Trigger, Walk, Aim");
            var noTrigger = input;
            noTrigger.Buttons = (PlayerButtons)0xFFFF & ~PlayerButtons.Trigger;
            Assert.That(PlayerMotorSimulation.Sanitize(noTrigger, state, Settings).Buttons,
                Is.EqualTo(PlayerMotorSimulation.KnownButtons & ~PlayerButtons.Trigger));
            Assert.That(safe.Yaw, Is.EqualTo(45f));
            Assert.That(safe.Move, Is.EqualTo(input.Move));
            Assert.That(safe.Pitch, Is.EqualTo(12.5f));
            Assert.That(safe.RequestedPosture, Is.EqualTo(Posture.Crouch));
            var nan = new MotorState { Yaw = float.NaN };
            Assert.That(PlayerMotorSimulation.Sanitize(new PlayerInput { Yaw = float.NaN }, nan, Settings).Yaw, Is.EqualTo(0f));
        }

        [TestCase(float.NaN, 20f, 20f)]
        [TestCase(float.PositiveInfinity, -15f, -15f)]
        [TestCase(float.NegativeInfinity, float.NaN, 0f)] // nothing finite to keep: level
        [TestCase(120f, 0f, 70f)] // clamped to the standing limits (-60..70)
        [TestCase(-100f, 0f, -60f)]
        [TestCase(70f, 0f, 70f)]
        public void Sanitize_Pitch_KeepsTheStateForNonFinite_AndClampsToThePostureLimits(float pitch, float statePitch,
            float expected)
        {
            var state = new MotorState { Pitch = statePitch };
            Assert.That(PlayerMotorSimulation.Sanitize(new PlayerInput { Pitch = pitch }, state, Settings).Pitch,
                Is.EqualTo(expected));
        }

        [Test]
        public void Sanitize_Pitch_UsesTheLimitsOfTheStatesPosture()
        {
            var settings = Settings;
            settings.CrouchPitch = new PitchLimits(-30f, 40f);
            var input = new PlayerInput { Pitch = 60f };
            Assert.That(PlayerMotorSimulation.Sanitize(input, new MotorState { Posture = Posture.Stand }, settings).Pitch,
                Is.EqualTo(60f));
            Assert.That(PlayerMotorSimulation.Sanitize(input, new MotorState { Posture = Posture.Crouch }, settings).Pitch,
                Is.EqualTo(40f));
            Assert.That(PlayerMotorSimulation.Sanitize(input, new MotorState { Posture = Posture.Prone }, settings).Pitch,
                Is.EqualTo(60f), "prone is reserved: stand's limits");

            // Step stores the clamped pitch, so the reconcile and the broadcast carry it.
            var state = PlayerMotorSimulation.Step(new MotorState { Grounded = true, Posture = Posture.Crouch },
                new PlayerInput { Pitch = -80f, RequestedPosture = Posture.Crouch }, Dt, settings, FlatGround.Instance);
            Assert.That(state.Pitch, Is.EqualTo(-30f));
        }

        [TestCase(Posture.Stand, Posture.Stand)]
        [TestCase(Posture.Crouch, Posture.Crouch)]
        [TestCase(Posture.Prone, Posture.Stand)] // reserved (D4): not accepted from clients
        [TestCase((Posture)3, Posture.Stand)]
        [TestCase((Posture)200, Posture.Stand)]
        public void Sanitize_RequestedPosture_UnknownIsStand(Posture requested, Posture expected)
        {
            var safe = PlayerMotorSimulation.Sanitize(new PlayerInput { RequestedPosture = requested }, default, Settings);
            Assert.That(safe.RequestedPosture, Is.EqualTo(expected));
        }

        [Test]
        public void Step_RecordsAimingAndSprinting_AndSprintKeepsThePlayerStanding()
        {
            var state = PlayerMotorSimulation.Step(Fresh(), new PlayerInput
            {
                Move = Vector2.up, Buttons = PlayerButtons.Sprint | PlayerButtons.Walk,
                RequestedPosture = Posture.Crouch,
            }, Dt);
            Assert.That(state.Aiming, Is.False);
            Assert.That(state.Sprinting, Is.True);
            Assert.That(state.Posture, Is.EqualTo(Posture.Stand), "Sprint held asks to stand, whatever the request says");

            // Aim pressed: aiming, which stops the sprint.
            state = PlayerMotorSimulation.Step(state,
                new PlayerInput { Move = Vector2.up, Buttons = PlayerButtons.Sprint | PlayerButtons.Aim }, Dt);
            Assert.That(state.Aiming, Is.True);
            Assert.That(state.Sprinting, Is.False);

            // Sprint held while standing still is not sprinting; aim released.
            state = PlayerMotorSimulation.Step(state, new PlayerInput { Buttons = PlayerButtons.Sprint }, Dt);
            Assert.That(state.Sprinting, Is.False);
            Assert.That(state.Aiming, Is.False);
        }

        [Test]
        public void FallbackInput_Repeat_KeepsHeldStates_DropsEdges()
        {
            var last = new PlayerInput
            {
                Move = new Vector2(0.3f, 1f), Yaw = 123f, Pitch = 17f, RequestedPosture = Posture.Crouch,
                Buttons = PlayerButtons.Jump | PlayerButtons.Sprint | PlayerButtons.Walk | PlayerButtons.Aim,
                Weapon = 0xA7,
            };
            var state = new MotorState { Yaw = 5f, Pitch = -3f };
            for (var missed = 1; missed <= Settings.InputRepeatTicks; missed++)
            {
                var repeated = PlayerMotorSimulation.FallbackInput(last, state, LostInputFallback.Repeat, missed, Settings);
                Assert.That(repeated.Move, Is.EqualTo(last.Move));
                Assert.That(repeated.Yaw, Is.EqualTo(123f));
                Assert.That(repeated.Pitch, Is.EqualTo(17f));
                Assert.That(repeated.RequestedPosture, Is.EqualTo(Posture.Crouch));
                Assert.That(repeated.Buttons, Is.EqualTo(PlayerButtons.Sprint | PlayerButtons.Walk | PlayerButtons.Aim));
                Assert.That(repeated.Weapon, Is.EqualTo(last.Weapon), "the weapon byte is repeated (counters unchanged)");

                // ADR 005 W3: a held trigger is never repeated, and the Sprint it had released stays released.
                var firing = last;
                firing.Buttons |= PlayerButtons.Trigger;
                var repeatedFiring = PlayerMotorSimulation.FallbackInput(firing, state, LostInputFallback.Repeat, missed, Settings);
                Assert.That(repeatedFiring.Buttons, Is.EqualTo(PlayerButtons.Walk | PlayerButtons.Aim));
                Assert.That(repeatedFiring.WeaponInput.Trigger, Is.False);
            }

            Assert.That(PlayerMotorSimulation.EdgeButtons, Is.EqualTo(PlayerButtons.Jump));
            Assert.That(PlayerMotorSimulation.HoldsState(LostInputFallback.Repeat, 1, Settings), Is.False);
        }

        [Test]
        public void FallbackInput_Stand_IsThePhase1Behaviour_KeepingLookAndPosture()
        {
            var last = new PlayerInput { Move = Vector2.up, Yaw = 123f, Pitch = 17f, Buttons = PlayerButtons.Aim };
            var state = new MotorState { Yaw = 5f, Pitch = -3f, Posture = Posture.Crouch };
            foreach (var missed in new[] { 1, Settings.InputRepeatTicks, Settings.InputRepeatTicks + 1, 1000 })
            {
                var stand = PlayerMotorSimulation.FallbackInput(last, state, LostInputFallback.Stand, missed, Settings);
                Assert.That(stand.Move, Is.EqualTo(Vector2.zero));
                Assert.That(stand.Yaw, Is.EqualTo(5f));
                Assert.That(stand.Pitch, Is.EqualTo(-3f));
                Assert.That(stand.RequestedPosture, Is.EqualTo(Posture.Crouch));
                Assert.That(stand.Buttons, Is.EqualTo(PlayerButtons.None));
            }

            Assert.That(PlayerMotorSimulation.HoldsState(LostInputFallback.Stand, 1, Settings), Is.False);
        }

        [TestCase(LostInputFallback.Repeat)]
        [TestCase(LostInputFallback.Hold)]
        public void FallbackInput_PastTheRepeatLimit_StopsThePlayer_KeepingLookPostureAndAim(LostInputFallback mode)
        {
            var last = new PlayerInput
            {
                Move = Vector2.up, Yaw = 123f, Pitch = 17f, RequestedPosture = Posture.Stand,
                Buttons = PlayerButtons.Sprint | PlayerButtons.Walk | PlayerButtons.Aim | PlayerButtons.Jump,
            };
            var state = new MotorState { Yaw = 5f, Pitch = -3f, Posture = Posture.Crouch };
            Assert.That(PlayerMotorSimulation.HoldsState(mode, Settings.InputRepeatTicks, Settings),
                Is.EqualTo(mode == LostInputFallback.Hold));
            foreach (var missed in new[] { Settings.InputRepeatTicks + 1, 1000 })
            {
                Assert.That(PlayerMotorSimulation.HoldsState(mode, missed, Settings), Is.False, "never holds past the limit");
                var stop = PlayerMotorSimulation.FallbackInput(last, state, mode, missed, Settings);
                Assert.That(stop.Move, Is.EqualTo(Vector2.zero));
                Assert.That(stop.Yaw, Is.EqualTo(5f));
                Assert.That(stop.Pitch, Is.EqualTo(-3f));
                Assert.That(stop.RequestedPosture, Is.EqualTo(Posture.Crouch), "the current posture, not a pending request");
                Assert.That(stop.Buttons, Is.EqualTo(PlayerButtons.Aim));
            }

            // 0 = always stop.
            var never = Settings;
            never.InputRepeatTicks = 0;
            Assert.That(PlayerMotorSimulation.FallbackInput(last, state, mode, 1, never).Move, Is.EqualTo(Vector2.zero));
            Assert.That(PlayerMotorSimulation.HoldsState(mode, 1, never), Is.False);
        }

        /// <summary>
        /// The server's state for <paramref name="inputs"/> when the input of tick <paramref name="gapAt"/> is missing for
        /// <paramref name="missing"/> ticks in a row (FishNet then runs the fallback, see FishNetPredictedMotor.Simulate);
        /// with <paramref name="late"/> the missing input still arrives and is simulated after the gap (FishNet queues a
        /// late input and runs it on a later tick: every real input runs once, the fallback ticks come on top), otherwise
        /// it is lost and the server goes on with the next one.
        /// </summary>
        private static MotorState Server(PlayerInput input, int inputs, int gapAt, int missing, bool late, LostInputFallback mode,
            out int steps)
        {
            var state = Fresh();
            steps = 0;
            for (var tick = 0; tick < inputs; tick++)
            {
                if (tick == gapAt)
                {
                    for (var missed = 1; missed <= missing; missed++)
                    {
                        if (!PlayerMotorSimulation.HoldsState(mode, missed, Settings))
                        {
                            state = PlayerMotorSimulation.Step(state,
                                PlayerMotorSimulation.FallbackInput(input, state, mode, missed, Settings), Dt);
                            steps++;
                        }
                    }

                    if (!late)
                    {
                        continue; // lost: the server never simulates this input
                    }
                }

                state = PlayerMotorSimulation.Step(state, input, Dt);
                steps++;
            }

            return state;
        }

        [Test]
        public void LostTick_RepeatEndsOnTheOwnersPrediction_StandOneTickOfDecelerationShort_HoldOneTickShort()
        {
            // The owner kept walking forward with aim held (2.7 m/s); the server lost one of those inputs. Repeating the
            // last one ends exactly where the owner predicted; standing still decelerates for that tick and accelerates
            // again: one tick's speed change (1.25 m/s) for one tick short; holding misses that tick's whole step.
            var walk = new PlayerInput { Move = Vector2.up, Yaw = 30f, Pitch = 5f, Buttons = PlayerButtons.Aim };
            var owner = Run(Fresh(), walk, 10);
            var speed = Settings.RunSpeed * Settings.AimSpeedMultiplier;
            var decelerationPerTick = Settings.RunSpeed / Settings.DecelerationTime * Dt;

            AssertBitIdentical(Server(walk, 10, 4, 1, late: false, LostInputFallback.Repeat, out _), owner, "repeat");
            var stand = Server(walk, 10, 4, 1, late: false, LostInputFallback.Stand, out _);
            Assert.That(Vector3.Distance(stand.Position, owner.Position), Is.EqualTo(decelerationPerTick * Dt).Within(1e-4f));
            var hold = Server(walk, 10, 4, 1, late: false, LostInputFallback.Hold, out var holdSteps);
            Assert.That(holdSteps, Is.EqualTo(9));
            Assert.That(Vector3.Distance(hold.Position, owner.Position), Is.EqualTo(speed * Dt).Within(1e-4f));

            // The same for a sprint: repeat keeps the sprint (and the stamina) exactly where the owner has it.
            var sprint = new PlayerInput { Move = Vector2.up, Yaw = 30f, Buttons = PlayerButtons.Sprint };
            AssertBitIdentical(Server(sprint, 10, 6, 1, late: false, LostInputFallback.Repeat, out _), Run(Fresh(), sprint, 10),
                "repeated sprint");
        }

        [Test]
        public void LateTick_HoldEndsOnTheOwnersPrediction_RepeatOneStepAhead_StandInBetween()
        {
            // FishNet's late path (ADR 003 D8): the input of tick 4 arrives one tick late. The server finds its queue
            // empty, runs the fallback, and simulates the late input on the next tick (and every later one a tick late),
            // so the reconcile labelled with an input holds the owner's state for it plus the fallback step. Repeat: a
            // whole extra step of walking (2.7 m/s x 1 tick ahead); stand: one tick at the decelerated speed (1.45 m/s)
            // on top; hold: nothing on top, exactly the owner's state.
            var walk = new PlayerInput { Move = Vector2.up, Yaw = 30f, Pitch = 5f, Buttons = PlayerButtons.Aim };
            var owner = Run(Fresh(), walk, 10);
            var speed = Settings.RunSpeed * Settings.AimSpeedMultiplier;
            var decelerationPerTick = Settings.RunSpeed / Settings.DecelerationTime * Dt;

            var hold = Server(walk, 10, 4, 1, late: true, LostInputFallback.Hold, out var holdSteps);
            Assert.That(holdSteps, Is.EqualTo(10));
            AssertBitIdentical(hold, owner, "hold, late");

            var repeat = Server(walk, 10, 4, 1, late: true, LostInputFallback.Repeat, out var repeatSteps);
            Assert.That(repeatSteps, Is.EqualTo(11), "the fallback step comes on top of the late input");
            Assert.That(Vector3.Distance(repeat.Position, owner.Position), Is.EqualTo(speed * Dt).Within(1e-4f));
            Assert.That(repeat.HorizontalVelocity, Is.EqualTo(owner.HorizontalVelocity), "only the position is off");

            var stand = Server(walk, 10, 4, 1, late: true, LostInputFallback.Stand, out _);
            Assert.That(Vector3.Distance(stand.Position, owner.Position),
                Is.EqualTo((speed - decelerationPerTick) * Dt).Within(1e-4f));

            // Two ticks late: hold still catches up exactly; repeat is two steps ahead.
            AssertBitIdentical(Server(walk, 10, 4, 2, late: true, LostInputFallback.Hold, out _), owner, "hold, 2 late");
            Assert.That(Vector3.Distance(Server(walk, 10, 4, 2, late: true, LostInputFallback.Repeat, out _).Position, owner.Position),
                Is.EqualTo(2f * speed * Dt).Within(1e-4f));
        }

        [TestCase(LostInputFallback.Repeat)]
        [TestCase(LostInputFallback.Stand)]
        [TestCase(LostInputFallback.Hold)]
        public void LongInputGap_StopsThePlayer_InsteadOfWalkingOn(LostInputFallback mode)
        {
            // A client that stops sending while connected (a background browser tab, a frozen window) with W+Shift and aim
            // held: after InputRepeatTicks fallback ticks the server stops the player (deceleration) and it stays put, in
            // its posture and facing, for the rest of the gap; it never sprints on until the stamina runs out.
            var sprint = new PlayerInput { Move = Vector2.up, Yaw = 30f, Pitch = 5f, Buttons = PlayerButtons.Sprint };
            var state = Run(Fresh(), sprint, 10);
            Assert.That(state.Sprinting, Is.True);
            var before = state.Position;
            var positions = new Vector3[300];
            for (var missed = 1; missed <= positions.Length; missed++)
            {
                if (!PlayerMotorSimulation.HoldsState(mode, missed, Settings))
                {
                    state = PlayerMotorSimulation.Step(state,
                        PlayerMotorSimulation.FallbackInput(sprint, state, mode, missed, Settings), Dt);
                }

                positions[missed - 1] = state.Position;
            }

            var decelerationTicks = Mathf.CeilToInt(Settings.SprintSpeed / (Settings.RunSpeed / Settings.DecelerationTime * Dt));
            var moving = Settings.InputRepeatTicks + decelerationTicks;
            Assert.That(state.HorizontalVelocity, Is.EqualTo(Vector2.zero));
            Assert.That(state.Sprinting, Is.False);
            Assert.That(state.Yaw, Is.EqualTo(30f));
            Assert.That(positions[moving], Is.EqualTo(state.Position), $"standing still {moving} ticks into the gap");
            var travelled = Vector3.Distance(before, state.Position);
            Assert.That(travelled, Is.LessThan(moving * Settings.SprintSpeed * Dt + 1e-3f),
                "at most the repeat ticks and the deceleration, never the whole gap");
            Assert.That(state.Stamina, Is.GreaterThan(Run(Fresh(), sprint, 10).Stamina), "stamina regenerates once stopped");
        }

        [Test]
        public void Spawn_IsGrounded_SoTheBroadcastNeverShowsAFallingPlayerBeforeTheFirstInput()
        {
            // The server sends a freshly spawned player's spawn state to observers until its owner's first input arrives
            // (no Step runs before it): it must not carry the airborne flag.
            var spawn = PlayerMotorSimulation.Spawn(new Vector3(3f, 0f, 4f), 90f, Settings);
            Assert.That(spawn.Grounded, Is.True);
            var entry = PoseQuantization.Quantize(7, spawn);
            Assert.That(entry.ObjectId, Is.EqualTo(7));
            Assert.That(PoseFlagBits.Has(entry.Flags, PoseFlags.Airborne), Is.False);
            Assert.That(PoseFlagBits.GetPosture(entry.Flags), Is.EqualTo(Posture.Stand));
            Assert.That(entry.Feet, Is.EqualTo(PoseQuantization.ToGrid(spawn.Position)));

            spawn.Grounded = false;
            Assert.That(PoseFlagBits.Has(PoseQuantization.Quantize(7, spawn).Flags, PoseFlags.Airborne), Is.True);

            // The first step on flat ground keeps it grounded and does not move it.
            var stepped = PlayerMotorSimulation.Step(PlayerMotorSimulation.Spawn(Vector3.zero, 0f, Settings), default, Dt);
            Assert.That(stepped.Grounded, Is.True);
            Assert.That(stepped.Position, Is.EqualTo(Vector3.zero));
        }

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        [Test]
        public void BotInput_IsDeterministicPerSeed()
        {
            var a = new BotInputSource(42, strafe: false, initialYaw: 10f);
            var b = new BotInputSource(42, strafe: false, initialYaw: 10f);
            for (var i = 0; i < 500; i++)
            {
                var ia = a.Sample(Vector3.zero, Dt);
                var ib = b.Sample(Vector3.zero, Dt);
                Assert.That(ib.Yaw, Is.EqualTo(ia.Yaw));
                Assert.That(ib.Pitch, Is.EqualTo(ia.Pitch));
                Assert.That(ib.Buttons, Is.EqualTo(ia.Buttons));
                Assert.That(ib.RequestedPosture, Is.EqualTo(ia.RequestedPosture));
                Assert.That(ib.Move, Is.EqualTo(ia.Move));
            }
        }

        [Test]
        public void BotInput_ExercisesPitchAimWalkAndCrouch()
        {
            var bots = new[]
            {
                new BotInputSource(5, strafe: false, initialYaw: 0f), new BotInputSource(6, strafe: false, initialYaw: 0f),
                new BotInputSource(7, strafe: false, initialYaw: 0f),
            };
            // Three bots for two minutes each: every new input field shows up, within the valid ranges. (Sprint legs,
            // more than half the time since step S7, never aim or crouch.)
            int aim = 0, walk = 0, crouch = 0;
            float minPitch = float.MaxValue, maxPitch = float.MinValue;
            for (var i = 0; i < 3 * 30 * 120; i++)
            {
                var input = bots[i / (30 * 120)].Sample(Vector3.zero, Dt);
                aim += input.Has(PlayerButtons.Aim) ? 1 : 0;
                walk += input.Has(PlayerButtons.Walk) ? 1 : 0;
                crouch += input.RequestedPosture == Posture.Crouch ? 1 : 0;
                minPitch = Mathf.Min(minPitch, input.Pitch);
                maxPitch = Mathf.Max(maxPitch, input.Pitch);
                var safe = PlayerMotorSimulation.Sanitize(input, default, Settings);
                Assert.That(safe.Pitch, Is.EqualTo(input.Pitch), "bots stay within the standing pitch limits");
                Assert.That(safe.Buttons, Is.EqualTo(input.Buttons), "bots only press known buttons");
                Assert.That(input.RequestedPosture == Posture.Crouch && input.Has(PlayerButtons.Jump), Is.False,
                    "crouch legs never jump (a jump would stand the bot up)");
            }

            Assert.That(aim, Is.InRange(3 * 30 * 5, 3 * 30 * 60), "aim held for spells");
            Assert.That(walk, Is.GreaterThan(0), "walk");
            Assert.That(crouch, Is.GreaterThan(0), "crouch");
            Assert.That(minPitch, Is.LessThan(-25f));
            Assert.That(maxPitch, Is.GreaterThan(40f));
        }

        [Test]
        public void BotInput_Route_CrouchesThroughTheTunnel_AndStandsUpOnceOut()
        {
            // The grey box's crouch tunnel, simulated: 1.3 m ceiling over -5 < x < 5, route points as the generator
            // places them. A walking bot starting near it takes the route now and then, crouches in at the entrance,
            // asks to stand from the middle on (refused under the ceiling) and stands up as it comes out.
            var route = new BotRoute(new Vector3(-10f, 0f, 0f), new Vector3(-6.5f, 0f, 0f), Vector3.zero,
                new Vector3(6.5f, 0f, 0f), new Vector3(10f, 0f, 0f));
            var tunnel = new FakeCeilingBody { IsUnderCeiling = feet => Mathf.Abs(feet.x) < 5f + 0.35f && Mathf.Abs(feet.z) < 1.6f };
            var bot = new BotInputSource(3, strafe: false, initialYaw: 0f, route);
            var state = Fresh(new Vector3(-12f, 0f, 0f));
            int routeTicks = 0, crouchedInside = 0, throughs = 0, lastCrouchedInside = -100;
            for (var i = 0; i < 30 * 300; i++)
            {
                var input = bot.Sample(state.Position, Dt);
                var before = state;
                state = PlayerMotorSimulation.Step(state, input, Dt, Settings, tunnel);
                if (bot.OnRoute) routeTicks++;
                if (before.Posture == Posture.Crouch && state.Posture == Posture.Stand)
                {
                    Assert.That(tunnel.IsUnderCeiling(before.Position), Is.False, $"tick {i}: stood up under the ceiling");
                    if (i - lastCrouchedInside < 5) throughs++; // just came out of the tunnel
                }

                if (tunnel.IsUnderCeiling(state.Position) && state.Posture == Posture.Crouch)
                {
                    crouchedInside++;
                    lastCrouchedInside = i;
                }
            }

            Assert.That(routeTicks, Is.GreaterThan(30 * 10), "took the route");
            Assert.That(crouchedInside, Is.GreaterThan(30 * 3), "crouched under the ceiling");
            Assert.That(tunnel.BlockedStandUps, Is.GreaterThan(10), "asked to stand under the ceiling and was refused");
            Assert.That(throughs, Is.GreaterThan(1), "came out and stood up");
        }

        [Test]
        public void BotInput_FarFromCentre_HeadsBack()
        {
            var bot = new BotInputSource(7, strafe: false, initialYaw: 0f);
            var position = new Vector3(150f, 0f, 0f); // beyond the 120 m leash, east of the centre
            var input = bot.Sample(position, Dt); // first sample picks a new heading
            var forward = Quaternion.Euler(0f, input.Yaw, 0f) * Vector3.forward;
            Assert.That(forward.x, Is.LessThan(0f), $"yaw {input.Yaw} does not point back west");
        }

        [Test]
        public void BotInput_Strafe_MovesSidewaysAtRunStrafeSpeed_AndNeverFires()
        {
            var bot = new BotInputSource(3, strafe: true, initialYaw: 0f);
            var state = Fresh();
            for (var i = 0; i < 30; i++) // one second, all within the first strafe leg
            {
                var input = bot.Sample(state.Position, Dt);
                Assert.That(input.Has(PlayerButtons.Trigger), Is.False);
                Assert.That(input.Has(PlayerButtons.Aim), Is.False);
                Assert.That(input.Has(PlayerButtons.Sprint), Is.False, "sprint is forward only");
                Assert.That(input.RequestedPosture, Is.EqualTo(Posture.Stand));
                state = PlayerMotorSimulation.Step(state, input, Dt, Settings, FlatGround.Instance);
            }

            var speed = BotInputSource.StrafeSpeed(Settings);
            Assert.That(speed, Is.EqualTo(3.375f).Within(1e-5f));
            Assert.That(state.HorizontalVelocity.magnitude, Is.EqualTo(speed).Within(1e-4f));
            Assert.That(Mathf.Abs(state.Position.x), Is.EqualTo(DistanceFromRest(speed, 30)).Within(1e-3f));
            Assert.That(state.Position.z, Is.EqualTo(0f).Within(1e-4f));
        }

        [Test]
        public void BotInput_SprintLegs_RunTheStaminaDry_ThenSprintInBursts()
        {
            // Two simulated minutes of a walker: it sprints to exhaustion (stamina 0 after a sprint), restarts at the
            // threshold, and nothing stops its sprints (no aim while Sprint is held).
            var bot = new BotInputSource(5, strafe: false, initialYaw: 0f);
            var state = Fresh();
            int exhaustions = 0, restarts = 0, sprintTicks = 0;
            for (var i = 0; i < 30 * 120; i++)
            {
                var input = bot.Sample(Vector3.zero, Dt);
                if (input.Has(PlayerButtons.Sprint))
                {
                    Assert.That(input.Has(PlayerButtons.Aim), Is.False, $"tick {i}");
                }

                var before = state;
                state = PlayerMotorSimulation.Step(state, input, Dt, Settings, FlatGround.Instance);
                sprintTicks += state.Sprinting ? 1 : 0;
                if (before.Sprinting && state.Stamina == 0 && before.Stamina > 0) exhaustions++;
                if (state.Sprinting && !before.Sprinting && before.Stamina < Settings.StaminaMax) restarts++;
            }

            Assert.That(exhaustions, Is.GreaterThan(0), "sprinted to exhaustion");
            Assert.That(restarts, Is.GreaterThan(0), "sprinted again after recovering");
            Assert.That(sprintTicks, Is.GreaterThan(30 * 10));
        }

        [Test]
        public void BotInput_Walker_PullsTheTriggerEveryFewSeconds_NeverWhileSprinting()
        {
            var bot = new BotInputSource(11, strafe: false, initialYaw: 0f);
            int spells = 0, triggerTicks = 0;
            var held = false;
            for (var i = 0; i < 30 * 60; i++) // one minute
            {
                var input = bot.Sample(Vector3.zero, Dt);
                var trigger = input.Has(PlayerButtons.Trigger);
                Assert.That(trigger && input.Has(PlayerButtons.Sprint), Is.False, $"tick {i}: trigger with sprint");
                if (trigger && !held)
                {
                    spells++;
                }

                triggerTicks += trigger ? 1 : 0;
                held = trigger;
            }

            Assert.That(spells, Is.InRange(10, 40)); // a spell every 1.5 to 4 s (sprint legs cut some)
            Assert.That(triggerTicks, Is.InRange(spells * 1, spells * BotInputSource.MaxTriggerTicks));
        }

        /// <summary>Exact float comparison (NUnit's default Vector3 equality is approximate in Unity).</summary>
        internal sealed class BitwiseVector3 : System.Collections.Generic.IEqualityComparer<Vector3>
        {
            public static readonly BitwiseVector3 Comparer = new BitwiseVector3();
            public bool Equals(Vector3 a, Vector3 b) => a.x.Equals(b.x) && a.y.Equals(b.y) && a.z.Equals(b.z);
            public int GetHashCode(Vector3 v) => v.GetHashCode();
        }
    }
}
