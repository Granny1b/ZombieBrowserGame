using System;
using System.Collections.Generic;
using Game.Net;
using NUnit.Framework;

namespace Game.Tests.EditMode
{
    /// <summary>Who is in the world: ids that change and are used again, players that come back or are taken over.</summary>
    public sealed class PlayerDirectoryTests
    {
        private PlayerDirectory _players;
        private List<string> _events;

        [SetUp]
        public void SetUp()
        {
            _players = new PlayerDirectory();
            _events = new List<string>();
            _players.Joined += p => _events.Add("joined " + p.Name);
            _players.Changed += p => _events.Add("changed " + p.Name);
            _players.Gone += p => _events.Add("gone " + p.Name);
        }

        private static PlayerIdentity Person(string name, Guid party = default) =>
            new PlayerIdentity(Guid.NewGuid(), Guid.NewGuid(), name, new PlayerStanding { Party = party });

        private PlayerRecord Client(int clientId)
        {
            Assert.That(_players.TryGetClient(clientId, out var player), $"client {clientId}");
            return player;
        }

        [Test]
        public void AJoinedClient_IsFoundByEveryId()
        {
            var asa = Person("Asa");
            _players.Join(4, asa);
            _players.SetBody(100, 4);
            var player = Client(4);
            Assert.That((player.ClientId, player.EntityId, player.Account, player.Character, player.Name),
                Is.EqualTo((4, 100, asa.Account, asa.Character, "Asa")));
            Assert.That(_players.TryGetEntity(100, out var byEntity) && byEntity == player);
            Assert.That(_players.TryGetCharacter(asa.Character, out var byCharacter) && byCharacter == player);
            Assert.That(_players.All, Is.EqualTo(new[] { player }));
            Assert.That(_events, Is.EqualTo(new[] { "joined Asa" }));
        }

