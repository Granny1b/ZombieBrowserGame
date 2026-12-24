using System;
using System.Collections.Generic;
using System.Linq;
using Game.Admin;
using Game.Inventory;
using Game.Net;
using Game.Weapons;
using NUnit.Framework;

namespace Game.Tests.Admin
{
    /// <summary>The bytes of the admin messages: anybody can send any.</summary>
    public sealed class AdminCodecTests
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

        private static readonly AdminAction[] Actions = Enum.GetValues(typeof(AdminAction)).Cast<AdminAction>().Where(a => a != AdminAction.None).ToArray();

        private static byte[] Bytes(in AdminRequest request)
        {
            var writer = new Writer { Bytes = new List<byte>() };
            AdminCodec.WriteRequest(ref writer, request);
            return writer.Bytes.ToArray();
        }

        private static bool Read(byte[] bytes, out AdminRequest request)
        {
            var reader = new Reader { Bytes = bytes };
            return AdminCodec.ReadRequest(ref reader, out request);
        }

        private static AdminRequest Full(AdminAction action) => new AdminRequest
        {
            Action = action, Number = 65000, Player = Guid.NewGuid(), On = true, X = -812.25f, Z = 3.5f, Kind = 4, Count = 10, Minutes = 5256000, Reason = "Gr\u00FC\u00DFe \U0001F9DF",
            World = new WorldSettingRequest { Setting = WorldSettingId.TimeOfDay, Automatic = true, Value = 40000, Strength = 60, Seconds = 600 },
            Seen = 5_000_000_000L, Version = -9, Seconds = 60, Metres = 100, Item = 40001, Amount = 1200, Text = "\u00C5 line", Account = Guid.NewGuid(),
            Changes = new[] { new WeaponChange(3, 1, -70000), new WeaponChange(65535, 24, int.MaxValue) },
        };

        [Test]
        public void EveryRequest_ArrivesAsItWasSent_AndCutShortItDoesNot([ValueSource(nameof(Actions))] AdminAction action)
        {
            var sent = Full(action);
            var bytes = Bytes(sent);
            Assert.That(Read(bytes, out var got));
            Assert.That((got.Action, got.Number), Is.EqualTo((sent.Action, sent.Number)));
            Assert.That(AdminCodec.FieldsOf(action, out var fields));
            if ((fields & AdminCodec.Fields.Player) != 0) Assert.That(got.Player, Is.EqualTo(sent.Player));
            if ((fields & AdminCodec.Fields.On) != 0) Assert.That(got.On);
            if ((fields & AdminCodec.Fields.Place) != 0) Assert.That((got.X, got.Z), Is.EqualTo((sent.X, sent.Z)));
            if ((fields & AdminCodec.Fields.Kind) != 0) Assert.That(got.Kind, Is.EqualTo(sent.Kind));
            if ((fields & AdminCodec.Fields.Count) != 0) Assert.That(got.Count, Is.EqualTo(sent.Count));
            if ((fields & AdminCodec.Fields.World) != 0) Assert.That(got.World, Is.EqualTo(sent.World));
            if ((fields & AdminCodec.Fields.Sentence) != 0) Assert.That((got.Minutes, got.Reason), Is.EqualTo((sent.Minutes, sent.Reason)));
            if ((fields & AdminCodec.Fields.Seen) != 0) Assert.That(got.Seen, Is.EqualTo(sent.Seen));
            if ((fields & AdminCodec.Fields.Version) != 0) Assert.That(got.Version, Is.EqualTo(sent.Version));
            if ((fields & AdminCodec.Fields.Seconds) != 0) Assert.That(got.Seconds, Is.EqualTo(sent.Seconds));
            if ((fields & AdminCodec.Fields.Metres) != 0) Assert.That(got.Metres, Is.EqualTo(sent.Metres));
            if ((fields & AdminCodec.Fields.Item) != 0) Assert.That((got.Item, got.Amount), Is.EqualTo((sent.Item, sent.Amount)));
            if ((fields & AdminCodec.Fields.Text) != 0) Assert.That(got.Text, Is.EqualTo(sent.Text));
            if ((fields & AdminCodec.Fields.Account) != 0) Assert.That(got.Account, Is.EqualTo(sent.Account));
            if ((fields & AdminCodec.Fields.Changes) != 0) Assert.That(got.Changes, Is.EqualTo(sent.Changes));
            for (var length = 0; length < bytes.Length; length++)
            {
                Assert.That(Read(bytes.Take(length).ToArray(), out _), Is.False, $"{length} of {bytes.Length} bytes");
            }
        }

