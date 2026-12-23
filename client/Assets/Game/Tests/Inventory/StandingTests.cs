using System;
using System.Collections.Generic;
using Game.Contracts.Api;
using Game.Contracts.GameServer;
using Game.Inventory.Match;
using Game.Net;
using NUnit.Framework;
using UnityEngine;

namespace Game.Inventory.Tests
{
    /// <summary>Who a saved player is, and how role, party, mute and ban reach the match while it plays.</summary>
    public sealed class StandingTests
    {
        /// <summary>The API as the features ask it: answers at once, through JSON as on the wire.</summary>
        private sealed class FakeRunApi : IRunApi
        {
            public readonly List<string> Routes = new List<string>();
            public PlayerStandingDto[] Players = Array.Empty<PlayerStandingDto>();
            public int Status = 200;
            public bool IsSilent;

            public void Get<T>(string route, Action<int, T, string> answer)
                where T : class
            {
                Routes.Add(route);
                if (IsSilent)
                {
                    return;
                }

                var json = JsonUtility.ToJson(new RunPlayersResponse { players = Players });
                answer(Status, Status == 200 ? JsonUtility.FromJson<T>(json) : null, Status == 200 ? string.Empty : "test");
            }

            public void Post<T>(string route, object body, Action<int, T, string> answer)
                where T : class => throw new NotSupportedException();
        }

        private static readonly SaveOptions Options = new SaveOptions { ServerId = "1", MapId = "test", Build = "test" };
        private static readonly Guid Party = new Guid("11111111-2222-4333-8444-555555555555");

        private FakeRunApi _run;
        private FakeSaveApi _api;
        private TestMatch _match;
        private double _now;
        private List<(int Client, JoinRefusal Why)> _sentAway;

        [SetUp]
        public void SetUp()
        {
            PlayerServices.Directory.Clear();
            PlayerServices.RunApi = _run = new FakeRunApi();
            _api = new FakeSaveApi();
            _now = 0d;
            _sentAway = new List<(int, JoinRefusal)>();
        }

        [TearDown]
        public void TearDown()
        {
            PlayerServices.Directory.Clear();
            PlayerServices.RunApi = null;
        }

        private void StartMatch()
        {
            _match = new TestMatch(server =>
            {
                server.SaveApi = _api;
                server.Clock = () => _now;
                server.SendAway = (client, why) => _sentAway.Add((client, why));
            }, Options);
            Run(0.2d);
        }

        private void Run(double seconds)
        {
            for (var end = _now + seconds; _now < end; _now += 1d / 30d)
            {
                _match.Run(1);
                _api.Deliver();
            }
        }

        private JoinRefusal? Ask(int client, string ticket, ulong page = 1)
        {
            JoinRefusal? answer = null;
            _match.Server.Join(client, ticket, page, false, why => answer = why);
            Run(1d);
            return answer;
        }

        /// <summary>As <c>FishNetJoin</c> does it when the server lets a client in.</summary>
        private PlayerRecord LetIn(int client, string character)
        {
            Assert.That(Ask(client, character), Is.EqualTo(JoinRefusal.None));
            Assert.That(_match.Server.TryGetIdentity(client, out var who));
            PlayerServices.Directory.Join(client, who);
            Assert.That(PlayerServices.Directory.TryGetClient(client, out var player));
            return player;
        }

        private PlayerStandingDto Says(string character, string role = PlayerRoles.Player, string party = "", string banned = "") =>
            new PlayerStandingDto { accountId = _api.AccountOf(character), characterId = character, role = role, partyId = party, bannedUntil = banned };

        private static string InAnHour => DateTime.UtcNow.AddHours(1).ToString("o");

        [Test]
        public void AnIdentity_IsWhatTheApiSaidWithTheTicket()
        {
            var character = _api.NewCharacter();
            _api.Standing = Says(character, PlayerRoles.Admin, Party.ToString());
            StartMatch();
            Assert.That(_match.Server.TryGetIdentity(3, out _), Is.False, "nobody is in");
            Assert.That(Ask(3, character), Is.EqualTo(JoinRefusal.None));
            Assert.That(_match.Server.TryGetIdentity(3, out var who));
            Assert.That((who.Account, who.Character, who.Name), Is.EqualTo((new Guid(_api.AccountOf(character)), new Guid(character), "x")));
            Assert.That(who.Standing, Is.EqualTo(new PlayerStanding { Role = PlayerRole.Admin, Party = Party }));
        }