        [Test]
        public void AFeatureThatThrows_StopsNeitherTheJoinNorTheOthers()
        {
            var heard = new List<string>();
            _players.Joined += _ => throw new InvalidOperationException("one");
            _players.Joined += p => heard.Add("in");
            _players.Gone += _ => throw new InvalidOperationException("two");
            _players.Gone += p => heard.Add("out");
            UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Exception, "InvalidOperationException: one");
            UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Exception, "InvalidOperationException: two");
            _players.Join(1, Person("Asa"));
            _players.ClientLeft(1);
            Assert.That(heard, Is.EqualTo(new[] { "in", "out" }));
            Assert.That(_players.All, Is.Empty);
        }

        [Test]
        public void AnAnswerFromBeforeTheJoin_DoesNotUndoWhatTheJoinBrought()
        {
            var asa = Person("Asa", Guid.NewGuid());
            _players.Join(1, asa);
            var asked = _players.Joins;
            _players.Join(2, asa); // from another window, with a fresh word from the API
            _players.SetStanding(asa.Character, default, asked);
            Assert.That(Client(2).Standing, Is.EqualTo(asa.Standing));
            _players.SetStanding(asa.Character, default, _players.Joins);
            Assert.That(Client(2).Standing, Is.EqualTo(new PlayerStanding()));
        }

        [Test]
        public void ABlock_CountsBothWays_FromEitherList_AndOnlyWhileItIsThere()
        {
            _players.Join(1, Person("Asa"));
            _players.Join(2, Person("Bo"));
            _players.Join(3, Person("Cia"));
            var (asa, bo, cia) = (Client(1), Client(2), Client(3));
            Assert.That(_players.AreApart(asa, bo), Is.False);

            _players.SetStanding(bo.Character, new PlayerStanding { ApartFrom = new[] { Guid.NewGuid(), asa.Character } });
            Assert.That(_players.AreApart(asa, bo) && _players.AreApart(bo, asa), "only one of the two lists has arrived");
            Assert.That(_players.AreApart(asa, cia) || _players.AreApart(cia, bo) || _players.AreApart(bo, bo), Is.False);
            Assert.That(_players.AreApart(asa, null) || _players.AreApart(null, asa), Is.False);

            _players.SetStanding(bo.Character, default);
            Assert.That(_players.AreApart(asa, bo), Is.False);
        }

        [Test]
        public void TheSameBlocksAgain_InANewListAndAnotherOrder_AreNoChange()
        {
            _players.Join(1, Person("Asa"));
            var asa = Client(1);
            var changes = 0;
            _players.Changed += _ => changes++;
            var (bo, cia) = (Guid.NewGuid(), Guid.NewGuid());
            void Hears(params Guid[] apart) => _players.SetStanding(asa.Character, new PlayerStanding { ApartFrom = apart });

            Hears();
            Assert.That(changes, Is.Zero, "nobody is nobody, with and without a list");
            Hears(bo, cia);
            Hears(cia, bo);
            Hears(bo, cia);
            Assert.That(changes, Is.EqualTo(1));
            Hears(bo);
            Hears(cia);
            Assert.That(changes, Is.EqualTo(3));
            Hears(null);
            Assert.That(changes, Is.EqualTo(4));
            Assert.That(new PlayerStanding { ApartFrom = new[] { bo, cia } }.GetHashCode(),
                Is.EqualTo(new PlayerStanding { ApartFrom = new[] { cia, bo } }.GetHashCode()));
        }

        [Test]
        public void ANewLife_HasANewEntity_AndTheSameRecord()
        {
            _players.Join(1, Person("Asa"));
            _players.SetBody(100, 1);
            var player = Client(1);
            _players.BodyGone(100);
            Assert.That(player.EntityId, Is.EqualTo(-1));
            Assert.That(_players.TryGetEntity(100, out _), Is.False);
            _players.SetBody(101, 1);
            Assert.That(_players.TryGetEntity(101, out var again) && again == player);
            Assert.That(_events, Is.EqualTo(new[] { "joined Asa" }));
        }

        [Test]
        public void ABodyOutlivesItsClient_AndAPlayerThatComesBackInTimeKeepsItsRecord()
        {
            var asa = Person("Asa");
            _players.Join(1, asa);
            _players.SetBody(100, 1);
            var player = Client(1);

            _players.ClientLeft(1);
            Assert.That((player.ClientId, player.LastClientId, player.EntityId), Is.EqualTo((-1, 1, 100)));
            Assert.That(_players.TryGetClient(1, out _), Is.False);
            Assert.That(_players.TryGetEntity(100, out var standing) && standing == player);

            _players.Join(7, asa);
            Assert.That(Client(7), Is.SameAs(player));
            _players.BodyGone(100); // the spawner replaces the old body
            _players.SetBody(101, 7);
            Assert.That(_players.All, Has.Count.EqualTo(1));

            _players.ClientLeft(7);
            _players.BodyGone(101);
            Assert.That(_players.All, Is.Empty);
            Assert.That(_players.TryGetCharacter(asa.Character, out _), Is.False);
            Assert.That(_events, Is.EqualTo(new[] { "joined Asa", "changed Asa", "joined Asa", "changed Asa", "gone Asa" }));
        }

        [Test]
        public void WhenTheBodyIsGoneFirst_TheClientsEndRemovesTheRecord()
        {
            _players.Join(1, Person("Asa"));
            _players.SetBody(100, 1);
            _players.BodyGone(100);
            Assert.That(_players.All, Has.Count.EqualTo(1));
            _players.ClientLeft(1);
            Assert.That(_players.All, Is.Empty);
        }

        [Test]
        public void TakenOver_TheOldClientsLateEnd_DoesNothing()
        {
            var asa = Person("Asa");
            _players.Join(1, asa);
            _players.SetBody(100, 1);
            var player = Client(1);
            _players.Join(2, asa);
            Assert.That(Client(2), Is.SameAs(player));
            Assert.That(_players.TryGetClient(1, out _), Is.False);

            _players.ClientLeft(1);
            Assert.That((player.ClientId, player.EntityId), Is.EqualTo((2, 100)));
            Assert.That(_events, Is.EqualTo(new[] { "joined Asa", "joined Asa" }));
        }

        [Test]
        public void ANumberThatIsUsedAgain_InheritsNothing()
        {
            _players.Join(1, new PlayerIdentity(Guid.NewGuid(), Guid.NewGuid(), "Asa",
                new PlayerStanding { Role = PlayerRole.Admin, Party = Guid.NewGuid() }));
            _players.SetBody(100, 1);
            var old = Client(1);
            _players.ClientLeft(1);

            _players.Join(1, Person("Bo"));
            var next = Client(1);
            Assert.That(next, Is.Not.SameAs(old));
            Assert.That((next.Name, next.EntityId, next.Standing), Is.EqualTo(("Bo", -1, new PlayerStanding())));
            Assert.That(_players.TryGetEntity(100, out var body) && body == old, "the old body still belongs to Asa");

            _players.SetBody(101, 1);
            _players.BodyGone(100);
            Assert.That(_players.All, Is.EqualTo(new[] { next }));
        }

        [Test]
        public void AnEntityIdThatIsUsedAgain_BelongsToTheNewPlayer()
        {
            _players.Join(1, Person("Asa"));
            _players.Join(2, Person("Bo"));
            _players.SetBody(100, 1);
            _players.SetBody(100, 2);
            Assert.That(Client(1).EntityId, Is.EqualTo(-1));
            Assert.That(_players.TryGetEntity(100, out var player) && player == Client(2));
        }

        [Test]
        public void AHostsOwnClient_IsAPlayerLikeAnyOther()
        {
            _players.Join(0, Person("Host"));
            _players.SetBody(0, 0);
            Assert.That((Client(0).ClientId, Client(0).EntityId), Is.EqualTo((0, 0)));
            _players.ClientLeft(0);
            Assert.That(_players.TryGetEntity(0, out _), "its body stands");
        }

        [Test]
        public void StrangersToTheDirectory_ChangeNothing()
        {
            _players.SetBody(100, 5);
            _players.BodyGone(100);
            _players.ClientLeft(5);
            _players.SetStanding(Guid.NewGuid(), new PlayerStanding { Role = PlayerRole.Admin });
            Assert.That(_players.All, Is.Empty);
            Assert.That(_events, Is.Empty);
        }

        [Test]
        public void AStanding_IsToldOnlyWhenItIsAnotherOne()
        {
            var asa = Person("Asa");
            _players.Join(1, asa);
            _events.Clear();
            var standing = new PlayerStanding { Role = PlayerRole.Admin, MutedUntilUtc = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc) };
            _players.SetStanding(asa.Character, standing);
            _players.SetStanding(asa.Character, standing);
            Assert.That(Client(1).Standing, Is.EqualTo(standing));
            Assert.That(_events, Is.EqualTo(new[] { "changed Asa" }));
        }

        [Test]
        public void Together_MeansTwoPlayersInOneParty()
        {
            var party = Guid.NewGuid();
            _players.Join(1, Person("Asa", party));
            _players.Join(2, Person("Bo", party));
            _players.Join(3, Person("Cia", Guid.NewGuid()));
            _players.Join(4, Person("Dan"));
            _players.Join(5, Person("Eva"));
            Assert.That(_players.AreTogether(Client(1), Client(2)));
            Assert.That(_players.AreTogether(Client(1), Client(1)), Is.False);
            Assert.That(_players.AreTogether(Client(1), Client(3)), Is.False);
            Assert.That(_players.AreTogether(Client(4), Client(5)), Is.False, "no party is not a party");
            Assert.That(_players.AreTogether(Client(1), null), Is.False);
        }

        [Test]
        public void WhenTheServerStops_EverybodyIsGone()
        {
            _players.Join(1, Person("Asa"));
            _players.Join(2, Person("Bo"));
            _players.SetBody(100, 1);
            _events.Clear();
            _players.Clear();
            Assert.That(_players.All, Is.Empty);
            Assert.That(_players.TryGetClient(1, out _) || _players.TryGetEntity(100, out _), Is.False);
            Assert.That(_events, Is.EquivalentTo(new[] { "gone Asa", "gone Bo" }));
        }
    }
}
