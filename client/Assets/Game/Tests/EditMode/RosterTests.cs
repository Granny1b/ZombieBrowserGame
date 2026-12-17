using System;
using System.Collections.Generic;
using Game.Net;
using NUnit.Framework;

namespace Game.Tests.EditMode
{
    /// <summary>What a client is told about the others: the bytes, that only news is sent, and the client's copy.</summary>
    public sealed class RosterTests
    {
        private struct ByteWriter : IStateByteWriter
        {
            public List<byte> Bytes;
            public void WriteByte(byte value) => Bytes.Add(value);
        }

        /// <summary>Fails the test on any read past the end.</summary>
        private struct ByteReader : IStateByteReader
        {
            public byte[] Bytes;
            public int Length;
            public int Position;
            public int Remaining => Length - Position;

            public byte ReadByte()
            {
                if (Position >= Length)
                {
                    throw new AssertionException($"read past the end ({Length} bytes)");
                }

                return Bytes[Position++];
            }
        }

        private PlayerDirectory _players;
        private Roster _roster;
        private List<RosterEntry> _news;

        [SetUp]
        public void SetUp()
        {
            (_players, _roster, _news) = (new PlayerDirectory(), new Roster(), new List<RosterEntry>());
            ClientPlayers.Clear();
        }

        [TearDown]
        public void TearDown() => ClientPlayers.Clear();

        private static RosterEntry Entry(int id, string name, RosterFlags flags = RosterFlags.None) =>
            new RosterEntry { ClientId = (ushort)id, Name = name, Flags = flags };

        private static byte[] Write(params RosterEntry[] entries)
        {
            var writer = new ByteWriter { Bytes = new List<byte>() };
            RosterCodec.Write(ref writer, new List<RosterEntry>(entries));
            return writer.Bytes.ToArray();
        }

        private static bool Read(byte[] bytes, int length, out List<RosterEntry> entries)
        {
            entries = new List<RosterEntry> { Entry(99, "from the last message") };
            var reader = new ByteReader { Bytes = bytes, Length = length };
            return RosterCodec.Read(ref reader, entries);
        }

        private PlayerRecord Join(int clientId, string name, PlayerStanding standing = default)
        {
            _players.Join(clientId, new PlayerIdentity(Guid.NewGuid(), Guid.NewGuid(), name, standing));
            Assert.That(_players.TryGetClient(clientId, out var player));
            return player;
        }

        // ------------------------------------------------------------------ the bytes

        [Test]
        public void EveryEntry_ComesBackTheSame()
        {
            var sent = new[]
            {
                Entry(0, "Asa", RosterFlags.Admin), Entry(65535, "Åke Ö", RosterFlags.Together), Entry(3, string.Empty),
                Entry(7, string.Empty, RosterFlags.Gone),
            };
            var bytes = Write(sent);
            Assert.That(Read(bytes, bytes.Length, out var read));
            Assert.That(read, Is.EqualTo(sent));
            Assert.That(Write(), Has.Length.EqualTo(2));
            Assert.That(Write(sent[3]), Has.Length.EqualTo(2 + 3), "who is gone has no name");
        }

        [Test]
        public void ALongName_IsCut_AlsoWhenItNeedsManyBytes()
        {
            var bytes = Write(Entry(1, new string('€', 300)));
            Assert.That(Read(bytes, bytes.Length, out var read));
            Assert.That(read[0].Name, Is.EqualTo(new string('€', RosterCodec.MaxNameLength)));
        }

        [Test]
        public void BrokenBytes_GiveNothing_AndAreNeverReadPastTheEnd()
        {
            var whole = Write(Entry(1, "Asa"), Entry(2, string.Empty, RosterFlags.Gone), Entry(3, "Bo"));
            for (var length = 0; length < whole.Length; length++)
            {
                Assert.That(Read(whole, length, out var read), Is.False, $"{length} bytes");
                Assert.That(read, Is.Empty);
            }

            var tooLong = new byte[300];
            (tooLong[0], tooLong[5]) = (1, 200); // one player with a name of 200 bytes
            Assert.That(Read(tooLong, tooLong.Length, out _), Is.False);

            var random = new Random(5);
            var noise = new byte[64];
            for (var i = 0; i < 2000; i++)
            {
                random.NextBytes(noise);
                noise[1] = 0; // else the count alone is wrong nearly every time
                Assert.DoesNotThrow(() => Read(noise, random.Next(noise.Length + 1), out _));
            }
        }

        // ------------------------------------------------------------------ the server's side

        [Test]
        public void OnlyNewsIsTold()
        {
            var asa = Join(1, "Asa");
            Assert.That(_roster.Compose(_players, asa, _news));
            Assert.That(_news, Is.EqualTo(new[] { Entry(1, "Asa") }));
            Assert.That(_roster.Compose(_players, asa, _news), Is.False);
            Assert.That(_news, Is.Empty);

            var bo = Join(2, "Bo");
            Assert.That(_roster.Compose(_players, asa, _news));
            Assert.That(_news, Is.EqualTo(new[] { Entry(2, "Bo") }));
            Assert.That(_roster.Compose(_players, bo, _news));
            Assert.That(_news, Is.EquivalentTo(new[] { Entry(1, "Asa"), Entry(2, "Bo") }));

            _players.ClientLeft(2);
            Assert.That(_roster.Compose(_players, asa, _news));
            Assert.That(_news, Is.EqualTo(new[] { Entry(2, string.Empty, RosterFlags.Gone) }));
            Assert.That(_roster.Compose(_players, asa, _news), Is.False);
        }

