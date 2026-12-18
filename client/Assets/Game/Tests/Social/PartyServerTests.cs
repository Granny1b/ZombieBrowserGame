using System;
using System.Collections.Generic;
using System.Linq;
using Game.Net;
using Game.Net.Combat;
using Game.Social;
using Game.Social.Server;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.Social
{
    /// <summary>Who cannot hurt whom because of a party, and what the members hear (ADR 019 G5, G6, G8).</summary>
    public sealed class PartyServerTests : IPartyBodies
    {
        private static readonly Guid Red = new Guid("11111111-0000-4000-8000-000000000000");
        private static readonly Guid Blue = new Guid("22222222-0000-4000-8000-000000000000");

        /// <summary>One person, who keeps the account while clients, bodies and characters change.</summary>
        private sealed class Person
        {
            public readonly Guid Account = Guid.NewGuid();
            public Guid Character = Guid.NewGuid();
            public string Name;
            public int Client;
            public int Entity;
            public bool IsDead;
            public int Health = 100;
        }

        private readonly List<PartyEntry> _heard = new List<PartyEntry>();
        private readonly List<Person> _people = new List<Person>();
        private PlayerDirectory _players;
        private PartyServer _server;
        private Person _ann, _bo, _cy;
        private uint _tick;
        private int _next;

        [SetUp]
        public void SetUp()
        {
            (_players, _server, _tick, _next) = (new PlayerDirectory(), new PartyServer(), 1000u, 1);
            _people.Clear();
            _server.Begin(_players);
            _ann = Join("Ann", Red);
            _bo = Join("Bo", Red);
            _cy = Join("Cy", Guid.Empty);
            Run(1);
        }

        [TearDown]
        public void TearDown() => _server.End();

        bool IPartyBodies.TryGet(int entityId, out Vector3 feet, out bool isDead, out int healthPercent)
        {
            var person = _people.Find(p => p.Entity == entityId);
            feet = new Vector3(entityId, 2.04f, -3f);
            (isDead, healthPercent) = (person != null && person.IsDead, person?.Health ?? 0);
            return person != null;
        }

        private Person Join(string name, Guid party)
        {
            var person = new Person { Name = name };
            _people.Add(person);
            ComeIn(person, party);
            return person;
        }

        private void ComeIn(Person person, Guid party)
        {
            person.Client = _next++;
            _players.Join(person.Client, new PlayerIdentity(person.Account, person.Character, person.Name, new PlayerStanding { Party = party }));
            NewBody(person);
        }

        private void NewBody(Person person)
        {
            if (person.Entity > 0)
            {
                _players.BodyGone(person.Entity);
            }

            person.Entity = 100 + _next++;
            _players.SetBody(person.Entity, person.Client);
        }

        private void GoAway(Person person)
        {
            _players.ClientLeft(person.Client);
            _players.BodyGone(person.Entity);
            person.Entity = 0;
        }

        private void SetParty(Person person, Guid party) => _players.SetStanding(person.Character, new PlayerStanding { Party = party });

        private void Run(int ticks)
        {
            for (var i = 0; i < ticks; i++)
            {
                _server.Tick(++_tick);
            }
        }

        /// <summary>As <see cref="DamageRules"/> does it: a hit that is allowed lands.</summary>
        private bool CanHurt(Person attacker, Person victim, ShotKind kind = default)
        {
            var hit = new ShotHit { AttackerId = attacker.Entity, VictimId = victim.Entity, AttackerClientId = attacker.Client, Kind = kind };
            if (!_server.Allows(hit))
            {
                return false;
            }

            _server.Landed(hit);
            return true;
        }

        private void AssertProtected(bool isProtected, string why = "")
        {
            Assert.That(CanHurt(_ann, _bo), Is.EqualTo(!isProtected), why);
            Assert.That(CanHurt(_bo, _ann), Is.EqualTo(!isProtected), why);
        }

        private string[] HearsOf(Person reader)
        {
            _players.TryGetCharacter(reader.Character, out var record);
            _server.Compose(record, this, _heard);
            return _heard.Select(e => e.Name).ToArray();
        }

        private PartyEntry Hear(Person reader, string about)
        {
            HearsOf(reader);
            return _heard.Single(e => e.Name == about);
        }

        // ------------------------------------------------------------------ protection

        [Test]
        public void Members_CannotHurtEachOther_WithAnything_AndEverybodyElseCan()
        {
            foreach (ShotKind kind in Enum.GetValues(typeof(ShotKind)))
            {
                if (kind == ShotKind.Survival)
                {
                    continue; // bleeding goes on whoever started it (ADR 023 S5): see below
                }

                Assert.That(CanHurt(_ann, _bo, kind), Is.False, kind.ToString());
                Assert.That(CanHurt(_bo, _ann, kind), Is.False, kind.ToString());
                Assert.That(CanHurt(_ann, _cy, kind), Is.True, kind.ToString());
                Assert.That(CanHurt(_cy, _bo, kind), Is.True, kind.ToString());
            }
        }

        [Test]
        public void Bleeding_GoesOnBetweenMembers_AndIsNoNewFight()
        {
            // ADR 023 S5: a bleeding tick is the old hit going on. The party rule lets it through and does not count it.
            Assert.That(CanHurt(_ann, _bo, ShotKind.Survival), Is.True);
            Assert.That(CanHurt(_cy, _ann, ShotKind.Survival), Is.True);
            SetParty(_cy, Red);
            Assert.That(CanHurt(_ann, _cy), Is.False, "bleeding is no fight");
            Assert.That(CanHurt(_cy, _ann, ShotKind.Survival), Is.True, "the bleeding Cy started goes on");
        }

        [Test]
        public void ZombiesWaterAndOneself_StillHurt()
        {
            bool Hits(int attacker) => _server.Allows(new ShotHit { AttackerId = attacker, VictimId = _ann.Entity });
            Assert.That(Hits(CrowdIds.First + 3), Is.True);
            Assert.That(Hits(-1), Is.True);
            Assert.That(Hits(_ann.Entity), Is.True);
            Assert.That(_server.Allows(new ShotHit { AttackerId = _ann.Entity, VictimId = CrowdIds.First }), Is.True);
            Assert.That(_server.IsPrey(_ann.Entity, default), Is.True);
        }

        [Test]
        public void TwoWithoutAParty_AreNotTogether()
        {
            var dee = Join("Dee", Guid.Empty);
            Assert.That(CanHurt(_cy, dee), Is.True);
        }

        [Test]
        public void ABodyWithoutItsPlayer_IsProtectedToo()
        {
            _players.ClientLeft(_bo.Client);
            Run(60);
            AssertProtected(true);
        }

        [Test]
        public void ANewLifeAndAnotherConnection_ChangeNothing()
        {
            NewBody(_bo);
            AssertProtected(true);
            ComeIn(_bo, Red);
            AssertProtected(true);
        }

        // ------------------------------------------------------------------ leaving

        [Test]
        public void AfterASplit_TheyAreSafeForTenSeconds_InBothDirections()
        {
            SetParty(_bo, Guid.Empty);
            AssertProtected(true);
            Run(PartyServer.SplitTicks - 1);
            AssertProtected(true);
            Run(1);
            AssertProtected(false);
        }

        [Test]
        public void WhoIsPutOut_IsSafeFromEverybodyOfTheParty()
        {
            SetParty(_cy, Red);
            SetParty(_bo, Guid.Empty);
            Assert.That(CanHurt(_cy, _bo), Is.False);
            Assert.That(CanHurt(_ann, _cy), Is.False);
            Run(PartyServer.SplitTicks);
            Assert.That(CanHurt(_cy, _bo), Is.True);
            Assert.That(CanHurt(_ann, _cy), Is.False);
        }

        [Test]
        public void TheTenSeconds_StandStill_WhileOneHasNoConnection()
        {
            SetParty(_bo, Guid.Empty);
            Run(100);
            _players.ClientLeft(_bo.Client);
            Run(10 * PartyServer.SplitTicks);
            AssertProtected(true, "its body is not to be had like that");
            ComeIn(_bo, Guid.Empty);
            Run(PartyServer.SplitTicks - 101);
            AssertProtected(true);
            Run(1);
            AssertProtected(false);
        }

        [Test]
        public void LeavingInTheMenu_AndComingBackAsAnEnemy_GivesTheTenSecondsThen()
        {
            GoAway(_bo);
            Run(10 * PartyServer.SplitTicks);
            ComeIn(_bo, Blue);
            AssertProtected(true);
            Run(PartyServer.SplitTicks);
            AssertProtected(false);
        }

        [Test]
        public void WhoCameIntoThePartyLater_HasNothingToDoWithWhoHadLeftBefore()
        {
            GoAway(_bo);
            SetParty(_cy, Red);
            ComeIn(_bo, Blue);
            AssertProtected(true, "Ann was there with Bo");
            Assert.That(CanHurt(_bo, _cy), Is.True, "Cy never was");
            GoAway(_bo);
            SetParty(_cy, Guid.Empty);
            ComeIn(_bo, Blue);
            Assert.That(CanHurt(_cy, _bo), Is.True);
            Assert.That(CanHurt(_cy, _ann), Is.False, "those two were");
        }

        [Test]
        public void ASplit_IsForgotten_WhenSomebodyStaysAway()
        {
            GoAway(_bo);
            ComeIn(_bo, Blue);
            GoAway(_bo);
            Run(3600 * NetworkTimings.ServerTickRate + 2);
            ComeIn(_bo, Blue);
            AssertProtected(false);
        }

        [Test]
        public void AnotherCharacterOfTheSamePerson_IsKnownToo()
        {
            GoAway(_bo);
            _bo.Character = Guid.NewGuid();
            ComeIn(_bo, Guid.Empty);
            AssertProtected(true);
            Run(PartyServer.SplitTicks);
            AssertProtected(false);
        }

        [Test]
        public void WhoLeavesWhileTheOtherIsAway_MeetsItUnderTheSameRule()
        {
            GoAway(_bo);
            SetParty(_ann, Guid.Empty);
            Run(10 * PartyServer.SplitTicks);
            ComeIn(_bo, Red);
            AssertProtected(true);
            Run(PartyServer.SplitTicks);
            AssertProtected(false);
        }

        [Test]
        public void ComingTogetherAgain_EndsTheSplit_AndTheNextOneStartsOver()
        {
            SetParty(_bo, Guid.Empty);
            Run(200);
            SetParty(_bo, Red);
            Run(PartyServer.SplitTicks);
            AssertProtected(true);
            SetParty(_bo, Guid.Empty);
            Run(PartyServer.SplitTicks - 1);
            AssertProtected(true);
            Run(1);
            AssertProtected(false);
        }

        [Test]
        public void APartyThatMovesOnTogether_StaysProtected()
        {
            SetParty(_ann, Blue);
            SetParty(_bo, Blue);
            Run(1);
            AssertProtected(true);
            Assert.That(Hear(_ann, "Bo").Flags, Is.EqualTo(PartyFlags.None));
        }

        // ------------------------------------------------------------------ joining in the middle of a fight

        [Test]
        public void JoiningInAFight_SavesNobody_UntilTenSecondsAfterTheLastHitBefore()
        {
            Assert.That(CanHurt(_cy, _ann), Is.True);
            Run(60);
            SetParty(_cy, Red);
            Assert.That(CanHurt(_ann, _cy), Is.True, "they fought two seconds ago");
            Assert.That(CanHurt(_bo, _cy), Is.False, "these two did not");
            Assert.That(Hear(_ann, "Cy").Flags, Is.EqualTo(PartyFlags.NotProtected));
            Run(PartyServer.FightTicks - 61);
            Assert.That(CanHurt(_cy, _ann), Is.True);
            Run(1);
            Assert.That(CanHurt(_cy, _ann), Is.False, "later hits do not prolong it");
            Assert.That(Hear(_ann, "Cy").Flags, Is.EqualTo(PartyFlags.None));
        }

        [Test]
        public void JoiningAndLeavingInAFight_SavesNobodyEither()
        {
            Assert.That(CanHurt(_cy, _ann), Is.True);
            SetParty(_cy, Red);
            Run(1);
            SetParty(_cy, Guid.Empty);
            Assert.That(CanHurt(_ann, _cy), Is.True);
            Assert.That(CanHurt(_bo, _cy), Is.False, "never fought: the usual ten seconds");
        }

        [Test]
        public void AnOldFight_IsForgotten()
        {
            Assert.That(CanHurt(_cy, _ann), Is.True);
            Run(PartyServer.FightTicks);
            SetParty(_cy, Red);
            Assert.That(CanHurt(_cy, _ann), Is.False);
        }

        // ------------------------------------------------------------------ what the members hear

        [Test]
        public void Members_HearWhereTheOthersAre_AndStrangersHearNothing()
        {
            _bo.Health = 43;
            var bo = Hear(_ann, "Bo");
            Assert.That(bo.Flags, Is.EqualTo(PartyFlags.None));
            Assert.That(bo.Health, Is.EqualTo(43));
            Assert.That(bo.Place.x, Is.EqualTo(_bo.Entity));
            Assert.That(HearsOf(_ann), Is.EqualTo(new[] { "Bo" }));
            Assert.That(HearsOf(_cy), Is.Empty);

            _bo.IsDead = true;
            Assert.That(Hear(_ann, "Bo").Flags, Is.EqualTo(PartyFlags.Dead));
            _players.ClientLeft(_bo.Client);
            Assert.That(Hear(_ann, "Bo").Flags, Is.EqualTo(PartyFlags.Dead | PartyFlags.Lost));
        }

        [Test]
        public void ASplit_IsToldToBoth_WithoutAPlace_AndThenOneEmptyMessage()
        {
            SetParty(_bo, Guid.Empty);
            Run(31);
            foreach (var (reader, about) in new[] { (_ann, "Bo"), (_bo, "Ann") })
            {
                var heard = Hear(reader, about);
                Assert.That(heard.Flags, Is.EqualTo(PartyFlags.Split));
                Assert.That(heard.SecondsLeft, Is.EqualTo(9));
                Assert.That(heard.Place, Is.EqualTo(default(Vector3)));
            }

            Run(PartyServer.SplitTicks);
            _players.TryGetCharacter(_ann.Character, out var ann);
            Assert.That(_server.Compose(ann, this, _heard), Is.True, "once, so that the list goes away");
            Assert.That(_heard, Is.Empty);
            Assert.That(_server.Compose(ann, this, _heard), Is.False);
        }
    }
}