        [Test]
        public void APlaceThatIsNoNumber_IsRefused([Values(float.NaN, float.PositiveInfinity, float.NegativeInfinity)] float value)
        {
            var request = Full(AdminAction.TeleportToPlace);
            request.Z = value;
            Assert.That(Read(Bytes(request), out _), Is.False);
        }

        [Test]
        public void AnyBytes_AreReadWithoutAnError()
        {
            var random = new Random(17);
            var message = new AdminMessage();
            for (var i = 0; i < 20000; i++)
            {
                var bytes = new byte[random.Next(0, i % 4 == 0 ? 400 : 90)];
                random.NextBytes(bytes);
                if (bytes.Length > 0 && i % 2 == 0)
                {
                    bytes[0] = (byte)random.Next(0, Actions.Length + 2);
                }

                if (Read(bytes, out var request))
                {
                    Assert.That(request.Reason.Length, Is.LessThanOrEqualTo(AdminCodec.MaxReasonLength));
                    Assert.That(request.Text.Length, Is.LessThanOrEqualTo(AdminLimits.MessageLength));
                    Assert.That(request.Changes, Is.Not.Null);
                }

                var reader = new Reader { Bytes = bytes };
                if (!AdminCodec.Read(ref reader, message))
                {
                    Assert.That(message.Answers.Count + message.Players.Count + message.Bag.Count + message.Versions.Count + message.Bans.Count + message.Problems.Count, Is.Zero);
                    Assert.That(message.HasBag || message.HasVersions || message.HasBans || message.HasReport, Is.False);
                }

                reader = new Reader { Bytes = bytes };
                AdminCodec.ReadNews(ref reader, out var news);
                Assert.That(news.Text.Length, Is.LessThanOrEqualTo(AdminLimits.MessageLength));
            }
        }

        [Test]
        public void ALongReason_IsCut()
        {
            var request = Full(AdminAction.Ban);
            request.Reason = new string('x', 500);
            Assert.That(Read(Bytes(request), out var got) && got.Reason.Length == AdminCodec.MaxReasonLength);
        }

        /// <summary>More changes than the server takes must arrive as too many, never as a part of them.</summary>
        [TestCase(AdminLimits.Changes)]
        [TestCase(AdminLimits.Changes + 1)]
        [TestCase(5000)]
        public void ManyChanges_AreNotQuietlyCut(int count)
        {
            var request = Full(AdminAction.Publish);
            request.Changes = Enumerable.Range(0, count).Select(i => new WeaponChange(i, 1, i)).ToArray();
            Assert.That(Read(Bytes(request), out var got));
            Assert.That(got.Changes.Length > AdminLimits.Changes, Is.EqualTo(count > AdminLimits.Changes));
            Assert.That(got.Changes.Length, Is.EqualTo(Math.Min(count, 255)));
        }

        [Test]
        public void ARequestWithoutAnything_HasNoNulls()
        {
            Assert.That(Read(Bytes(new AdminRequest { Action = AdminAction.Publish }), out var got) && got.Changes.Length == 0);
            Assert.That(Read(Bytes(new AdminRequest { Action = AdminAction.Say }), out got) && got.Text.Length == 0);
        }

