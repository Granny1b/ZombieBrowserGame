using System.Collections.Generic;
using Game.Net;
using Game.Player;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>Soft player separation (ADR 004): symmetric, order-independent, capped, local, deterministic.</summary>
    public sealed class SoftSeparationTests
    {
        private const float Dt = NetworkTimings.ServerTickInterval;
        private static readonly PlayerMotorSettings Settings = PlayerMotorSettings.Default;

        private static Vector3 Push(Vector3 self, int id, params SoftSeparationNeighbour[] others) =>
            SoftSeparation.Compute(self, id, others, Settings);

        [Test]
        public void TwoPlayers_PushExactlyOpposite()
        {
            var a = new Vector3(1.234f, 0f, -3.5f);
            var b = new Vector3(1.5f, 0.1f, -3.2f);
            var pushA = Push(a, 1, new SoftSeparationNeighbour(2, b));
            var pushB = Push(b, 2, new SoftSeparationNeighbour(1, a));
            Assert.That(pushA.sqrMagnitude, Is.GreaterThan(0f));
            Assert.That(pushB.x, Is.EqualTo(-pushA.x));
            Assert.That(pushB.z, Is.EqualTo(-pushA.z));
            Assert.That(pushA.y, Is.EqualTo(0f));
            // Away from the other player.
            Assert.That(Vector3.Dot(pushA, a - b), Is.GreaterThan(0f));
        }

        [Test]
        public void Weight_FallsLinearlyToZeroAtTheRadius()
        {
            var half = Push(Vector3.zero, 1, new SoftSeparationNeighbour(2, new Vector3(Settings.PushRadius / 2f, 0f, 0f)));
            Assert.That(half.x, Is.EqualTo(-Settings.MaxPushSpeed / 2f).Within(1e-5f));
            Assert.That(half.z, Is.EqualTo(0f).Within(1e-6f));
        }

        [Test]
        public void NoPush_AtOrBeyondTheRadius_OrAtAnotherHeight()
        {
            Assert.That(Push(Vector3.zero, 1, new SoftSeparationNeighbour(2, new Vector3(Settings.PushRadius, 0f, 0f))),
                Is.EqualTo(Vector3.zero));
            Assert.That(Push(Vector3.zero, 1, new SoftSeparationNeighbour(2, new Vector3(0f, 0f, 5f))),
                Is.EqualTo(Vector3.zero));
            // On a platform above the other player.
            Assert.That(Push(Vector3.zero, 1, new SoftSeparationNeighbour(2, new Vector3(0.1f, Settings.PushHeightRange, 0f))),
                Is.EqualTo(Vector3.zero));
            // Itself in the list.
            Assert.That(Push(Vector3.zero, 1, new SoftSeparationNeighbour(1, new Vector3(0.1f, 0f, 0f))),
                Is.EqualTo(Vector3.zero));
        }

        [Test]
        public void Push_IsCappedAtMaxPushSpeed()
        {
            // Three players almost on top of the same side: the sum of weights is far above 1.
            var push = Push(Vector3.zero, 1,
                new SoftSeparationNeighbour(2, new Vector3(0.05f, 0f, 0f)),
                new SoftSeparationNeighbour(3, new Vector3(0.05f, 0f, 0.02f)),
                new SoftSeparationNeighbour(4, new Vector3(0.05f, 0f, -0.02f)));
            Assert.That(push.magnitude, Is.EqualTo(Settings.MaxPushSpeed).Within(1e-4f));
            Assert.That(push.x, Is.LessThan(0f));
        }

        [Test]
        public void NeighbourOrder_DoesNotChangeThePush()
        {
            var others = new List<SoftSeparationNeighbour>
            {
                new SoftSeparationNeighbour(2, new Vector3(0.3f, 0f, 0.1f)),
                new SoftSeparationNeighbour(3, new Vector3(-0.2f, 0f, 0.4f)),
                new SoftSeparationNeighbour(4, new Vector3(0.05f, 0f, -0.5f)),
            };
            var forward = SoftSeparation.Compute(Vector3.zero, 1, others, Settings);
            others.Reverse();
            var backward = SoftSeparation.Compute(Vector3.zero, 1, others, Settings);
            Assert.That(backward.x, Is.EqualTo(forward.x).Within(1e-6f));
            Assert.That(backward.z, Is.EqualTo(forward.z).Within(1e-6f));
        }

        [Test]
        public void PlayerOrder_DoesNotMatter_WhenEveryPushUsesTheStartOfTickSnapshot()
        {
            // The server computes every player's push from the poses recorded after the previous tick, then moves
            // them in whatever order it simulates them: the results are the same for any order.
            var start = new[] { new Vector3(0f, 0f, 0f), new Vector3(0.2f, 0f, 0.1f), new Vector3(-0.1f, 0f, 0.3f) };
            var forward = SimulateTick(start, new[] { 0, 1, 2 });
            var backward = SimulateTick(start, new[] { 2, 1, 0 });
            for (var i = 0; i < start.Length; i++)
            {
                Assert.That(backward[i], Is.EqualTo(forward[i]), $"player {i}");
            }
        }

        private static Vector3[] SimulateTick(Vector3[] start, int[] order)
        {
            var snapshot = new List<SoftSeparationNeighbour>();
            for (var i = 0; i < start.Length; i++)
            {
                snapshot.Add(new SoftSeparationNeighbour(i, start[i]));
            }

            var result = new Vector3[start.Length];
            foreach (var i in order)
            {
                var push = SoftSeparation.Compute(start[i], i, snapshot, Settings);
                var state = new MotorState { Position = start[i], Grounded = true };
                result[i] = PlayerMotorSimulation.Step(state, default, Dt, Settings, FlatGround.Instance, push).Position;
            }

            return result;
        }

        [Test]
        public void StackedPlayers_SeparateTheSameWayEveryTime()
        {
            var spot = new Vector3(4f, 0f, 4f);
            var pushA = Push(spot, 10, new SoftSeparationNeighbour(11, spot));
            var pushB = Push(spot, 11, new SoftSeparationNeighbour(10, spot));
            Assert.That(pushA.magnitude, Is.EqualTo(Settings.MaxPushSpeed).Within(1e-4f));
            Assert.That(pushB.x, Is.EqualTo(-pushA.x));
            Assert.That(pushB.z, Is.EqualTo(-pushA.z));
            Assert.That(Push(spot, 10, new SoftSeparationNeighbour(11, spot)), Is.EqualTo(pushA), "deterministic");
            Assert.That(SoftSeparation.TieBreakDirection(10, 11), Is.Not.EqualTo(SoftSeparation.TieBreakDirection(10, 12)),
                "different pairs get different directions, so a pile does not split along one line");
        }

        [Test]
        public void StackedPlayers_EndUpApart_WithinASecond()
        {
            MotorState a = new MotorState { Position = Vector3.zero, Grounded = true }, b = a;
            for (var tick = 0; tick < NetworkTimings.ServerTickRate; tick++)
            {
                var pushA = SoftSeparation.Compute(a.Position, 1, new[] { new SoftSeparationNeighbour(2, b.Position) }, Settings);
                var pushB = SoftSeparation.Compute(b.Position, 2, new[] { new SoftSeparationNeighbour(1, a.Position) }, Settings);
                a = PlayerMotorSimulation.Step(a, default, Dt, Settings, FlatGround.Instance, pushA);
                b = PlayerMotorSimulation.Step(b, default, Dt, Settings, FlatGround.Instance, pushB);
            }

            var apart = Vector3.Distance(a.Position, b.Position);
            Assert.That(apart, Is.GreaterThan(2f * CharacterMovementDefinition.DefaultStandCapsule.Radius),
                "the capsules no longer overlap");
            Assert.That(apart, Is.LessThan(Settings.PushRadius));
        }

        [Test]
        public void Push_GoesThroughTheBody_SoWallsStopIt()
        {
            var wall = new WallAtX(0.5f);
            var state = new MotorState { Position = new Vector3(0.4f, 0f, 0f), Grounded = true };
            var push = new Vector3(Settings.MaxPushSpeed, 0f, 0f);
            for (var i = 0; i < 30; i++)
            {
                state = PlayerMotorSimulation.Step(state, default, Dt, Settings, wall, push);
            }

            Assert.That(state.Position.x, Is.LessThanOrEqualTo(0.5f));
        }

        [Test]
        public void ZeroPush_GivesTheSameStateBitForBit()
        {
            var state = new MotorState { Position = new Vector3(1.1f, 0f, 2.3f), Yaw = 33f, Grounded = true };
            var input = new PlayerInput { Move = new Vector2(0.3f, 0.9f), Yaw = 47.5f, Buttons = PlayerButtons.Sprint };
            var plain = PlayerMotorSimulation.Step(state, input, Dt, Settings, FlatGround.Instance);
            var zero = PlayerMotorSimulation.Step(state, input, Dt, Settings, FlatGround.Instance, Vector3.zero);
            Assert.That(zero.Position.x.Equals(plain.Position.x) && zero.Position.z.Equals(plain.Position.z), Is.True);
        }

        /// <summary>Flat ground with a wall at x = <see cref="_x"/> that nothing passes.</summary>
        private sealed class WallAtX : IMotorBody
        {
            private readonly float _x;

            public WallAtX(float x) => _x = x;

            public Vector3 Move(Vector3 from, Vector3 displacement, out bool grounded)
            {
                var to = FlatGround.Instance.Move(from, displacement, out grounded);
                to.x = Mathf.Min(to.x, _x);
                return to;
            }

            public void SetShape(float height, float radius) { }

            public bool CanOccupy(Vector3 feet, float height, float radius) => true;

            public bool Raycast(Vector3 origin, Vector3 direction, float distance, out float hitDistance) =>
                FlatGround.RaycastGround(origin, direction, distance, out hitDistance);

            public void Teleport(Vector3 position) { }
        }
    }
}
