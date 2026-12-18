using System.Collections.Generic;
using System.Linq;
using Game.Net.Combat;
using NUnit.Framework;
using UnityEngine;

namespace Game.Inventory.Tests
{
    public sealed class InventoryCodecTests
    {
        private static byte[] Bytes(InventoryMessage m)
        {
            var writer = new ListWriter { Bytes = new List<byte>() };
            InventoryCodec.Write(ref writer, m);
            return writer.Bytes.ToArray();
        }

        private static InventoryMessage Example()
        {
            var m = new InventoryMessage
            {
                Reset = true, HasWorld = true, CellX = -2, CellZ = 1, HasOpen = true, OpenReset = true, OpenHandle = 70000u,
                OpenSlots = 20,
            };
            m.Own.Add(new InventoryMessage.OwnSlot
            {
                Place = InventoryPlace.Equipment, Slot = 2,
                Item = new ItemView { Handle = 5, Item = 3, Quantity = 1, Durability = 900, LoadedRounds = 12 },
            });
            m.Own.Add(new InventoryMessage.OwnSlot { Place = InventoryPlace.Backpack, Slot = 7 });
            m.Enters.Add(new GroundView
            {
                Handle = 12, Kind = GroundKind.Item, Item = 4, Quantity = 30,
                Position = InventoryCodec.Quantize(new Vector3(-70.123f, 1.5f, 45.678f)),
            });
            m.Enters.Add(new GroundView
            {
                Handle = 13, Kind = GroundKind.Body, Item = -1, Quantity = 1, Position = InventoryCodec.Quantize(new Vector3(-60f, 0f, 60f)),
            });
            m.Leaves.Add(3);
            m.Open.Add(new InventoryMessage.OwnSlot
            {
                Place = InventoryPlace.Open, Slot = 19, Item = new ItemView { Handle = 9, Item = 1, Quantity = 60 },
            });
            m.Replies.Add(new InventoryMessage.Reply { Id = 200, Result = InventoryReply.TooFar });
            m.Replies.Add(new InventoryMessage.Reply { Id = 201, Result = InventoryReply.Done, Amount = 17 });
            return m;
        }

        [Test]
        public void AMessage_ComesBackAsItWas()
        {
            var sent = Example();
            var reader = new ListReader { Bytes = Bytes(sent) };
            var got = new InventoryMessage();
            Assert.That(InventoryCodec.Read(ref reader, got));
            Assert.That(reader.Remaining, Is.Zero);
            Assert.That((got.Reset, got.HasWorld, got.CellX, got.CellZ), Is.EqualTo((true, true, -2, 1)));
            Assert.That((got.HasOpen, got.OpenReset, got.OpenHandle, got.OpenSlots), Is.EqualTo((true, true, 70000u, (byte)20)));
            Assert.That(got.Own, Is.EqualTo(sent.Own));
            Assert.That(got.Open, Is.EqualTo(sent.Open));
            Assert.That(got.Enters, Is.EqualTo(sent.Enters));
            Assert.That(got.Leaves, Is.EqualTo(sent.Leaves));
            Assert.That(got.Replies, Is.EqualTo(sent.Replies));
        }

        private static InventoryMessage Trade()
        {
            var m = new InventoryMessage { HasTrade = true };
            var t = m.Trade;
            (t.AskedBy, t.Asking, t.Partner, t.Number) = (-1, 7, 300, 123456u);
            (t.MineConfirmed, t.TheirsConfirmed, t.Carrying) = (true, false, true);
            (t.Ended, t.EndedTheirs) = (TradeEnd.NoRoom, true);
            t.Mine.AddRange(new uint[] { 5, 70000, 1 });
            t.Theirs.Add(new TradeItem { Item = 3, Quantity = 1, Durability = 80, LoadedRounds = 12, LoadedAmmo = 2 });
            t.Theirs.Add(new TradeItem { Item = 1, Quantity = 60, LoadedAmmo = -1 });
            return m;
        }

