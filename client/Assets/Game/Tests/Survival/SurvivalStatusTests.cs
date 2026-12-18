using System;
using NUnit.Framework;
using static Game.Survival.Tests.SurvivalItems;

namespace Game.Survival.Tests
{
    /// <summary>ADR 023 S7: the owner's status message, when it is sent, and the client's copy.</summary>
    public sealed class SurvivalStatusTests
    {
        private static SurvivalStatus Sample => new SurvivalStatus
        {
            Food = 734, Water = 12, Flags = SurvivalFlags.Bleeding | SurvivalFlags.Thirsty, UseItem = 21,
            UseStartTick = 0xA1B2C3D4u, UseTicks = 180,
        };

        [TearDown]
        public void TearDown() => ClientSurvival.Clear();

        [Test]
        public void TheBytes_GoThereAndBack()
        {
            var bytes = new byte[SurvivalStatusCodec.Size + 3];
            Assert.That(SurvivalStatusCodec.Write(Sample, bytes, 3), Is.EqualTo(SurvivalStatusCodec.Size));
            Assert.That(SurvivalStatusCodec.TryRead(bytes, 3, SurvivalStatusCodec.Size, out var read));
            Assert.That(read, Is.EqualTo(Sample));

            Assert.That(SurvivalStatusCodec.Write(SurvivalStatus.Healthy, bytes), Is.EqualTo(SurvivalStatusCodec.Size));
            Assert.That(SurvivalStatusCodec.TryRead(bytes, 0, bytes.Length, out read));
            Assert.That(read, Is.EqualTo(SurvivalStatus.Healthy));
            Assert.That((read.IsUsing, read.IsBleeding), Is.EqualTo((false, false)));
        }

        [Test]
        public void TheLayout_IsFixed()
        {
            var bytes = new byte[SurvivalStatusCodec.Size];
            SurvivalStatusCodec.Write(Sample, bytes);
            Assert.That(bytes, Is.EqualTo(new byte[]
            {
                SurvivalStatusCodec.Version, 0xDE, 0x02, 0x0C, 0x00, 0x05, 0x15, 0x00, 0xD4, 0xC3, 0xB2, 0xA1, 0xB4, 0x00,
            }));
            Assert.That(SurvivalStatusCodec.Size, Is.EqualTo(14));
        }

        [Test]
        public void ShortOrStrangeBytes_AreRefused_AndNeverReadPastTheEnd()
        {
            var good = new byte[SurvivalStatusCodec.Size];
            SurvivalStatusCodec.Write(Sample, good);

            Assert.That(SurvivalStatusCodec.TryRead(null, 0, 14, out _), Is.False);
            Assert.That(SurvivalStatusCodec.TryRead(good, 0, 13, out _), Is.False);
            Assert.That(SurvivalStatusCodec.TryRead(good, 1, 14, out _), Is.False, "the array is shorter than offset + size");
            Assert.That(SurvivalStatusCodec.TryRead(good, -1, 14, out _), Is.False);
            Assert.That(SurvivalStatusCodec.Write(Sample, new byte[13]), Is.Zero);

            Assert.That(Read(b => b[0] = SurvivalStatusCodec.Version + 1), Is.False, "another version");
            Assert.That(Read(b => b[1] = 0xE9, b => b[2] = 0x03), Is.False, "food 1001");
            Assert.That(Read(b => b[3] = 0xE9, b => b[4] = 0x03), Is.False, "water 1001");
            Assert.That(Read(b => b[5] = 8), Is.False, "an unknown mark");
            Assert.That(Read(b => b[6] = 0xFE, b => b[7] = 0xFF), Is.False, "item -2");
            Assert.That(Read(b => b[6] = 0xFF, b => b[7] = 0xFF), Is.False, "no item, but a length");
            Assert.That(Read(b => b[12] = 0, b => b[13] = 0), Is.False, "an item, but no length");
            Assert.That(Read(b => b[5] = 7), Is.True, "every mark");

            bool Read(params Action<byte[]>[] change)
            {
                var bytes = (byte[])good.Clone();
                foreach (var c in change)
                {
                    c(bytes);
                }

                return SurvivalStatusCodec.TryRead(bytes, 0, bytes.Length, out _);
            }

            var random = new Random(23);
            for (var i = 0; i < 2000; i++)
            {
                var noise = new byte[random.Next(0, 20)];
                random.NextBytes(noise);
                if (noise.Length > 0 && random.Next(2) == 0)
                {
                    noise[0] = SurvivalStatusCodec.Version;
                }

                Assert.DoesNotThrow(() => SurvivalStatusCodec.TryRead(noise, 0, noise.Length, out _));
            }
        }