        private static AdminMessage FullNews()
        {
            var sent = new AdminMessage
            {
                HasBag = true, BagOf = Guid.NewGuid(), HasVersions = true, Running = 12, Asked = WeaponVersionLoader.Latest, Newest = 5_000_000_000L,
                HasBans = true, MoreBans = true, HasReport = true, ReportOf = 65000, Published = 13,
            };
            sent.Bag.Add(new CarriedItem(InventoryPlace.Equipment, 1, 300, 1, 30, 900, new WeaponParts(0x0000000504030201UL)));
            sent.Bag.Add(new CarriedItem(InventoryPlace.Backpack, 107, 4, 60, 0, 0, default));
            sent.Versions.Add(new AdminVersion { Id = 5_000_000_000L, PublishedAt = 1798000000 });
            sent.Versions.Add(new AdminVersion { Id = 12 });
            sent.Bans.Add(new AdminBan { Account = Guid.NewGuid(), IsMute = true, Names = "\u00C5sa, Bo", Reason = "words", Until = 253402300799, GivenAt = 1798000000 });
            sent.Bans.Add(new AdminBan { Account = Guid.NewGuid(), Names = string.Empty, Reason = string.Empty });
            sent.Problems.Add("The rifle: it takes too long to kill.");
            return sent;
        }

        private static byte[] Bytes(AdminMessage message)
        {
            var writer = new Writer { Bytes = new List<byte>() };
            AdminCodec.Write(ref writer, message);
            return writer.Bytes.ToArray();
        }

        /// <summary>Alone and beside the list of players: no part may end the reading of the next one.</summary>
        [Test]
        public void EveryPartOfTheNews_ArrivesAsItWasSent_AndCutShortNone([Values] bool withPlayers)
        {
            var sent = FullNews();
            if (withPlayers)
            {
                sent.HasPlayers = true;
                sent.Players.Add(new AdminPlayerInfo { Character = Guid.NewGuid(), Name = "Bob" });
            }

            var bytes = Bytes(sent);
            var got = new AdminMessage();
            var reader = new Reader { Bytes = bytes };
            Assert.That(AdminCodec.Read(ref reader, got) && reader.Remaining == 0);
            Assert.That((got.HasBag, got.HasVersions, got.HasBans, got.HasReport, got.HasPlayers), Is.EqualTo((true, true, true, true, withPlayers)));
            Assert.That(got.BagOf, Is.EqualTo(sent.BagOf));
            Assert.That(got.Bag, Is.EqualTo(sent.Bag));
            Assert.That((got.Running, got.Asked, got.Newest), Is.EqualTo((sent.Running, sent.Asked, sent.Newest)));
            Assert.That(got.Versions, Is.EqualTo(sent.Versions));
            Assert.That(got.MoreBans);
            Assert.That(got.Bans, Is.EqualTo(sent.Bans));
            Assert.That((got.ReportOf, got.Published), Is.EqualTo((sent.ReportOf, sent.Published)));
            Assert.That(got.Problems, Is.EqualTo(sent.Problems));
            for (var length = 0; length < bytes.Length; length++)
            {
                reader = new Reader { Bytes = bytes.Take(length).ToArray() };
                Assert.That(AdminCodec.Read(ref reader, got), Is.False, $"{length} of {bytes.Length} bytes");
                Assert.That(got.HasBag || got.Bans.Count > 0, Is.False);
            }
        }

        [Test]
        public void LongLists_AreCut_AndStillReadable()
        {
            var sent = new AdminMessage { HasVersions = true, HasBans = true, HasReport = true, HasBag = true };
            for (var i = 0; i < 300; i++)
            {
                sent.Versions.Add(new AdminVersion { Id = i });
                sent.Bans.Add(new AdminBan { Names = new string('\u20AC', 300), Reason = new string('\u20AC', 300) });
                sent.Problems.Add(new string('\u20AC', 300));
                sent.Bag.Add(new CarriedItem(InventoryPlace.Backpack, i, 1, 100000, -5, 1, default));
            }

            var got = new AdminMessage();
            var reader = new Reader { Bytes = Bytes(sent) };
            Assert.That(AdminCodec.Read(ref reader, got) && reader.Remaining == 0);
            Assert.That((got.Versions.Count, got.Bans.Count, got.Problems.Count, got.Bag.Count),
                Is.EqualTo((AdminLimits.Versions, AdminCodec.MaxBans, AdminLimits.Problems, 255)));
            Assert.That(got.MoreBans, "it says that some are missing");
            Assert.That((got.Bans[0].Names.Length, got.Bans[0].Reason.Length), Is.EqualTo((AdminCodec.MaxBanNamesLength, AdminCodec.MaxBanReasonLength)));
            Assert.That((got.Bag[0].Amount, got.Bag[0].Rounds), Is.EqualTo((65535, 0)));
        }

