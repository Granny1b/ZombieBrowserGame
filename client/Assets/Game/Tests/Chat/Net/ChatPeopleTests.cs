using System;
using System.Collections.Generic;
using Game.Chat;
using NUnit.Framework;

namespace Game.Net.FishNet.Chat.Tests
{
    /// <summary>How the player directory answers the chat's questions.</summary>
    public class ChatPeopleTests
    {
        private static readonly Guid Party = Guid.NewGuid();

        private PlayerDirectory _players;
        private IChatPeople _people;

        [SetUp]
        public void SetUp()
        {
            _players = new PlayerDirectory();
            _people = new ChatPeople(_players);
        }

        private Guid Join(int client, Guid party = default, double mutedMinutes = 0d)
        {
            var account = Guid.NewGuid();
            var standing = new PlayerStanding { Party = party, MutedUntilUtc = DateTime.UtcNow.AddMinutes(mutedMinutes) };
            _players.Join(client, new PlayerIdentity(account, Guid.NewGuid(), "Player", standing));
            return account;
        }

        [Test]
        public void TheWriter_IsTheOneOnThisConnection()
        {
            var account = Join(3);
            Join(4, mutedMinutes: 5d);
            Assert.That(_people.TryGetWriter(3, out var writer, out var muted));
            Assert.That((writer, muted), Is.EqualTo((account, false)));
            Assert.That(_people.TryGetWriter(4, out _, out muted) && muted);
            Assert.That(_people.TryGetWriter(5, out _, out _), Is.False);
        }

        [Test]
        public void AMute_CountsFromTheMomentTheServerKnows()
        {
            Join(3);
            Assert.That(_players.TryGetClient(3, out var player));
            _players.SetStanding(player.Character, new PlayerStanding { MutedUntilUtc = DateTime.UtcNow.AddHours(1d) });
            Assert.That(_people.TryGetWriter(3, out _, out var muted) && muted);
        }

        [Test]
        public void WhoLeftButStillStands_ReadsNothing()
        {
            Join(3, Party);
            Join(4, Party);
            _players.SetBody(40, 4);
            _players.ClientLeft(4);
            Assert.That(_players.All.Count, Is.EqualTo(2), "the body is still there");
            var readers = new List<int>();
            _people.AddReaders(readers);
            Assert.That(readers, Is.EqualTo(new[] { 3 }));
            Assert.That(_people.AreTogether(3, 4), Is.False);
            Assert.That(_people.TryGetWriter(4, out _, out _), Is.False);
        }

        [Test]
        public void TheParty_IsTheOneOfThisMoment()
        {
            Join(1, Party);
            Join(2, Party);
            Join(3, Guid.NewGuid());
            Join(4);
            Join(5);
            Assert.That(_people.AreTogether(1, 2));
            Assert.That(_people.AreTogether(1, 3), Is.False);
            Assert.That(_people.AreTogether(4, 5), Is.False, "two without a party are not in the same one");
            Assert.That(_people.HasParty(1));
            Assert.That(_people.HasParty(4), Is.False);
            Assert.That(_people.HasParty(9), Is.False);

            Assert.That(_players.TryGetClient(2, out var player));
            _players.SetStanding(player.Character, default);
            Assert.That(_people.AreTogether(1, 2), Is.False);
        }

        [Test]
        public void ABlock_IsTheOneOfThisMoment_AndCountsBothWays()
        {
            Join(1);
            Join(2);
            Assert.That(_people.AreApart(1, 2), Is.False);
            Assert.That(_players.TryGetClient(1, out var one));
            Assert.That(_players.TryGetClient(2, out var two));
            _players.SetStanding(one.Character, new PlayerStanding { ApartFrom = new[] { two.Character } });
            Assert.That(_people.AreApart(1, 2) && _people.AreApart(2, 1));
            Assert.That(_people.AreApart(1, 9) || _people.AreApart(9, 1), Is.False);
            _players.SetStanding(one.Character, default);
            Assert.That(_people.AreApart(1, 2), Is.False);
        }

        [Test]
        public void ABlock_DoesNotCount_WhenOneOfThemIsAnAdmin([Values] bool byTheAdmin)
        {
            Join(1);
            Join(2);
            Join(3);
            Assert.That(_players.TryGetClient(1, out var admin));
            Assert.That(_players.TryGetClient(2, out var player));
            Assert.That(_players.TryGetClient(3, out var third));
            _players.SetStanding(admin.Character, new PlayerStanding { Role = PlayerRole.Admin, ApartFrom = byTheAdmin ? new[] { player.Character } : null });
            _players.SetStanding(player.Character, new PlayerStanding { ApartFrom = byTheAdmin ? new[] { third.Character } : new[] { admin.Character, third.Character } });
            Assert.That(_people.AreApart(1, 2) || _people.AreApart(2, 1), Is.False);
            Assert.That(_players.AreApart(admin, player), "for a trade it still counts");
            Assert.That(_people.AreApart(2, 3) && _people.AreApart(3, 2), "two ordinary players");
        }

        [Test]
        public void WithoutABody_ThereIsNoPlace()
        {
            Join(1);
            Assert.That(_people.TryGetPlace(1, out _), Is.False, "not spawned yet");
            _players.SetBody(987654, 1);
            Assert.That(_people.TryGetPlace(1, out _), Is.False, "a body that is not there any more");
            Assert.That(_people.TryGetPlace(2, out _), Is.False);
        }
    }
}
