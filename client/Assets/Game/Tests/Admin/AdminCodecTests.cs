using System;
using System.Collections.Generic;
using System.Linq;
using Game.Admin;
using Game.Net;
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
                var bytes = new byte[random.Next(0, 90)];
                random.NextBytes(bytes);
                if (bytes.Length > 0 && i % 2 == 0)
                {
                    bytes[0] = (byte)random.Next(0, 14);
                }

                if (Read(bytes, out var request))
                {
                    Assert.That(request.Reason.Length, Is.LessThanOrEqualTo(AdminCodec.MaxReasonLength));
                }

                var reader = new Reader { Bytes = bytes };
                if (!AdminCodec.Read(ref reader, message))
                {
                    Assert.That(message.Answers.Count + message.Players.Count, Is.Zero);
                }
            }
        }

        [Test]
        public void ALongReason_IsCut()
        {
            var request = Full(AdminAction.Ban);
            request.Reason = new string('x', 500);
            Assert.That(Read(Bytes(request), out var got) && got.Reason.Length == AdminCodec.MaxReasonLength);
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