        [Test]
        public void TheStatus_ShowsTheServersState()
        {
            var state = SurvivalState.Saved(0, 0, true);
            var status = SurvivalStatus.Of(state);
            Assert.That((status.Food, status.Water, status.Flags, status.UseItem, status.UseTicks),
                Is.EqualTo(((ushort)0, (ushort)0, SurvivalFlags.All, (short)-1, (ushort)0)));

            UseRules.Begin(ref state, 12, Medkit, 500u, Guid.NewGuid(), 3u);
            status = SurvivalStatus.Of(state);
            Assert.That((status.UseItem, status.UseStartTick, status.UseTicks), Is.EqualTo(((short)12, 500u, (ushort)180)));
            var bytes = new byte[SurvivalStatusCodec.Size];
            SurvivalStatusCodec.Write(status, bytes);
            Assert.That(SurvivalStatusCodec.TryRead(bytes, 0, bytes.Length, out var read) && read.Equals(status));
        }

        [Test]
        public void ItIsSent_OnAChangedMarkOrUse_OrAWholePercent()
        {
            var before = SurvivalStatus.Healthy;
            before.Food = 735;
            before.Water = 400;
            var next = before;
            Assert.That(SurvivalStatus.ShouldSend(before, next), Is.False);

            next.Food = 731;
            Assert.That(SurvivalStatus.ShouldSend(before, next), Is.False, "still 73 %");
            next.Food = 729;
            Assert.That(SurvivalStatus.ShouldSend(before, next), Is.True, "72 %");

            next = before;
            next.Water = 399;
            Assert.That(SurvivalStatus.ShouldSend(before, next), Is.True, "39 %");

            next = before;
            next.Flags = SurvivalFlags.Bleeding;
            Assert.That(SurvivalStatus.ShouldSend(before, next), Is.True);

            next = before;
            next.UseItem = 3;
            next.UseTicks = 90;
            next.UseStartTick = 10u;
            Assert.That(SurvivalStatus.ShouldSend(before, next), Is.True);
            var again = next;
            again.UseStartTick = 400u;
            Assert.That(SurvivalStatus.ShouldSend(next, again), Is.True, "the same item again");
        }

        [Test]
        public void TheClientsCopy_TellsOnlyWhatIsNew()
        {
            var changes = 0;
            void Count() => changes++;
            ClientSurvival.Changed += Count;
            try
            {
                Assert.That((ClientSurvival.HasStatus, ClientSurvival.Status), Is.EqualTo((false, SurvivalStatus.Healthy)));
                ClientSurvival.Set(SurvivalStatus.Healthy);
                Assert.That((ClientSurvival.HasStatus, changes), Is.EqualTo((true, 1)), "the first one counts");
                ClientSurvival.Set(SurvivalStatus.Healthy);
                Assert.That(changes, Is.EqualTo(1));
                ClientSurvival.Set(Sample);
                Assert.That((ClientSurvival.Status, changes), Is.EqualTo((Sample, 2)));
                ClientSurvival.Clear();
                Assert.That((ClientSurvival.HasStatus, ClientSurvival.Status, changes), Is.EqualTo((false, SurvivalStatus.Healthy, 3)));
                ClientSurvival.Clear();
                Assert.That(changes, Is.EqualTo(3));
            }
            finally
            {
                ClientSurvival.Changed -= Count;
            }
        }
    }
}
