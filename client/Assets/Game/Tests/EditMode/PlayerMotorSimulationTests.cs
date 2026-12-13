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
            // A long, varied input sequence, simulated twice (like server and client): no drift at all.
            MotorState a = Grounded(new Vector3(3f, 0f, -2f)), b = a;
            var random = new System.Random(1234);
            for (var tick = 0; tick < 600; tick++)
            {
                var input = new PlayerInput
                {
                    Move = new Vector2((float)random.NextDouble() * 2f - 1f, (float)random.NextDouble() * 2f - 1f),
                    Yaw = (float)random.NextDouble() * 720f - 360f,
                    Buttons = (PlayerButtons)random.Next(0, 8),
                };
                a = PlayerMotorSimulation.Step(a, input, Dt);
                b = PlayerMotorSimulation.Step(b, input, Dt);
                Assert.That(b.Position, Is.EqualTo(a.Position).Using(BitwiseVector3.Comparer), $"tick {tick}");
                Assert.That(b.VerticalVelocity, Is.EqualTo(a.VerticalVelocity), $"tick {tick}");
                Assert.That(b.Grounded, Is.EqualTo(a.Grounded), $"tick {tick}");
            }
        }

        [Test]
        public void WalkForward_MovesWalkSpeedPerSecond_AlongFacing()
        {
            var end = Run(Grounded(Vector3.zero), new PlayerInput { Move = Vector2.up }, NetworkTimings.ServerTickRate);
            Assert.That(end.Position.z, Is.EqualTo(Settings.WalkSpeed).Within(1e-3f));
            Assert.That(end.Position.x, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(end.Position.y, Is.EqualTo(0f));
            Assert.That(end.Grounded, Is.True);
        }

        [Test]
        public void Yaw90_ForwardIsPlusX()
        {
            var end = Run(Grounded(Vector3.zero), new PlayerInput { Move = Vector2.up, Yaw = 90f }, NetworkTimings.ServerTickRate);
            Assert.That(end.Position.x, Is.EqualTo(Settings.WalkSpeed).Within(1e-3f));
            Assert.That(end.Position.z, Is.EqualTo(0f).Within(1e-3f));
            Assert.That(end.Yaw, Is.EqualTo(90f));
        }

        [Test]
        public void Sprint_IsFaster_AndDiagonalIsNotFaster()
        {
            var sprint = Run(Grounded(Vector3.zero),
                new PlayerInput { Move = Vector2.up, Buttons = PlayerButtons.Sprint }, NetworkTimings.ServerTickRate);
            Assert.That(sprint.Position.z, Is.EqualTo(Settings.SprintSpeed).Within(1e-3f));

            var diagonal = Run(Grounded(Vector3.zero), new PlayerInput { Move = new Vector2(1f, 1f) }, NetworkTimings.ServerTickRate);
            Assert.That(new Vector2(diagonal.Position.x, diagonal.Position.z).magnitude,
                Is.EqualTo(Settings.WalkSpeed).Within(1e-3f));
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
            var input = new PlayerInput { Yaw = 45f, Move = new Vector2(0.5f, -1f), Buttons = (PlayerButtons)0xFF };
            var safe = PlayerMotorSimulation.Sanitize(input, 10f);
            Assert.That(safe.Buttons, Is.EqualTo(PlayerMotorSimulation.KnownButtons));
            Assert.That(safe.Yaw, Is.EqualTo(45f));
            Assert.That(safe.Move, Is.EqualTo(input.Move));
            Assert.That(PlayerMotorSimulation.Sanitize(new PlayerInput { Yaw = float.NaN }, float.NaN).Yaw, Is.EqualTo(0f));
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
                Assert.That(ib.Buttons, Is.EqualTo(ia.Buttons));
                Assert.That(ib.Move, Is.EqualTo(ia.Move));
            }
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
        public void BotInput_Strafe_MovesSidewaysAtFiveMetresPerSecond_AndNeverFires()
        {
            var bot = new BotInputSource(3, strafe: true, initialYaw: 0f, Settings.SprintSpeed);
            var state = new MotorState { Grounded = true };
            for (var i = 0; i < 30; i++) // one second, all within the first strafe leg
            {
                var input = bot.Sample(state.Position, Dt);
                Assert.That(input.Has(PlayerButtons.Fire), Is.False);
                state = PlayerMotorSimulation.Step(state, input, Dt, Settings, FlatGround.Instance);
            }

            Assert.That(Mathf.Abs(state.Position.x), Is.EqualTo(BotInputSource.StrafeSpeed).Within(0.01f));
            Assert.That(state.Position.z, Is.EqualTo(0f).Within(1e-4f));
        }

        [Test]
        public void BotInput_Walker_FiresEveryFewSeconds()
        {
            var bot = new BotInputSource(11, strafe: false, initialYaw: 0f);
            var shots = 0;
            for (var i = 0; i < 30 * 60; i++) // one minute
            {
                if (bot.Sample(Vector3.zero, Dt).Has(PlayerButtons.Fire))
                {
                    shots++;
                }
            }

            Assert.That(shots, Is.InRange(15, 40)); // one shot every 1.5 to 4 s
        }

        /// <summary>Exact float comparison (NUnit's default Vector3 equality is approximate in Unity).</summary>
        private sealed class BitwiseVector3 : System.Collections.Generic.IEqualityComparer<Vector3>
        {
            public static readonly BitwiseVector3 Comparer = new BitwiseVector3();
            public bool Equals(Vector3 a, Vector3 b) => a.x.Equals(b.x) && a.y.Equals(b.y) && a.z.Equals(b.z);
            public int GetHashCode(Vector3 v) => v.GetHashCode();
        }
    }
}
