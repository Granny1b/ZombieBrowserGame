using System;
using System.Collections.Generic;
using System.Linq;
using Game.Net;
using Game.Weather;
using NUnit.Framework;

namespace Game.Tests.Weather
{
    /// <summary>The mix from the tick, and its bytes (ADR 044 W1, W2).</summary>
    public sealed class WeatherStateTests
    {
        private struct Writer : IStateByteWriter
        {
            public List<byte> Bytes;
            public void WriteByte(byte value) => Bytes.Add(value);
        }

        private struct Reader : IStateByteReader
        {
            public byte[] Bytes;
            public int At;
            public int Remaining => Bytes.Length - At;
            public byte ReadByte() => Bytes[At++];
        }

        private static byte[] Bytes(in WeatherState state)
        {
            var writer = new Writer { Bytes = new List<byte>() };
            WeatherCodec.Write(ref writer, state);
            return writer.Bytes.ToArray();
        }

        private static bool Read(byte[] bytes, out WeatherState state)
        {
            var reader = new Reader { Bytes = bytes };
            return WeatherCodec.TryRead(ref reader, out state);
        }

        private static float[] Mix(in WeatherState state, double tick, int kinds = 6)
        {
            var mix = new float[kinds];
            state.Mix(tick, mix);
            return mix;
        }

        private static WeatherState To(in WeatherState from, uint tick, byte kind, byte share = 255, ushort length = 300) =>
            from.Next(tick, kind, share, length, false, new float[6]);

        [Test]
        public void AChange_GoesFromOneToTheOther_AndTheSharesAreAlwaysOne()
        {
            var state = To(WeatherState.AllClear, 1000, 1);
            Assert.That(Mix(state, 1000), Is.EqualTo(new[] { 1f, 0f, 0f, 0f, 0f, 0f }));
            Assert.That(Mix(state, 1150)[1], Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(Mix(state, 1300), Is.EqualTo(new[] { 0f, 1f, 0f, 0f, 0f, 0f }));
            Assert.That(Mix(state, 900000), Is.EqualTo(new[] { 0f, 1f, 0f, 0f, 0f, 0f }), "and it stays");
            var before = 0f;
            for (var tick = 1000d; tick <= 1300d; tick += 0.5)
            {
                var mix = Mix(state, tick);
                Assert.That(mix.Sum(), Is.EqualTo(1f).Within(1e-4f));
                Assert.That(mix[1], Is.GreaterThanOrEqualTo(before));
                before = mix[1];
            }
        }

        [Test]
        public void WhoJoinsInTheMiddle_SeesWhatTheOthersSee([Values(0, 1, 50, 100)] int percent)
        {
            var server = To(To(WeatherState.AllClear, 0, 1), 200, 2, 153);
            Assert.That(Read(Bytes(server), out var late));
            var tick = 200d + 3d * percent;
            Assert.That(Mix(late, tick), Is.EqualTo(Mix(server, tick)));
        }

        [Test]
        public void SixtyPercentOvercast_IsSixtyOvercastAndFortyClear()
        {
            var mix = Mix(To(WeatherState.AllClear, 0, 1, 153), 300);
            Assert.That((mix[1], mix[0]), Is.EqualTo((0.6f, 0.4f)));
        }

        [Test]
        public void ManyChangesInsideOneAnother_NeverJump()
        {
            var state = WeatherState.AllClear;
            var random = new Random(5);
            uint tick = 100;
            for (var i = 0; i < 200; i++)
            {
                tick += (uint)random.Next(1, 200);
                var before = Mix(state, tick);
                state = To(state, tick, (byte)random.Next(0, 6), (byte)random.Next(1, 256), (ushort)random.Next(60, 400));
                var after = Mix(state, tick);
                Assert.That(Enumerable.Range(0, state.Parts).Sum(p => state.ShareAt(p)), Is.EqualTo(WeatherState.Whole));
                // Only with more kinds than fit into a message do the small ones move.
                var limit = before.Count(share => share > 0.001f) > WeatherState.MaxParts ? 0.25f : 0.0101f;
                for (var kind = 0; kind < 6; kind++)
                {
                    Assert.That(after[kind], Is.EqualTo(before[kind]).Within(limit), $"change {i}, kind {kind}");
                }

                Assert.That(Read(Bytes(state), out var read) && read.Equals(state));
            }
        }

        [Test]
        public void TheTicksMayRunOverTheirEnd()
        {
            var state = To(WeatherState.AllClear, uint.MaxValue - 100, 1);
            Assert.That(Mix(state, uint.MaxValue - 100.0)[1], Is.EqualTo(0f));
            Assert.That(Mix(state, 49d)[1], Is.EqualTo(0.5f).Within(1e-3f));
            Assert.That(Mix(state, 300d)[1], Is.EqualTo(1f));
        }

        [Test]
        public void AChangeAtOnce_IsThereAtItsTick() => Assert.That(Mix(To(WeatherState.AllClear, 50, 3, 255, 0), 50)[3], Is.EqualTo(1f));

        [Test]
        public void AKindThatThisBuildDoesNotKnow_IsClear() =>
            Assert.That(Mix(To(WeatherState.AllClear, 0, 5), 300, 3), Is.EqualTo(new[] { 1f, 0f, 0f }));

        [Test]
        public void TheRevision_GoesUp_AndNeverBackToZero()
        {
            var state = WeatherState.AllClear;
            state.Revision = ushort.MaxValue;
            Assert.That(To(state, 0, 1).Revision, Is.EqualTo(1));
        }

        [Test]
        public void CutShort_OrOfAnotherVersion_IsRefused()
        {
            var bytes = Bytes(To(To(WeatherState.AllClear, 0, 1), 100, 2));
            Assert.That(bytes.Length, Is.EqualTo(18), "two kinds");
            for (var length = 0; length < bytes.Length; length++)
            {
                Assert.That(Read(bytes.Take(length).ToArray(), out _), Is.False, $"{length} bytes");
            }

            foreach (var (at, value) in new[] { (0, 9), (11, 2), (12, 0), (12, 5), (14, 1) })
            {
                var wrong = (byte[])bytes.Clone();
                wrong[at] = (byte)value;
                Assert.That(Read(wrong, out _), Is.False, $"byte {at} = {value}");
            }
        }

        [Test]
        public void RandomBytes_NeverThrow_AndWhatIsReadAddsUp()
        {
            var random = new Random(44);
            for (var i = 0; i < 20000; i++)
            {
                var bytes = new byte[random.Next(0, 30)];
                random.NextBytes(bytes);
                if (bytes.Length > 12)
                {
                    bytes[0] = WeatherCodec.Version;
                    bytes[11] &= 1;
                    bytes[12] = (byte)random.Next(0, 6);
                }

                if (Read(bytes, out var state))
                {
                    Assert.That(Mix(state, random.Next()).Sum(), Is.EqualTo(1f).Within(1e-3f));
                }
            }
        }
    }
}
