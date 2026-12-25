using System;
using System.Collections.Generic;
using System.Linq;
using Game.Net;
using Game.Weather;
using NUnit.Framework;

namespace Game.Tests.Weather
{
    /// <summary>The clock of the world from the tick, and its bytes (ADR 048 D1).</summary>
    public sealed class DayStateTests
    {
        private const uint Minute = 60 * NetworkTimings.ServerTickRate;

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

        private static byte[] Bytes(in DayState state)
        {
            var writer = new Writer { Bytes = new List<byte>() };
            DayCodec.Write(ref writer, state);
            return writer.Bytes.ToArray();
        }

        private static bool Read(byte[] bytes, out DayState state)
        {
            var reader = new Reader { Bytes = bytes };
            return DayCodec.TryRead(ref reader, out state);
        }

        /// <summary>How far apart two times are, minutes, also over midnight.</summary>
        internal static double Apart(double a, double b) => Math.Abs(DayState.Wrap(a - b + DayState.Day / 2, DayState.Day) - DayState.Day / 2);

        private static DayState From(double hour, bool runs = true, uint tick = 1000) => DayState.None.MoveTo(tick, hour * 60d, 0, runs, false);

        [Test]
        public void LightAndNight_EachHaveTheirSpeed()
        {
            var state = From(6); // an hour of light, twenty minutes of night
            Assert.That(state.At(1000), Is.EqualTo(360d).Within(0.03));
            Assert.That(state.At(1000 + 30 * Minute), Is.EqualTo(13 * 60d).Within(0.05), "half of the light");
            Assert.That(state.At(1000 + 60 * Minute), Is.EqualTo(20 * 60d).Within(0.05));
            Assert.That(state.At(1000 + 70 * Minute), Is.EqualTo(60d).Within(0.05), "half of the night");
            Assert.That(state.At(1000 + 80 * Minute), Is.EqualTo(360d).Within(0.05), "a whole day");
            Assert.That(Apart(state.At(1000 + 800 * Minute), 360d), Is.LessThan(0.05), "and ten");
        }

        [Test]
        public void ItNeverGoesBack_AndNeverJumps()
        {
            var state = From(23.9);
            var before = state.At(1000);
            for (var tick = 1000u; tick < 1000 + 90 * Minute; tick += 30)
            {
                var now = state.At(tick);
                var step = DayState.Wrap(now - before, DayState.Day);
                Assert.That(step, Is.LessThan(0.6), $"tick {tick}");
                before = now;
            }
        }

        [Test]
        public void AStandingClock_Stands() => Assert.That(From(21.5, runs: false).At(1000 + 500 * Minute), Is.EqualTo(21.5 * 60).Within(0.03));

        [Test]
        public void ItMovesTheShortWayRound_AndThenGoesOn()
        {
            var back = From(14, runs: false).MoveTo(5000, 12 * 60, 300, true, true);
            Assert.That(back.At(5000), Is.EqualTo(14 * 60).Within(0.05));
            Assert.That(back.At(5150), Is.EqualTo(13 * 60).Within(0.05));
            Assert.That(back.IsMoving(5299) && !back.IsMoving(5300));
            Assert.That(back.At(5300), Is.EqualTo(12 * 60).Within(0.05));
            Assert.That(back.At(5300 + Minute), Is.EqualTo(12 * 60 + 14).Within(0.05), "840 minutes of light in 60");
            var overMidnight = From(23, runs: false).MoveTo(5000, 60, 300, false, true);
            Assert.That(Apart(overMidnight.At(5150), 0), Is.LessThan(0.05));
        }

        [Test]
        public void OtherLengths_ChangeTheSpeed_AndNotTheTime()
        {
            var state = From(10);
            var tick = 1000 + 7 * Minute;
            var other = state.WithLengths(tick, 240, 5);
            Assert.That(other.At(tick), Is.EqualTo(state.At(tick)).Within(0.03));
            Assert.That(other.At(tick + Minute) - other.At(tick), Is.EqualTo(840d / 240).Within(0.03));
            // In the middle of a move the move goes on.
            var moving = state.MoveTo(tick, 15 * 60, 900, true, true);
            var changed = moving.WithLengths(tick + 300, 30, 30);
            Assert.That(changed.At(tick + 300), Is.EqualTo(moving.At(tick + 300)).Within(1e-6));
            Assert.That(changed.At(tick + 900), Is.EqualTo(15 * 60).Within(0.03));
        }

        [Test]
        public void ManyChangesInsideOneAnother_NeverJump_AndTheBytesSayTheSame()
        {
            var random = new Random(48);
            var state = From(12);
            uint tick = 1000;
            for (var i = 0; i < 500; i++)
            {
                tick += (uint)random.Next(1, 4000);
                var before = state.At(tick);
                var last = state.Revision;
                state = random.Next(3) == 0
                    ? state.WithLengths(tick, DayChoices.LightMinutes[random.Next(10)], DayChoices.NightMinutes[random.Next(10)])
                    : state.MoveTo(tick, random.Next(24) * 60, (ushort)random.Next(0, 9000), random.Next(2) == 0, true);
                Assert.That(state.Revision, Is.Not.EqualTo(last).And.Not.Zero);
                if (state.LengthTicks > 0) Assert.That(Apart(state.At(tick), before), Is.LessThan(0.03), $"change {i}");
                Assert.That(Read(Bytes(state), out var late) && late.Equals(state));
                Assert.That(late.At(tick + 777), Is.EqualTo(state.At(tick + 777)));
            }
        }

