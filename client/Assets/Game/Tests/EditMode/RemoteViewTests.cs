using System.Collections.Generic;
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
            Assert.That(buffer.Add(10, new Vector3(10f, 0f, 0f), 0f), Is.True);
            Assert.That(buffer.Add(12, new Vector3(12f, 0f, 0f), 0f), Is.True);
            Assert.That(buffer.Add(11, new Vector3(11f, 0f, 0f), 0f), Is.True); // reordered
            Assert.That(buffer.Add(12, new Vector3(99f, 0f, 0f), 0f), Is.False); // duplicate
            Assert.That(buffer.Count, Is.EqualTo(3));
            Assert.That(buffer.TrySample(new ViewTime(11, 0.5f), out var feet, out _, out var exact), Is.True);
            Assert.That(exact, Is.True);
            Assert.That(feet.x, Is.EqualTo(11.5f));

            buffer.Add(13, new Vector3(13f, 0f, 0f), 0f);
            buffer.Add(14, new Vector3(14f, 0f, 0f), 0f); // full: 10 is dropped
            Assert.That(buffer.Count, Is.EqualTo(4));
            Assert.That(buffer.OldestTick, Is.EqualTo(11u));
            Assert.That(buffer.NewestTick, Is.EqualTo(14u));

            Assert.That(buffer.Add(9, new Vector3(9f, 0f, 0f), 0f), Is.False); // older than everything in a full buffer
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

        [Test]
        public void PoseQuantization_RoundsToTheGrid_ExactlyAndRepeatably()
        {
            var feet = new Vector3(123.4567f, 1.0001f, -987.6543f);
            var quantized = PoseQuantization.Quantize(feet);
            Assert.That(Vector3.Distance(quantized, feet), Is.LessThanOrEqualTo(PoseQuantization.Step * 0.87f));
            Assert.That(PoseQuantization.Quantize(quantized), Is.EqualTo(quantized), "quantizing twice changes nothing");
            Assert.That(PoseQuantization.FromGrid(PoseQuantization.ToGrid(quantized)), Is.EqualTo(quantized));
            Assert.That(PoseQuantization.ToGrid(new Vector3(float.NaN, 1e12f, -1e12f)),
                Is.EqualTo(new Vector3Int(0, PoseQuantization.MaxGrid, -PoseQuantization.MaxGrid)));

            Assert.That(PoseQuantization.QuantizeYaw(90f), Is.EqualTo(90f));
            Assert.That(PoseQuantization.QuantizeYaw(-90f), Is.EqualTo(270f));
            Assert.That(Mathf.Abs(Mathf.DeltaAngle(PoseQuantization.QuantizeYaw(12.3456f), 12.3456f)), Is.LessThan(0.01f));
        }

        [Test]
        public void PoseQuantization_TakeChunk_SplitsByCountAndOffsetRange()
        {
            QuantizedPose At(int id, float x) => new QuantizedPose { ObjectId = id, Feet = PoseQuantization.ToGrid(new Vector3(x, 0f, 0f)) };

            // Two players 88 m on either side of the receiver fit one message (+-256 m from the first entry).
            Assert.That(PoseQuantization.FitsOffset(At(0, 88f).Feet, At(0, -88f).Feet), Is.True);
            Assert.That(PoseQuantization.FitsOffset(At(0, 300f).Feet, At(0, 0f).Feet), Is.False);

            var pending = new List<QuantizedPose> { At(1, 0f), At(2, 10f), At(3, 400f), At(4, -20f), At(5, 30f), At(6, 410f) };
            var chunk = new List<QuantizedPose>();
            Assert.That(PoseQuantization.TakeChunk(pending, chunk, 3), Is.EqualTo(3));
            Assert.That(chunk.ConvertAll(p => p.ObjectId), Is.EqualTo(new[] { 1, 2, 4 }), "the far ones wait, the order stays");
            Assert.That(pending.ConvertAll(p => p.ObjectId), Is.EqualTo(new[] { 3, 5, 6 }));
            Assert.That(PoseQuantization.TakeChunk(pending, chunk, 3), Is.EqualTo(2));
            Assert.That(chunk.ConvertAll(p => p.ObjectId), Is.EqualTo(new[] { 3, 6 }));
            Assert.That(PoseQuantization.TakeChunk(pending, chunk, 3), Is.EqualTo(1));
            Assert.That(chunk[0].ObjectId, Is.EqualTo(5));
            Assert.That(PoseQuantization.TakeChunk(pending, chunk, 3), Is.EqualTo(0));
            Assert.That(chunk, Is.Empty);
        }

        [Test]
        public void PitchQuantization_CoversMinus90To90_InHalfAStep_ExactlyAndRepeatably()
        {
            var step = 180f / 255f;
            Assert.That(PoseQuantization.UnpackPitch(0), Is.EqualTo(-90f));
            Assert.That(PoseQuantization.UnpackPitch(255), Is.EqualTo(90f).Within(1e-4f));
            for (var pitch = -90f; pitch <= 90f; pitch += 0.37f)
            {
                var quantized = PoseQuantization.QuantizePitch(pitch);
                Assert.That(Mathf.Abs(quantized - pitch), Is.LessThanOrEqualTo(step * 0.5f + 1e-4f), pitch.ToString());
                Assert.That(PoseQuantization.QuantizePitch(quantized), Is.EqualTo(quantized), "quantizing twice changes nothing");
            }

            Assert.That(PoseQuantization.PackPitch(-200f), Is.EqualTo(0), "clamped");
            Assert.That(PoseQuantization.PackPitch(200f), Is.EqualTo(255));
            Assert.That(PoseQuantization.PackPitch(float.NegativeInfinity), Is.EqualTo(0));
            Assert.That(Mathf.Abs(PoseQuantization.QuantizePitch(float.NaN)), Is.LessThanOrEqualTo(step * 0.5f + 1e-4f), "NaN = level");
            Assert.That(PoseQuantization.PackPitch(70f), Is.GreaterThan(PoseQuantization.PackPitch(-60f)), "monotonic");
        }

        [Test]
        public void PoseFlags_PackAndRead_EveryCombination()
        {
            foreach (var posture in new[] { Posture.Stand, Posture.Crouch, Posture.Prone })
            {
                for (var bits = 0; bits < 16; bits++)
                {
                    bool aiming = (bits & 1) != 0, airborne = (bits & 2) != 0, vaulting = (bits & 4) != 0, sprinting = (bits & 8) != 0;
                    var flags = PoseFlagBits.Pack(posture, aiming, airborne, vaulting, sprinting);
                    var sample = new PoseSample { Flags = flags };
                    Assert.That(sample.Posture, Is.EqualTo(posture));
                    Assert.That(sample.Aiming, Is.EqualTo(aiming));
                    Assert.That(sample.Airborne, Is.EqualTo(airborne));
                    Assert.That(PoseFlagBits.Has(flags, PoseFlags.Vaulting), Is.EqualTo(vaulting));
                    Assert.That(sample.Sprinting, Is.EqualTo(sprinting));
                    Assert.That(flags & ~PoseFlags.Known, Is.EqualTo(PoseFlags.None), "spare bits stay clear");
                }
            }

            Assert.That(PoseFlagBits.GetPosture((PoseFlags)3), Is.EqualTo(Posture.Stand), "the unused posture value");
            Assert.That(PoseFlagBits.Pack((Posture)7, false, false, false, false), Is.EqualTo(PoseFlags.None));
            var dequantized = PoseQuantization.Dequantize(5, new QuantizedPose { Flags = (PoseFlags)0xFF });
            Assert.That(dequantized.Flags, Is.EqualTo(PoseFlags.Known), "spare bits from the wire are dropped");
        }

        [Test]
        public void PoseInterpolation_Discrete_SwitchesHalfWay()
        {
            Assert.That(PoseInterpolation.Discrete(Posture.Stand, Posture.Crouch, 0f), Is.EqualTo(Posture.Stand));
            Assert.That(PoseInterpolation.Discrete(Posture.Stand, Posture.Crouch, 0.49f), Is.EqualTo(Posture.Stand));
            Assert.That(PoseInterpolation.Discrete(Posture.Stand, Posture.Crouch, 0.5f), Is.EqualTo(Posture.Crouch));
            Assert.That(PoseInterpolation.Discrete(Posture.Stand, Posture.Crouch, 0.51f), Is.EqualTo(Posture.Crouch));
            Assert.That(PoseInterpolation.Pitch(-10f, 30f, 0.25f), Is.EqualTo(0f));
        }

        [Test]
        public void PoseBuffer_InterpolatesPitch_AndSwitchesFlagsHalfWay()
        {
            var crouchAiming = PoseFlagBits.Pack(Posture.Crouch, true, false, false, false);
            var buffer = new PoseBuffer();
            buffer.Add(new PoseSample { Tick = 10, Feet = Vector3.zero, Yaw = 0f, Pitch = -10f, Flags = PoseFlags.None });
            buffer.Add(new PoseSample { Tick = 11, Feet = Vector3.right, Yaw = 90f, Pitch = 30f, Flags = crouchAiming });
            buffer.Add(new PoseSample { Tick = 13, Feet = Vector3.right * 3f, Yaw = 90f, Pitch = 50f, Flags = PoseFlags.Airborne });

            Assert.That(buffer.TrySample(new ViewTime(10, 0.49f), out PoseSample before, out var exact), Is.True);
            Assert.That(exact, Is.True);
            Assert.That(before.Pitch, Is.EqualTo(PoseInterpolation.Pitch(-10f, 30f, 0.49f)));
            Assert.That(before.Feet, Is.EqualTo(PoseInterpolation.Feet(Vector3.zero, Vector3.right, 0.49f)));
            Assert.That(before.Posture, Is.EqualTo(Posture.Stand));
            Assert.That(before.Aiming, Is.False);

            buffer.TrySample(new ViewTime(10, 0.51f), out PoseSample after, out _);
            Assert.That(after.Posture, Is.EqualTo(Posture.Crouch));
            Assert.That(after.Aiming, Is.True);

            // Tick 12 is missing: the bridge uses the same rule at the bridged fraction (12.0 is half-way 11..13).
            buffer.TrySample(new ViewTime(11, 0.9f), out PoseSample bridgedBefore, out exact);
            Assert.That(exact, Is.False);
            Assert.That(bridgedBefore.Flags, Is.EqualTo(crouchAiming));
            buffer.TrySample(new ViewTime(12, 0.1f), out PoseSample bridgedAfter, out _);
            Assert.That(bridgedAfter.Flags, Is.EqualTo(PoseFlags.Airborne));
            Assert.That(bridgedAfter.Pitch, Is.EqualTo(PoseInterpolation.Pitch(30f, 50f, 0.55f)).Within(1e-4f));

            // Outside the received range every field holds.
            buffer.TrySample(new ViewTime(20, 0.3f), out PoseSample held, out _);
            Assert.That(held.Pitch, Is.EqualTo(50f));
            Assert.That(held.Flags, Is.EqualTo(PoseFlags.Airborne));
        }
    }
}