        [Test]
        public void AnAdmin_IsToldToItselfOnly()
        {
            var asa = Join(1, "Asa", new PlayerStanding { Role = PlayerRole.Admin });
            var bo = Join(2, "Bo");
            _roster.Compose(_players, asa, _news);
            Assert.That(_news, Is.EquivalentTo(new[] { Entry(1, "Asa", RosterFlags.Admin), Entry(2, "Bo") }));
            _roster.Compose(_players, bo, _news);
            Assert.That(_news, Is.EquivalentTo(new[] { Entry(1, "Asa"), Entry(2, "Bo") }));

            _players.SetStanding(asa.Character, default);
            Assert.That(_roster.Compose(_players, bo, _news), Is.False, "nothing to see for Bo");
            Assert.That(_roster.Compose(_players, asa, _news));
            Assert.That(_news, Is.EqualTo(new[] { Entry(1, "Asa") }));
        }

        [Test]
        public void WhoIsInTheSameParty_IsMarked_ForThatPartyOnly()
        {
            var party = new PlayerStanding { Party = Guid.NewGuid() };
            var asa = Join(1, "Asa", party);
            var bo = Join(2, "Bo");
            var cia = Join(3, "Cia");
            _roster.Compose(_players, asa, _news);
            _roster.Compose(_players, cia, _news);
            _players.SetStanding(bo.Character, party);
            Assert.That(_roster.Compose(_players, asa, _news));
            Assert.That(_news, Is.EqualTo(new[] { Entry(2, "Bo", RosterFlags.Together) }));
            Assert.That(_roster.Compose(_players, cia, _news), Is.False);
        }

        [Test]
        public void ABodyKeepsItsName_UntilSomebodyElseHasTheNumber()
        {
            var asa = Join(1, "Asa");
            Join(2, "Bo");
            _players.SetBody(100, 2);
            _roster.Compose(_players, asa, _news);
            _players.ClientLeft(2);
            Assert.That(_roster.Compose(_players, asa, _news), Is.False, "Bo's body stands there still");

            Join(2, "Cia");
            Assert.That(_roster.Compose(_players, asa, _news));
            Assert.That(_news, Is.EqualTo(new[] { Entry(2, "Cia") }));
            _players.BodyGone(100);
            Assert.That(_roster.Compose(_players, asa, _news), Is.False);
        }

        [Test]
        public void ANewConnectionWithAnOldNumber_IsToldEverything()
        {
            Join(1, "Asa");
            _roster.Compose(_players, Join(2, "Bo"), _news);
            _players.ClientLeft(2);
            _roster.Forget(2);
            Assert.That(_roster.Compose(_players, Join(2, "Cia"), _news));
            Assert.That(_news, Is.EquivalentTo(new[] { Entry(1, "Asa"), Entry(2, "Cia") }));
        }

        // ------------------------------------------------------------------ the client's side

        [Test]
        public void TheClient_KnowsWhatItWasTold()
        {
            var changes = 0;
            void Count() => changes++;
            ClientPlayers.Changed += Count;
            try
            {
                Assert.That((ClientPlayers.NameOf(1), ClientPlayers.LocalRole), Is.EqualTo(((string)null, PlayerRole.Player)));
                ClientPlayers.Apply(new List<RosterEntry> { Entry(1, "Asa", RosterFlags.Admin), Entry(2, "Bo", RosterFlags.Together) });
                Assert.That((ClientPlayers.NameOf(1), ClientPlayers.NameOf(2)), Is.EqualTo(("Asa", "Bo")));
                Assert.That((ClientPlayers.IsTogether(1), ClientPlayers.IsTogether(2)), Is.EqualTo((false, true)));
                Assert.That(ClientPlayers.LocalRole, Is.EqualTo(PlayerRole.Admin));

                ClientPlayers.Apply(new List<RosterEntry> { Entry(1, "Asa"), Entry(2, string.Empty, RosterFlags.Gone) });
                Assert.That((ClientPlayers.NameOf(1), ClientPlayers.NameOf(2)), Is.EqualTo(("Asa", (string)null)));
                Assert.That((ClientPlayers.IsTogether(2), ClientPlayers.LocalRole), Is.EqualTo((false, PlayerRole.Player)));

                ClientPlayers.Clear();
                ClientPlayers.Clear();
                Assert.That(ClientPlayers.NameOf(1), Is.Null);
                Assert.That(changes, Is.EqualTo(3));
            }
            finally
            {
                ClientPlayers.Changed -= Count;
            }
        }
    }
}