        [Test]
        public void TheTicksMayRunOverTheirEnd()
        {
            var state = From(8, true, uint.MaxValue - 100);
            Assert.That(state.At(Minute - 101d), Is.EqualTo(8 * 60 + 14).Within(0.05));
        }

        [Test]
        public void TheRevision_NeverComesBackToZero()
        {
            var state = DayState.None;
            state.Revision = ushort.MaxValue;
            Assert.That(state.Next().Revision, Is.EqualTo(1));
        }

        [Test]
        public void CutShort_OrWithWhatNobodyWrites_IsRefused()
        {
            var bytes = Bytes(From(9));
            Assert.That(bytes.Length, Is.EqualTo(DayCodec.Size));
            for (var length = 0; length < bytes.Length; length++)
            {
                Assert.That(Read(bytes.Take(length).ToArray(), out _), Is.False, $"{length} bytes");
            }

            // Version, revision 0, flags, no light, no night, too dark, too bright.
            foreach (var changes in new[] { new[] { (0, 9) }, new[] { (1, 0), (2, 0) }, new[] { (13, 4) }, new[] { (14, 0), (15, 0) }, new[] { (17, 255) }, new[] { (18, 49) }, new[] { (18, 201) } })
            {
                var wrong = (byte[])bytes.Clone();
                foreach (var (at, value) in changes) wrong[at] = (byte)value;
                Assert.That(Read(wrong, out _), Is.False, string.Join(", ", changes));
            }
        }

        [Test]
        public void RandomBytes_NeverThrow_AndTheTimeIsATime()
        {
            var random = new Random(7);
            var read = 0;
            for (var i = 0; i < 20000; i++)
            {
                var bytes = new byte[random.Next(10, 25)];
                random.NextBytes(bytes);
                (bytes[0], bytes[9]) = (DayCodec.Version, bytes[9]);
                if (bytes.Length >= 19) (bytes[13], bytes[15], bytes[17], bytes[18]) = ((byte)(bytes[13] & 3), 1, 2, 100);
                if (Read(bytes, out var state))
                {
                    read++;
                    Assert.That(state.At(random.Next()), Is.InRange(0d, 1440d));
                }
            }

            Assert.That(read, Is.GreaterThan(1000));
        }

        [Test]
        public void TheTime_InWords() =>
            Assert.That(new[] { 0d, 425.9, 1439.9, 1440 }.Select(DayState.Words), Is.EqualTo(new[] { "00:00", "07:05", "23:59", "00:00" }));

        // ------------------------------------------------------------------ lightning

        [Test]
        public void Lightning_IsTheSameForAll_NeverTwiceQuickly_AndAsOftenAsWanted()
        {
            foreach (var perMinute in new[] { 1f, 4f, WeatherDefinition.MostFlashes })
            {
                var last = -10000;
                var flashes = 0;
                var wasDark = true;
                const int ticks = 200 * 60 * 30;
                for (var tick = 0; tick < ticks; tick++)
                {
                    var bright = Lightning.At(tick, perMinute);
                    Assert.That(bright, Is.InRange(0f, 1.1f));
                    if (bright > 0f && wasDark)
                    {
                        Assert.That(tick - last, Is.GreaterThan(3.5f * 30), "two flashes close together");
                        (last, flashes) = (tick, flashes + 1);
                    }

                    wasDark = bright <= 0f;
                }

                Assert.That(flashes / 200f, Is.EqualTo(perMinute).Within(0.12f * perMinute + 0.05f));
            }

            Assert.That(Lightning.At(12345, 0f), Is.Zero);
        }

        // ------------------------------------------------------------------ sounds

        [Test]
        public void TheSounds_AreSound_AndTheLoopsHaveNoSeam()
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            foreach (var (name, (samples, rate), loops) in new[]
                     {
                         ("rain", WeatherNoise.Rain(), true), ("roof", WeatherNoise.Roof(), true), ("wind", WeatherNoise.Wind(), true),
                         ("thunder", WeatherNoise.Thunder(true), false), ("far thunder", WeatherNoise.Thunder(false), false),
                     })
            {
                Assert.That(samples.All(s => s >= -1f && s <= 1f), $"{name}: too loud, or no number");
                var loud = Math.Sqrt(samples.Average(s => (double)s * s));
                Assert.That(loud, Is.InRange(0.02, 0.5), name);
                if (loops)
                {
                    // The step over the seam is one like the others.
                    var usual = Enumerable.Range(1, samples.Length - 1).Max(i => Math.Abs(samples[i] - samples[i - 1]));
                    Assert.That(Math.Abs(samples[0] - samples[samples.Length - 1]), Is.LessThanOrEqualTo(usual), name);
                }
                else
                {
                    Assert.That(Math.Abs(samples[samples.Length - 1]), Is.LessThan(0.01f), name);
                }

                TestContext.WriteLine($"{name}: {samples.Length / (float)rate:0.0} s, rms {loud:0.000}");
            }

            TestContext.WriteLine($"all in {clock.ElapsedMilliseconds} ms");
        }
    }
}