        [Test]
        public void APlaceThatIsNoBag_IsRefused()
        {
            var sent = new AdminMessage { HasBag = true };
            sent.Bag.Add(new CarriedItem(InventoryPlace.Open, 0, 1, 1, 0, 0, default));
            var reader = new Reader { Bytes = Bytes(sent) };
            Assert.That(AdminCodec.Read(ref reader, new AdminMessage()), Is.False);
        }

        [Test]
        public void TheLineForEverybody_ArrivesAsItWasSent_AndCutShortItDoesNot([Values] ServerNewsKind kind)
        {
            var sent = new ServerNews { Kind = kind, Seconds = 30, Text = "\u00C5 <b>line</b>" };
            var writer = new Writer { Bytes = new List<byte>() };
            AdminCodec.WriteNews(ref writer, sent);
            var bytes = writer.Bytes.ToArray();
            var reader = new Reader { Bytes = bytes };
            Assert.That(AdminCodec.ReadNews(ref reader, out var got), Is.EqualTo(kind != ServerNewsKind.None));
            Assert.That(got.Kind, Is.EqualTo(kind));
            Assert.That(got.Text, Is.EqualTo(kind == ServerNewsKind.Message ? sent.Text : string.Empty));
            Assert.That(got.Seconds, Is.EqualTo(kind == ServerNewsKind.Restart || kind == ServerNewsKind.RestartForWeapons ? 30 : 0));
            for (var length = 0; length < bytes.Length; length++)
            {
                reader = new Reader { Bytes = bytes.Take(length).ToArray() };
                Assert.That(AdminCodec.ReadNews(ref reader, out _), Is.False);
            }
        }

        [Test]
        public void NumbersWithoutAList_AreNotSent()
        {
            var writer = new Writer { Bytes = new List<byte>() };
            AdminCodec.Write(ref writer, new AdminMessage { NumbersOf = Guid.NewGuid() });
            Assert.That(writer.Bytes, Is.EqualTo(new byte[] { 0, 0 }));
        }

        [Test]
        public void TheNews_ArriveAsTheyWereSent([Values] bool withNumbers)
        {
            var sent = new AdminMessage { GodMode = true, HasPlayers = true };
            if (withNumbers)
            {
                sent.NumbersOf = Guid.NewGuid();
                sent.Numbers = new ShooterNumbers
                {
                    Shots = 1, Refused = 2, WrongDirection = 3, NotFired = 4, LateView = 5, Throttled = 6_000_000, PlayerHits = 7, Headshots = 8,
                    HitCentimetres = 9_876_543_210L, Kills = 10,
                };
            }

            sent.Answers.Add((7, AdminAnswer.NoRoom));
            sent.Players.Add(new AdminPlayerInfo { Character = Guid.NewGuid(), Name = "\u00C5sa", Flags = AdminPlayerFlags.Alive | AdminPlayerFlags.Self, X = -820, Z = 31, Health = 64 });
            sent.Players.Add(new AdminPlayerInfo { Character = Guid.NewGuid(), Name = string.Empty, Flags = AdminPlayerFlags.Left });
            var writer = new Writer { Bytes = new List<byte>() };
            AdminCodec.Write(ref writer, sent);
            var bytes = writer.Bytes.ToArray();
            var got = new AdminMessage();
            var reader = new Reader { Bytes = bytes };
            Assert.That(AdminCodec.Read(ref reader, got) && reader.Remaining == 0 && got.GodMode && got.HasPlayers);
            Assert.That(got.Answers, Is.EqualTo(sent.Answers));
            Assert.That(got.Players, Is.EqualTo(sent.Players));
            Assert.That((got.NumbersOf, got.Numbers), Is.EqualTo((sent.NumbersOf, sent.Numbers)));
            for (var length = 0; length < bytes.Length; length++)
            {
                reader = new Reader { Bytes = bytes.Take(length).ToArray() };
                Assert.That(AdminCodec.Read(ref reader, got), Is.False);
            }
        }
    }
}