        /// <summary>ADR 021: the trade rides on the inventory message and comes back exactly.</summary>
        [Test]
        public void ATrade_ComesBackAsItWas()
        {
            var sent = Trade();
            var reader = new ListReader { Bytes = Bytes(sent) };
            var got = new InventoryMessage();
            Assert.That(InventoryCodec.Read(ref reader, got));
            Assert.That(reader.Remaining, Is.Zero);
            Assert.That(got.HasTrade);
            var (a, b) = (sent.Trade, got.Trade);
            Assert.That((b.AskedBy, b.Asking, b.Partner, b.Number), Is.EqualTo((a.AskedBy, a.Asking, a.Partner, a.Number)));
            Assert.That((b.MineConfirmed, b.TheirsConfirmed, b.Carrying, b.Ended, b.EndedTheirs),
                Is.EqualTo((a.MineConfirmed, a.TheirsConfirmed, a.Carrying, a.Ended, a.EndedTheirs)));
            Assert.That(b.Mine, Is.EqualTo(a.Mine));
            Assert.That(b.Theirs, Is.EqualTo(a.Theirs));
            Assert.That(new InventoryMessage().IsEmpty && !sent.IsEmpty);
            sent.Clear();
            Assert.That(sent.IsEmpty && sent.Trade.Mine.Count == 0);
        }

        [Test]
        public void ABrokenTrade_IsRefused_WithoutReadingPastTheEnd()
        {
            var bytes = Bytes(Trade());
            for (var cut = 0; cut < bytes.Length; cut++)
            {
                var reader = new ListReader { Bytes = bytes.Take(cut).ToArray() };
                Assert.That(InventoryCodec.Read(ref reader, new InventoryMessage()), Is.False, $"{cut} of {bytes.Length} bytes");
            }

            var tooMany = Trade();
            for (var i = 0; i < TradeRules.MaxOffers; i++)
            {
                tooMany.Trade.Mine.Add(9);
            }

            var long_ = new ListReader { Bytes = Bytes(tooMany) };
            Assert.That(InventoryCodec.Read(ref long_, new InventoryMessage()), Is.False, "more than 12 on one side");
        }

        private static InventoryMessage Stash()
        {
            var m = new InventoryMessage { HasOpen = true, OpenReset = true, OpenHandle = 4u, OpenSlots = 254, OpenIsStash = true, OpenUsable = 200 };
            m.Open.Add(new InventoryMessage.OwnSlot
            {
                Place = InventoryPlace.Open, Slot = 253, Item = new ItemView { Handle = 9, Item = 1, Quantity = 60 },
            });
            foreach (var why in new[] { StashLock.NeedsUpdate, StashLock.NeedsRoom, StashLock.Broken })
            {
                m.Open.Add(new InventoryMessage.OwnSlot { Place = InventoryPlace.Open, Slot = (byte)why, Lock = why });
            }

            m.Open.Add(new InventoryMessage.OwnSlot { Place = InventoryPlace.Open, Slot = 12 });
            return m;
        }

        [Test]
        public void TheStash_ComesBackAsItWas_WithItsLimitAndWhatIsLocked()
        {
            var sent = Stash();
            var reader = new ListReader { Bytes = Bytes(sent) };
            var got = new InventoryMessage();
            Assert.That(InventoryCodec.Read(ref reader, got));
            Assert.That(reader.Remaining, Is.Zero);
            Assert.That((got.OpenIsStash, got.OpenSlots, got.OpenUsable), Is.EqualTo((true, (byte)254, (byte)200)));
            Assert.That(got.Open, Is.EqualTo(sent.Open));
            Assert.That(got.Open.Select(s => s.Lock), Is.EqualTo(sent.Open.Select(s => s.Lock)));

            // Read into the same object, the next message is no stash any more.
            reader = new ListReader { Bytes = Bytes(Example()) };
            Assert.That(InventoryCodec.Read(ref reader, got));
            Assert.That((got.OpenIsStash, got.OpenUsable), Is.EqualTo((false, (byte)0)));
        }