        [Test]
        public void AnotherWindow_BringsTheNewestStanding_ToThePlayerThatIsThereAlready()
        {
            var character = _api.NewCharacter();
            StartMatch();
            Assert.That(Ask(3, character), Is.EqualTo(JoinRefusal.None));
            Assert.That(_match.Server.TryGetIdentity(3, out var before));
            Assert.That(before.Standing, Is.EqualTo(new PlayerStanding()), "an API that does not know standings yet");

            _api.Standing = Says(character, PlayerRoles.Admin, Party.ToString());
            Assert.That(Ask(4, character, page: 2), Is.EqualTo(JoinRefusal.None));
            Assert.That(_match.Server.TryGetIdentity(3, out _), Is.False, "it lost its character");
            Assert.That(_match.Server.TryGetIdentity(4, out var who));
            Assert.That((who.Character, who.Standing), Is.EqualTo(
                (before.Character, new PlayerStanding { Role = PlayerRole.Admin, Party = Party })));
        }

        [Test]
        public void AServerThatSavesNothing_KnowsNobody()
        {
            var match = new TestMatch();
            Assert.That(match.Server.TryGetIdentity(1, out _), Is.False);
        }

        [Test]
        public void RoleAndParty_ChangeWhileItPlays()
        {
            var character = _api.NewCharacter();
            StartMatch();
            Run(5d);
            Assert.That(_run.Routes, Is.Empty, "nobody to ask about");
            var player = LetIn(3, character);
            _run.Players = new[] { Says("nonsense"), Says(Guid.NewGuid().ToString(), PlayerRoles.Admin), Says(character, PlayerRoles.Admin, Party.ToString()) };
            Run(3d);
            Assert.That(_run.Routes, Has.All.EqualTo(ApiRoutes.GameServerPlayers));
            Assert.That(player.Standing, Is.EqualTo(new PlayerStanding { Role = PlayerRole.Admin, Party = Party }));

            _run.Players = new[] { Says(character) };
            Run(3d);
            Assert.That(player.Standing, Is.EqualTo(new PlayerStanding()));
        }

        /// <summary>ADR 042: known at the join, new ones within the poll's two seconds, and kept while the API is away.</summary>
        [Test]
        public void Blocks_ComeWithTheJoin_AndChangeWhileItPlays()
        {
            var (asa, bo) = (_api.NewCharacter(), _api.NewCharacter());
            StartMatch();
            var first = LetIn(3, asa);
            _api.Standing = Says(bo);
            _api.Standing.apartFrom = new[] { asa, "nonsense" };
            _run.IsSilent = true;
            var second = LetIn(4, bo);
            var players = PlayerServices.Directory;
            Assert.That(players.AreApart(first, second), "the one who was there first has not heard of it yet");

            var match = StandingPoll.Seconds + 0.2d;
            var (one, two) = (Says(asa), Says(bo));
            var poll = new StandingPoll(_run, players, _ => Assert.Fail("nobody is banned"));
            (_run.IsSilent, _run.Players) = (false, new[] { one, two });
            poll.Tick(100d);
            Assert.That(players.AreApart(first, second), Is.False, "the block was taken back");

            (one.apartFrom, two.apartFrom) = (new[] { bo }, new[] { asa });
            poll.Tick(100d + match);
            Assert.That(players.AreApart(second, first));
            _run.Status = 0;
            poll.Tick(200d);
            Assert.That(players.AreApart(second, first), "no answer: the last word counts");
        }

        [Test]
        public void ABannedPlayer_IsSentAway()
        {
            var character = _api.NewCharacter();
            StartMatch();
            LetIn(3, character);
            _run.Players = new[] { Says(character, banned: DateTime.UtcNow.AddHours(-1).ToString("o")) };
            Run(3d);
            Assert.That(_sentAway, Is.Empty, "that ban is over");

            _run.Players = new[] { Says(character, banned: InAnHour) };
            Run(2.5d);
            Assert.That(_sentAway, Has.Member((3, JoinRefusal.Banned)));

            PlayerServices.Directory.SetBody(100, 3);
            PlayerServices.Directory.ClientLeft(3);
            _sentAway.Clear();
            Run(3d);
            Assert.That(_sentAway, Is.Empty, "only the body is left");
        }

