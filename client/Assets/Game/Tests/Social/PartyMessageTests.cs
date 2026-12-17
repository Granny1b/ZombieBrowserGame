using System;
using System.Collections.Generic;
using System.Linq;
using Game.Net;
using Game.Social;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.Social
{
    /// <summary>The bytes of the party message, and the client's copy of it.</summary>
    public sealed class PartyMessageTests
    {
        private struct ListWriter : IStateByteWriter
        {
            public List<byte> Bytes;
            public void WriteByte(byte value) => Bytes.Add(value);
        }

        private struct ListReader : IStateByteReader
        {
            public byte[] Bytes;
            public int At;
            public int Remaining => Bytes.Length - At;
            public byte ReadByte() => Bytes[At++];
        }

        private static byte[] Write(params PartyEntry[] entries)
        {
            var writer = new ListWriter { Bytes = new List<byte>() };
            PartyCodec.Write(ref writer, entries.ToList());
            return writer.Bytes.ToArray();
        }

        private static bool Read(byte[] bytes, out List<PartyEntry> entries)
        {
            entries = new List<PartyEntry>();
            var reader = new ListReader { Bytes = bytes };
            return PartyCodec.Read(ref reader, entries);
        }

        [Test]
        public void Entries_ComeBackAsTheyWere()
        {
            var member = new PartyEntry
            {
                Name = "Åsa-Maria_1234567890", Health = 77, Place = new Vector3(-812.34f, 63.96f, 1204.5f), Flags = PartyFlags.Lost,
            };
            var split = new PartyEntry { Name = "Bo", Flags = PartyFlags.Split, SecondsLeft = 7, Place = Vector3.one };
            Assert.That(Read(Write(member, split), out var back), Is.True);
            Assert.That(back, Has.Count.EqualTo(2));
            Assert.That(back[0].Name, Is.EqualTo(member.Name));
            Assert.That(back[0].Health, Is.EqualTo(77));
            Assert.That(back[0].Flags, Is.EqualTo(PartyFlags.Lost));
            Assert.That((back[0].Place - member.Place).magnitude, Is.LessThan(0.1f));
            Assert.That(back[1].Name, Is.EqualTo("Bo"));
            Assert.That(back[1].SecondsLeft, Is.EqualTo(7));
            Assert.That(back[1].Place, Is.EqualTo(default(Vector3)), "a split never carries a place");
            Assert.That(Read(Write(), out back) && back.Count == 0, Is.True);
        }

        [Test]
        public void BrokenBytes_GiveNothing_AndNeverReadOn()
        {
            var good = Write(new PartyEntry { Name = "Ann", Health = 1 }, new PartyEntry { Name = "Bo", Flags = PartyFlags.Split });
            for (var length = 0; length < good.Length; length++)
            {
                Assert.That(Read(good.Take(length).ToArray(), out var entries), Is.False, length.ToString());
                Assert.That(entries, Is.Empty);
            }

            good[1] = 0x80;
            Assert.That(Read(good, out _), Is.False, "a flag nobody knows");
            Assert.That(Read(new byte[] { 200 }, out _), Is.False);
        }

        [Test]
        public void TooManyAndTooLong_AreCut()
        {
            var many = Enumerable.Range(0, 40).Select(_ => new PartyEntry { Name = new string('å', 50) }).ToArray();
            Assert.That(Read(Write(many), out var back), Is.True);
            Assert.That(back, Has.Count.EqualTo(PartyCodec.MaxEntries));
            Assert.That(back[0].Name, Has.Length.EqualTo(PartyCodec.MaxNameLength));
        }

        private static List<PartyEntry> At(float x) =>
            new List<PartyEntry> { new PartyEntry { Name = "Bo", Health = 1, Place = new Vector3(x, 0f, 0f) } };

        [Test]
        public void AMarker_GlidesToTheNewPlace_ButJumpsAfterANewLife()
        {
            var party = new ClientParty();
            party.Apply(At(0f), 10f);
            Assert.That(party.PlaceOf(0, 10f).x, Is.Zero);
            party.Apply(At(4f), 10.5f);
            Assert.That(party.PlaceOf(0, 10.5f).x, Is.Zero);
            Assert.That(party.PlaceOf(0, 10.75f).x, Is.EqualTo(2f).Within(1e-3f));
            party.Apply(At(5f), 10.75f);
            Assert.That(party.PlaceOf(0, 10.75f).x, Is.EqualTo(2f).Within(1e-3f), "goes on from where it was");
            Assert.That(party.PlaceOf(0, 20f).x, Is.EqualTo(5f));
            party.Apply(At(300f), 20f);
            Assert.That(party.PlaceOf(0, 20f).x, Is.EqualTo(300f));
            var version = party.Version;
            party.Clear();
            Assert.That(party.Entries, Is.Empty);
            Assert.That(party.Version, Is.Not.EqualTo(version));
        }
    }

    /// <summary>Who begins beside whom (ADR 019 G11).</summary>
    public sealed class PartyStartsTests
    {
        private static readonly Guid Red = new Guid("11111111-0000-4000-8000-000000000000");
        private static readonly Vector3 Beach = new Vector3(40f, 2f, 7f);

        private PlayerDirectory _players;
        private PartyStarts _starts;
        private Dictionary<int, Vector3> _feet;

        [SetUp]
        public void SetUp()
        {
            (_players, _starts, _feet) = (new PlayerDirectory(), new PartyStarts(), new Dictionary<int, Vector3>());
            _players.Joined += _starts.Joined;
            _players.Gone += _starts.Gone;
        }

        private PlayerRecord Join(int client, Guid party, Guid? character = null)
        {
            _players.Join(client, new PlayerIdentity(Guid.NewGuid(), character ?? Guid.NewGuid(), "P" + client, new PlayerStanding { Party = party }));
            _players.TryGetClient(client, out var player);
            return player;
        }

        private void Look(uint tick) => _starts.Look(_players, tick, id => _feet.TryGetValue(id, out var feet) ? feet : (Vector3?)null);

        private bool Ask(PlayerRecord player, uint tick, out Vector3 feet)
        {
            Look(tick);
            return _starts.Ask(player, tick, out feet);
        }

        private void StandAt(PlayerRecord player, int entity, Vector3 feet)
        {
            _feet[entity] = feet;
            _players.SetBody(entity, player.ClientId);
        }

        [Test]
        public void TheSecond_BeginsBesideTheFirst_AlsoInTheSameTick()
        {
            var (ann, bo) = (Join(1, Red), Join(2, Red));
            Assert.That(Ask(ann, 5, out _), Is.False, "the first one goes by the normal rule");
            StandAt(ann, 10, Beach);
            Assert.That(Ask(bo, 5, out var feet), Is.True);
            Assert.That(feet, Is.EqualTo(Beach));
            _feet[10] = Vector3.zero; // Ann runs off
            StandAt(bo, 11, Beach + Vector3.right);
            var cy = Join(3, Red);
            Assert.That(Ask(cy, 5 + PartyStarts.WindowTicks - 1, out feet), Is.True);
            Assert.That(feet, Is.EqualTo(Beach), "where the first one began");
        }

        [Test]
        public void AfterTheWindow_AndForStrangers_TheNormalRuleCounts()
        {
            var ann = Join(1, Red);
            Ask(ann, 5, out _);
            StandAt(ann, 10, Beach);
            Look(6);
            Assert.That(Ask(Join(2, Guid.NewGuid()), 7, out _), Is.False);
            Assert.That(Ask(Join(3, Guid.Empty), 7, out _), Is.False);
            Assert.That(Ask(Join(4, Red), 6 + PartyStarts.WindowTicks, out _), Is.False);
        }

        [Test]
        public void ARespawn_AndASavedPlace_AreNotABeginning()
        {
            var ann = Join(1, Red);
            StandAt(ann, 10, Beach); // brought back to the saved place: nobody asked
            Look(5);
            var bo = Join(2, Red);
            Assert.That(Ask(bo, 6, out _), Is.False, "Ann did not begin here");
            StandAt(bo, 11, Beach * 2f);
            Assert.That(Ask(ann, 7, out _), Is.False, "Ann died and comes again");
            Assert.That(Ask(Join(3, Red), 8, out var feet), Is.True);
            Assert.That(feet, Is.EqualTo(Beach * 2f));
        }

        [Test]
        public void WhoComesBackToAStandingBody_DoesNotBegin()
        {
            var ann = Join(1, Red);
            Ask(ann, 5, out _);
            StandAt(ann, 10, Beach);
            var character = Guid.NewGuid();
            StandAt(Join(2, Guid.Empty, character), 11, Vector3.zero);
            Look(6);
            Assert.That(Ask(Join(3, Red, character), 7, out _), Is.False);
        }
    }
}