        [Test]
        public void TruncatedOrRandomBytes_NeverThrow([Values] bool stash)
        {
            var bytes = Bytes(stash ? Stash() : Example());
            for (var length = 0; length < bytes.Length; length++)
            {
                var reader = new ListReader { Bytes = bytes.Take(length).ToArray() };
                Assert.That(InventoryCodec.Read(ref reader, new InventoryMessage()), Is.False, $"{length} of {bytes.Length} bytes");
            }

            var random = new System.Random(7);
            for (var i = 0; i < 5000; i++)
            {
                var noise = new byte[random.Next(40)];
                random.NextBytes(noise);
                var reader = new ListReader { Bytes = noise };
                InventoryCodec.Read(ref reader, new InventoryMessage());
                reader = new ListReader { Bytes = noise };
                InventoryCodec.ReadRequest(ref reader, out _);
                LoadoutChangeCodec.TryRead(noise, TestMatch.Content, out _);
                LoadoutChangeCodec.TryReadSpawn(noise, TestMatch.Content, out _, out _);
            }
        }

        [Test]
        public void TheEverydayMessages_AreSmall()
        {
            var request = new ListWriter { Bytes = new List<byte>() };
            InventoryCodec.WriteRequest(ref request, new InventoryRequest { Id = 1, Kind = InventoryRequestKind.Pickup, Handle = 1500 });
            Assert.That(request.Bytes.Count, Is.LessThanOrEqualTo(6));

            var gone = new InventoryMessage { HasWorld = true };
            gone.Leaves.Add(1500);
            Assert.That(Bytes(gone).Length, Is.LessThanOrEqualTo(8));

            var there = new InventoryMessage { HasWorld = true };
            there.Enters.Add(new GroundView { Handle = 1500, Item = 5, Quantity = 30, Position = new Vector3(12f, 0f, 30f) });
            Assert.That(Bytes(there).Length, Is.LessThanOrEqualTo(18));
        }

        [Test]
        public void ALoadoutChange_ComesBackAsItWas()
        {
            var content = TestMatch.Content;
            Assert.That(content.TryGet(0, out var gun));
            gun.Magazine = 7;
            var sent = new LoadoutChange { Tick = 123456u };
            sent.Slots.Add(new LoadoutChange.SlotChange { Slot = 2, Entry = gun, From = LoadoutChange.NotFromSlot });
            sent.Slots.Add(new LoadoutChange.SlotChange { Slot = 0, From = 1 });
            sent.Slots.Add(new LoadoutChange.SlotChange { Slot = 1, From = LoadoutChange.NotFromSlot });
            sent.Reserves.Add(new LoadoutChange.ReserveChange { AmmoKey = 1, Delta = -300 });

            var bytes = LoadoutChangeCodec.Write(sent);
            Assert.That(LoadoutChangeCodec.TryRead(bytes, content, out var got));
            Assert.That(got.Tick, Is.EqualTo(sent.Tick));
            Assert.That(got.Slots.Count, Is.EqualTo(3));
            Assert.That((got.Slots[0].Slot, got.Slots[0].Entry.WeaponIndex, got.Slots[0].Entry.Magazine),
                Is.EqualTo(((byte)2, gun.WeaponIndex, (byte)7)));
            Assert.That((got.Slots[1].Slot, got.Slots[1].From), Is.EqualTo(((byte)0, (sbyte)1)));
            Assert.That(got.Slots[2].Entry.HasWeapon, Is.False);
            Assert.That(got.Reserves, Is.EqualTo(sent.Reserves));
            for (var length = 0; length < bytes.Length; length++)
            {
                Assert.That(LoadoutChangeCodec.TryRead(bytes.Take(length).ToArray(), content, out _), Is.False);
            }
        }
    }
}