        [Test]
        public void WhenTheApiFails_EverybodyKeepsWhatTheyHad_AndSavingGoesOn()
        {
            var character = _api.NewCharacter();
            _api.Standing = Says(character, PlayerRoles.Admin, Party.ToString());
            StartMatch();
            var player = LetIn(3, character);
            foreach (var status in new[] { 0, 404, 500 })
            {
                (_run.Status, _run.Players) = (status, new[] { Says(character) });
                var asked = _run.Routes.Count;
                Run(10d);
                Assert.That(_run.Routes.Count - asked, Is.InRange(4, 6));
            }

            Assert.That(player.Standing, Is.EqualTo(new PlayerStanding { Role = PlayerRole.Admin, Party = Party }));
            Assert.That(_match.Server.Saving, Is.EqualTo(SaveStatus.Ready));
        }

        [Test]
        public void AThousandFailures_ChangeNothing_AndASlowAnswerIsWaitedFor()
        {
            var players = new PlayerDirectory();
            var standing = new PlayerStanding { Role = PlayerRole.Admin };
            players.Join(1, new PlayerIdentity(Guid.NewGuid(), Guid.NewGuid(), "x", standing));
            var poll = new StandingPoll(_run, players, _ => Assert.Fail("nobody is banned"));
            _run.Status = 500;
            for (var i = 0; i < 1000; i++)
            {
                poll.Tick(i * StandingPoll.Seconds);
            }

            Assert.That(_run.Routes, Has.Count.EqualTo(1000));
            Assert.That(players.All[0].Standing, Is.EqualTo(standing));

            _run.IsSilent = true;
            poll.Tick(5000d);
            poll.Tick(6000d);
            Assert.That(_run.Routes, Has.Count.EqualTo(1001), "one question at a time");
        }

        [Test]
        public void WhatTheApiLeavesOutOrWeDoNotKnow_IsAnOrdinaryPlayer()
        {
            Assert.That(StandingPoll.Read(null), Is.EqualTo(new PlayerStanding()));
            Assert.That(StandingPoll.Read(new PlayerStandingDto()), Is.EqualTo(new PlayerStanding()));
            Assert.That(StandingPoll.Read(new PlayerStandingDto { role = "king", partyId = "?", mutedUntil = "soon", bannedUntil = "", apartFrom = new[] { "", "x" } }),
                Is.EqualTo(new PlayerStanding()));

            var read = StandingPoll.Read(new PlayerStandingDto { mutedUntil = "2030-01-02T03:04:05Z", bannedUntil = "2030-01-02T05:04:05+02:00" });
            var time = new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            Assert.That((read.MutedUntilUtc, read.BannedUntilUtc), Is.EqualTo((time, time)));
            Assert.That(read.MutedUntilUtc.Kind, Is.EqualTo(DateTimeKind.Utc));
        }

        [TestCase("{\"resumed\":true}")]
        [TestCase("{\"resumed\":true,\"standing\":null}")]
        public void AJoinAnswerWithoutAStanding_IsAnOrdinaryPlayer(string json) =>
            Assert.That(StandingPoll.Read(JsonUtility.FromJson<RedeemTicketResponse>(json).standing), Is.EqualTo(new PlayerStanding()));

        [Test]
        public void AFeatureThatThrows_DoesNotStopTheTick()
        {
            var api = new HttpRunApi(new SaveOptions { ApiUrl = "http://localhost:1", Token = "t" }, () => null);
            var answered = 0;
            api.Get<RunPlayersResponse>(ApiRoutes.GameServerPlayers, (_, _, _) => throw new InvalidOperationException("broken"));
            api.Get<RunPlayersResponse>(ApiRoutes.GameServerPlayers, (_, _, _) => answered++);
            UnityEngine.TestTools.LogAssert.Expect(LogType.Exception, "InvalidOperationException: broken");
            api.Tick();
            Assert.That(answered, Is.EqualTo(1));
            api.Close();
        }

        [Test]
        public void BeforeTheRunHasStarted_ACallIsAnsweredWithNothing_ButLater()
        {
            var api = new HttpRunApi(new SaveOptions { ApiUrl = "http://localhost:1", Token = "t" }, () => null);
            var answers = new List<(int, RunPlayersResponse, string)>();
            api.Get<RunPlayersResponse>(ApiRoutes.GameServerPlayers, (status, answer, code) => answers.Add((status, answer, code)));
            api.Post<RunPlayersResponse>(ApiRoutes.GameServerModeration, null, (status, answer, code) => answers.Add((status, answer, code)));
            Assert.That(answers, Is.Empty, "never from inside the call");
            api.Tick();
            Assert.That(answers, Is.EqualTo(new[] { (0, (RunPlayersResponse)null, ""), (0, (RunPlayersResponse)null, "") }));
            api.Tick();
            Assert.That(answers, Has.Count.EqualTo(2));
            api.Close();
        }
    }
}
