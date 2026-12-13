using Game.Net;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>Remote player drawing: view time, the per-player state buffer (interpolation helper) and the view clock.</summary>
    public sealed class RemoteViewTests
    {
        private const int TickRate = 30;
        private const double Dt = 1d / TickRate;

        [Test]
        public void ViewTime_FromTicks_SplitsTickAndFraction()
        {
            Assert.That(ViewTime.FromTicks(120.25d), Is.EqualTo(new ViewTime(120, 0.25f)));
            Assert.That(ViewTime.FromTicks(7d), Is.EqualTo(new ViewTime(7, 0f)));
            Assert.That(ViewTime.FromTicks(-3d), Is.EqualTo(default(ViewTime)));
            Assert.That(ViewTime.FromTicks(double.NaN), Is.EqualTo(default(ViewTime)));
            // Just below a whole tick, alpha would round to 1.0f: it becomes the next tick.
            Assert.That(ViewTime.FromTicks(9.99999999d), Is.EqualTo(new ViewTime(10, 0f)));
            Assert.That(new ViewTime(5, 0.5f).Value, Is.EqualTo(5.5d));
        }

        [Test]
        public void ViewTime_IsValid_OnlyForAlphaInZeroToOne()
        {
            Assert.That(new ViewTime(1, 0f).IsValid, Is.True);
            Assert.That(new ViewTime(1, 0.999f).IsValid, Is.True);
            Assert.That(new ViewTime(1, 1f).IsValid, Is.False);
            Assert.That(new ViewTime(1, -0.01f).IsValid, Is.False);
            Assert.That(new ViewTime(1, float.NaN).IsValid, Is.False);
        }

        [Test]
        public void PoseInterpolation_LerpsFeet_AndYawTheShortWay()
        {
            Assert.That(PoseInterpolation.Feet(Vector3.zero, new Vector3(4f, 0f, 2f), 0.25f), Is.EqualTo(new Vector3(1f, 0f, 0.5f)));
            Assert.That(PoseInterpolation.Yaw(350f, 10f, 0.5f), Is.EqualTo(0f).Within(1e-3f).Or.EqualTo(360f).Within(1e-3f));
        }

        private static PoseBuffer Walking(uint first, uint last)
        {
            var buffer = new PoseBuffer();
            for (var tick = first; tick <= last; tick++)
            {
                buffer.Add(tick, new Vector3(tick, 0f, 0f), 0f);
            }

            return buffer;
        }

        [Test]
        public void PoseBuffer_InterpolatesBetweenTheTwoTicks()
        {
            var buffer = Walking(10, 20);
            Assert.That(buffer.TrySample(new ViewTime(15, 0.25f), out var feet, out _, out var exact), Is.True);
            Assert.That(exact, Is.True);
            Assert.That(feet.x, Is.EqualTo(15.25f));

            Assert.That(buffer.TrySample(new ViewTime(12, 0f), out feet, out _, out exact), Is.True);
            Assert.That(exact, Is.True);
            Assert.That(feet.x, Is.EqualTo(12f));
        }

        [Test]
        public void PoseBuffer_HoldsOutsideTheReceivedRange_NeverExtrapolates()
        {
            var buffer = Walking(10, 20);
            Assert.That(buffer.TrySample(new ViewTime(20, 0.5f), out var feet, out _, out var exact), Is.True);
            Assert.That(feet.x, Is.EqualTo(20f));
            Assert.That(exact, Is.False);

            Assert.That(buffer.TrySample(new ViewTime(30, 0f), out feet, out _, out exact), Is.True);
            Assert.That(feet.x, Is.EqualTo(20f));
            Assert.That(exact, Is.False);

            Assert.That(buffer.TrySample(new ViewTime(5, 0.5f), out feet, out _, out exact), Is.True);
            Assert.That(feet.x, Is.EqualTo(10f));
            Assert.That(exact, Is.False);

            Assert.That(new PoseBuffer().TrySample(new ViewTime(5, 0f), out _, out _, out _), Is.False);
        }

        [Test]
        public void PoseBuffer_BridgesAMissingTick()
        {
            var buffer = new PoseBuffer();
            buffer.Add(10, new Vector3(10f, 0f, 0f), 0f);
            buffer.Add(12, new Vector3(14f, 0f, 0f), 0f); // 11 was lost
            Assert.That(buffer.TrySample(new ViewTime(11, 0f), out var feet, out _, out var exact), Is.True);
            Assert.That(feet.x, Is.EqualTo(12f).Within(1e-5f));
            Assert.That(exact, Is.False);
            Assert.That(buffer.TrySample(new ViewTime(10, 0.5f), out feet, out _, out exact), Is.True);
            Assert.That(feet.x, Is.EqualTo(11f).Within(1e-5f));
            Assert.That(exact, Is.False);
        }

        [Test]
        public void PoseBuffer_InsertsLateTicksInOrder_IgnoresDuplicates_DropsTheOldest()
        {
            var buffer = new PoseBuffer(4);
            buffer.Add(10, new Vector3(10f, 0f, 0f), 0f);
            buffer.Add(12, new Vector3(12f, 0f, 0f), 0f);
            buffer.Add(11, new Vector3(11f, 0f, 0f), 0f); // reordered
            buffer.Add(12, new Vector3(99f, 0f, 0f), 0f); // duplicate
            Assert.That(buffer.Count, Is.EqualTo(3));
            Assert.That(buffer.TrySample(new ViewTime(11, 0.5f), out var feet, out _, out var exact), Is.True);
            Assert.That(exact, Is.True);
            Assert.That(feet.x, Is.EqualTo(11.5f));

            buffer.Add(13, new Vector3(13f, 0f, 0f), 0f);
            buffer.Add(14, new Vector3(14f, 0f, 0f), 0f); // full: 10 is dropped
            Assert.That(buffer.Count, Is.EqualTo(4));
            Assert.That(buffer.OldestTick, Is.EqualTo(11u));
            Assert.That(buffer.NewestTick, Is.EqualTo(14u));

            buffer.Add(9, new Vector3(9f, 0f, 0f), 0f); // older than everything in a full buffer
            Assert.That(buffer.OldestTick, Is.EqualTo(11u));
        }

        [Test]
        public void Clock_SteadyStream_DrawsTheDelayBehindTheNewestTick()
        {
            var clock = new RemoteViewClock(TickRate, 3d);
            var time = 100d;
            uint tick = 5000;
            var frame = 0;
            var previous = 0d;
            for (var i = 0; i < 600; i++, tick++)
            {
                // One state per tick; two frames per tick (60 fps), the state read in the first one.
                clock.OnStateReceived(tick, time);
                for (var f = 0; f < 2; f++)
                {
                    var view = clock.Advance(time, frame++);
                    Assert.That(view.IsValid, Is.True);
                    Assert.That(view.Value, Is.LessThanOrEqualTo(clock.NewestTick));
                    Assert.That(view.Value, Is.GreaterThanOrEqualTo(previous), "never backwards");
                    previous = view.Value;
                    time += Dt / 2d;
                }
            }

            var behind = clock.NewestTick - clock.Current.Value;
            Assert.That(behind, Is.InRange(2.4d, 3.1d)); // 3 ticks behind the arrival, measured half a tick later
            Assert.That(clock.Resyncs, Is.EqualTo(0));
        }

        [Test]
        public void Clock_SameFrame_ReturnsTheSameView()
        {
            var clock = new RemoteViewClock(TickRate, 3d);
            clock.OnStateReceived(100, 1d);
            var a = clock.Advance(1.01d, 7);
            var b = clock.Advance(1.03d, 7);
            Assert.That(b, Is.EqualTo(a));
        }

        [Test]
        public void Clock_Stall_HoldsAtTheNewestTick_ThenResyncs()
        {
            var clock = new RemoteViewClock(TickRate, 3d);
            var time = 0d;
            uint tick = 100;
            var frame = 0;
            for (var i = 0; i < 60; i++, tick++, time += Dt)
            {
                clock.OnStateReceived(tick, time);
                clock.Advance(time, frame++);
            }

            // Nothing arrives for half a second: the view stops at the newest tick (no extrapolation).
            var newest = clock.NewestTick;
            for (var i = 0; i < 15; i++, time += Dt)
            {
                Assert.That(clock.Advance(time, frame++).Value, Is.LessThanOrEqualTo(newest));
            }

            Assert.That(clock.Current.Value, Is.EqualTo((double)newest));

            // The stream resumes 15 ticks later than before (the route got slower): the average restarts on it and
            // the view continues the same delay behind the new stream, without going backwards.
            var held = clock.Current.Value;
            for (var i = 0; i < 90; i++, tick++, time += Dt)
            {
                clock.OnStateReceived(tick, time);
                Assert.That(clock.Advance(time, frame++).Value, Is.GreaterThanOrEqualTo(held));
            }

            Assert.That(clock.Resyncs, Is.EqualTo(1));
            Assert.That(clock.NewestTick - clock.Current.Value, Is.InRange(2.5d, 3.5d));
        }

        [Test]
        public void Clock_Reset_AcceptsAStreamThatStartsAgainAtZero()
        {
            var clock = new RemoteViewClock(TickRate, 3d);
            clock.OnStateReceived(5000, 10d);
            clock.Advance(10d, 1);
            clock.Reset();
            Assert.That(clock.IsRunning, Is.False);
            clock.OnStateReceived(10, 20d);
            Assert.That(clock.NewestTick, Is.EqualTo(10u));
            Assert.That(clock.Advance(20d, 2).Value, Is.EqualTo(7d).Within(1e-6));
        }
    }
}
