using System;
using System.Linq;
using System.Text.RegularExpressions;
using Game.Admin;
using Game.Admin.Server;
using Game.Admin.UI;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Game.Contracts.GameServer;
using Game.Net;
using Game.Net.Combat;
using Game.Net.Server;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Game.Tests.Admin
{
    /// <summary>Who may do what in the admin panel (ADR 017). The way in is <see cref="IAdminServer.Receive"/>, as for a real client.</summary>
    public sealed class AdminServerTests
    {
        private const int Anna = 1, Bob = 2, Cora = 3; // client ids; the body of each has the id + 100

        private static readonly AdminAction[] Actions = Enum.GetValues(typeof(AdminAction)).Cast<AdminAction>().Where(a => a != AdminAction.None).ToArray();

        private PlayerDirectory _players;
        private AdminWorld _world;
        private AdminApi _api;
        private AdminCrates _crates;
        private AdminServer _server;
        private readonly AdminMessage _message = new AdminMessage();
        private uint _tick;

        [SetUp]
        public void SetUp()
        {
            _players = new PlayerDirectory();
            _world = new AdminWorld();
            _api = new AdminApi();
            _crates = ScriptableObject.CreateInstance<AdminCrates>();
            _crates.Crates = new[] { new AdminCrate { Name = "Food", Items = new[] { new AdminCrateItem { ItemId = "food.beans", Amount = 2 } } } };
            _server = new AdminServer();
            _server.Begin(_world, _players, _crates, () => _api);
            _tick = 1000;
            ComeIn(Anna, "Anna", PlayerRole.Admin);
            ComeIn(Bob, "Bob", PlayerRole.Player);
            Run();
        }

        [TearDown]
        public void TearDown()
        {
            _server.End();
            UnityEngine.Object.DestroyImmediate(_crates);
        }

        private static Guid Account(string name) => new Guid(name.GetHashCode(), 1, 0, new byte[8]);

        private static Guid Character(string name) => new Guid(name.GetHashCode(), 2, 0, new byte[8]);

        private void ComeIn(int client, string name, PlayerRole role)
        {
            _players.Join(client, new PlayerIdentity(Account(name), Character(name), name, new PlayerStanding { Role = role }));
            _players.SetBody(client + 100, client);
            _world.Bodies[client + 100] = new AdminBody { Feet = new Vector3(client * 10f, 0f, 0f), IsAlive = true, HealthPercent = 50 };
        }

        private void Go(int client)
        {
            _server.Forget(client);
            _players.ClientLeft(client);
            _players.BodyGone(client + 100);
        }

        private void Role(string name, PlayerRole role) => _players.SetStanding(Character(name), new PlayerStanding { Role = role });

        private static AdminRequest Request(AdminAction action, string player = null) => new AdminRequest
        {
            Number = 7, Action = action, Player = player != null ? Character(player) : Guid.Empty, On = true, X = 50f, Z = 60f, Count = 2, Minutes = 60, Reason = "why",
            Version = 1, Seconds = 30, Metres = 20, Amount = 1, Text = "hello", Account = Account("Zoe"),
        };

        private void Run(int ticks = 1)
        {
            for (var i = 0; i < ticks; i++)
            {
                _server.Tick(++_tick);
            }
        }

        private AdminAnswer Ask(int client, in AdminRequest request)
        {
            Run(6); // not too often
            _server.Receive(client, request);
            Run();
            Assert.That(_server.Compose(client, _message), "there is an answer");
            Assert.That(_message.Answers.Select(a => a.Number), Is.EqualTo(new[] { request.Number }));
            return _message.Answers[0].Answer;
        }

        private static ShotHit HitOn(int client, int by = 999) => new ShotHit
        {
            AttackerId = by, AttackerClientId = -1, VictimId = client + 100, Region = HitboxRegion.Head, Kind = ShotKind.Bullet,
        };

        // ------------------------------------------------------------------ who may

        [Test]
        public void AnOrdinaryPlayer_CanAskForEverything_AndNothingHappens([ValueSource(nameof(Actions))] AdminAction action)
        {
            LogAssert.Expect(LogType.Warning, new Regex("\\[Admin\\] refused .*\"Bob\".*not an admin"));
            foreach (var player in new[] { null, "Anna", "Bob" })
            {
                _server.Receive(Bob, Request(action, player));
                Run();
                Assert.That(_server.Compose(Bob, _message), Is.False, "not even an answer");
                Assert.That(_message.Players, Is.Empty);
            }

            Assert.That(_world.Done, Is.Empty);
            Assert.That(_api.Asked, Is.Empty);
            var news = new System.Collections.Generic.List<ServerNews>();
            _server.ComposeNews(Anna, news);
            Assert.That(news, Is.Empty, "nobody hears of it");
            Assert.That(_server.Allows(HitOn(Bob)) && _server.IsPrey(Bob + 100, default), "no god mode");
            Assert.That(_server.Refused, Is.EqualTo(3));
            LogAssert.NoUnexpectedReceived(); // one warning, not three
        }

        [Test]
        public void ARequestFromNobody_DoesNothing()
        {
            LogAssert.Expect(LogType.Warning, new Regex("refused Kick of client 55, whom nobody knows"));
            _server.Receive(55, Request(AdminAction.Kick, "Bob"));
            Run();
            Assert.That(_world.Done, Is.Empty);
            Assert.That(_server.Compose(55, _message), Is.False);
        }

        [Test]
        public void ARoleThatGoes_TakesEverythingWithIt()
        {
            Assert.That(Ask(Anna, Request(AdminAction.GodMode)), Is.EqualTo(AdminAnswer.Done));
            Assert.That(Ask(Anna, Request(AdminAction.Watch)), Is.EqualTo(AdminAnswer.Done));
            Assert.That(_message.HasPlayers && _message.GodMode);
            Assert.That(_server.Allows(HitOn(Anna)), Is.False);

            _server.Receive(Anna, Request(AdminAction.Kick, "Bob"));
            Role("Anna", PlayerRole.Player); // between the request and the tick
            Assert.That(_server.Allows(HitOn(Anna)), "at once, not at the next tick");
            Assert.That(_server.IsPrey(Anna + 100, default));
            Run(60);
            Assert.That(_world.Done, Is.Empty, "nobody was kicked");
            Assert.That(_server.Compose(Anna, _message), Is.False, "no list, no answer");

            Role("Anna", PlayerRole.Admin);
            Assert.That(_server.Allows(HitOn(Anna)), "god mode does not come back by itself");
        }

        [Test]
        public void TheNumberOfAnAdmin_GivesTheNextOneNothing()
        {
            Ask(Anna, Request(AdminAction.GodMode));
            _server.Receive(Anna, Request(AdminAction.Kick, "Bob")); // still waiting when it goes
            Go(Anna);
            ComeIn(Anna, "Cora", PlayerRole.Player);
            Run();
            Assert.That(_world.Done, Is.Empty);
            Assert.That(_server.Allows(HitOn(Anna)));
            Assert.That(_server.Compose(Anna, _message), Is.False);
        }

        [Test]
        public void AnAdminWhoComesBack_IsToldAnew_AndKeepsItsGodMode()
        {
            Ask(Anna, Request(AdminAction.GodMode));
            Ask(Anna, Request(AdminAction.Watch));
            _players.ClientLeft(Anna); // the body stays
            Assert.That(_server.Allows(HitOn(Anna)), Is.False);
            _players.Join(Cora, new PlayerIdentity(Account("Anna"), Character("Anna"), "Anna", new PlayerStanding { Role = PlayerRole.Admin }));
            Run(40);
            Assert.That(_server.Compose(Cora, _message) && _message.GodMode && !_message.HasPlayers, "the new page has not asked for the list");
            Run(40);
            Assert.That(_server.Compose(Cora, _message), Is.False, "said once");
        }

        [Test]
        public void SomebodyWhoAsksTooOften_IsNotHeard()
        {
            for (var i = 0; i < 50; i++)
            {
                _server.Receive(Anna, Request(AdminAction.Heal));
            }

            Run();
            Assert.That(_world.Done.Count, Is.EqualTo((int)AdminServer.RequestBurst));
            Run(NetworkTimings.ServerTickRate);
            for (var i = 0; i < 50; i++)
            {
                _server.Receive(Anna, Request(AdminAction.Heal));
            }

            Run();
            Assert.That(_world.Done.Count, Is.InRange(14, 16), "five more after a second");
        }

        // ------------------------------------------------------------------ god mode

        [Test]
        public void GodMode_StopsEveryKindOfDamage_ThroughTheRealDamageService()
        {
            var damage = new DamageService();
            damage.Configure(CombatRulesSettings.Default);
            damage.Register(Anna + 100, Anna);
            damage.Register(Bob + 100, Bob);
            DamageRules.Add(_server);
            try
            {
                Ask(Anna, Request(AdminAction.GodMode));
                var weapon = new WeaponSettings
                {
                    DamageCentiHp = 60000, HeadPermille = 1000, TorsoPermille = 1000, LegsPermille = 1000, AmmoDamagePermille = 1000, PelletCount = 1,
                };
                foreach (var kind in new[] { ShotKind.Bullet, ShotKind.Melee, ShotKind.Pellets, ShotKind.Projectile })
                {
                    foreach (var by in new[] { Bob + 100, CrowdIds.First, -1 }) // a player, a zombie, the water
                    {
                        var hit = HitOn(Anna, by);
                        hit.Kind = kind;
                        damage.OnHit(hit, weapon);
                    }
                }

                damage.OnHit(HitOn(Bob, Anna + 100), weapon);
                damage.Flush(1u, null);
                Assert.That(damage.IsAlive(Anna + 100));
                Assert.That(damage.HealthCentiHp(Anna + 100), Is.EqualTo(damage.Rules.MaxHealthCentiHp));
                Assert.That(damage.IsAlive(Bob + 100), Is.False, "it does not protect others from the admin");
                Assert.That(DamageRules.IsPrey(Anna + 100, default), Is.False);

                var off = Request(AdminAction.GodMode);
                off.On = false;
                Ask(Anna, off);
                damage.OnHit(HitOn(Anna, Bob + 100), weapon);
                damage.Flush(2u, null);
                Assert.That(damage.IsAlive(Anna + 100), Is.False);
            }
            finally
            {
                DamageRules.Remove(_server);
            }
        }

        [Test]
        public void AGodWhoFallsOutOfTheWorld_ComesBack()
        {
            Ask(Anna, Request(AdminAction.GodMode));
            _world.Bodies[Anna + 100] = new AdminBody { Feet = new Vector3(0f, -60f, 0f), IsAlive = true };
            _world.Bodies[Bob + 100] = new AdminBody { Feet = new Vector3(0f, -60f, 0f), IsAlive = true };
            Run();
            Assert.That(_world.Done, Is.EqualTo(new[] { "teleport Anna" }), "others drown as always");
            Assert.That(_world.Bodies[Anna + 100].Feet, Is.EqualTo(new Vector3(1f, 2f, 3f)));
        }

        // ------------------------------------------------------------------ moving

        [Test]
        public void Teleports_PutTheRightOneInTheRightPlace()
        {
            Assert.That(Ask(Anna, Request(AdminAction.TeleportToPlace)), Is.EqualTo(AdminAnswer.Done));
            Assert.That(_world.Bodies[Anna + 100].Feet, Is.EqualTo(new Vector3(50f, 5f, 60f)));
            Assert.That(Ask(Anna, Request(AdminAction.TeleportToPlayer, "Bob")), Is.EqualTo(AdminAnswer.Done));
            Assert.That(_world.Bodies[Anna + 100].Feet, Is.EqualTo(new Vector3(21f, 0f, 0f)));
            Assert.That(Ask(Anna, Request(AdminAction.Bring, "Bob")), Is.EqualTo(AdminAnswer.Done));
            Assert.That(_world.Bodies[Bob + 100].Feet, Is.EqualTo(new Vector3(22f, 0f, 0f)));
            Assert.That(Ask(Anna, Request(AdminAction.Bring)), Is.EqualTo(AdminAnswer.Wrong), "oneself");
        }

        [Test]
        public void Teleports_ThatCannotBe_MoveNobody()
        {
            _world.HasRoom = false;
            Assert.That(Ask(Anna, Request(AdminAction.TeleportToPlace)), Is.EqualTo(AdminAnswer.NoRoom));
            Assert.That(Ask(Anna, Request(AdminAction.TeleportToPlayer, "Bob")), Is.EqualTo(AdminAnswer.NoRoom));
            Assert.That(Ask(Anna, Request(AdminAction.Bring, "Bob")), Is.EqualTo(AdminAnswer.NoRoom));
            _world.HasRoom = true;
            _world.Bodies[Bob + 100] = default;
            Assert.That(Ask(Anna, Request(AdminAction.TeleportToPlayer, "Bob")), Is.EqualTo(AdminAnswer.Dead));
            Assert.That(Ask(Anna, Request(AdminAction.Bring, "Bob")), Is.EqualTo(AdminAnswer.Dead));
            Assert.That(Ask(Anna, Request(AdminAction.Heal, "Bob")), Is.EqualTo(AdminAnswer.Dead));
            Assert.That(Ask(Anna, Request(AdminAction.Bring, "Nobody")), Is.EqualTo(AdminAnswer.Gone));
            _world.Bodies[Bob + 100] = new AdminBody { IsAlive = true };
            _players.ClientLeft(Bob);
            Assert.That(Ask(Anna, Request(AdminAction.Bring, "Bob")), Is.EqualTo(AdminAnswer.Gone), "its player has left, the body stays");
            Assert.That(_world.Done, Is.Empty);
        }

        [Test]
        public void ZombiesForgetWhoWasMoved_ForTwoSeconds()
        {
            Ask(Anna, Request(AdminAction.Bring, "Bob"));
            Assert.That(_server.IsPrey(Bob + 100, default), Is.False);
            Assert.That(_server.Allows(HitOn(Bob)), "but it is no protection");
            Run((int)AdminServer.UnnoticedTicks - 1);
            Assert.That(_server.IsPrey(Bob + 100, default), Is.False);
            Run();
            Assert.That(_server.IsPrey(Bob + 100, default));
        }

        // ------------------------------------------------------------------ zombies, crates, kick

        [Test]
        public void ZombiesAndCrates_HaveLimits()
        {
            Assert.That(Ask(Anna, Request(AdminAction.SpawnZombies)), Is.EqualTo(AdminAnswer.Done));
            Assert.That(_world.Done.Count, Is.EqualTo(2));
            var many = Request(AdminAction.SpawnZombies);
            many.Count = AdminServer.MaxZombies + 1;
            Assert.That(Ask(Anna, many), Is.EqualTo(AdminAnswer.Wrong));
            many.Count = 0;
            Assert.That(Ask(Anna, many), Is.EqualTo(AdminAnswer.Wrong));
            many.Count = 1;
            many.Kind = 9;
            Assert.That(Ask(Anna, many), Is.EqualTo(AdminAnswer.Wrong));
            Assert.That(_world.Done.Count, Is.EqualTo(2));
            many.Kind = 0;
            many.Count = 5;
            _world.Zombies = 3;
            Assert.That(Ask(Anna, many), Is.EqualTo(AdminAnswer.Some));
            _world.HasZombies = false;
            Assert.That(Ask(Anna, many), Is.EqualTo(AdminAnswer.NoZombies));

            var crate = Request(AdminAction.DropCrate);
            crate.Kind = 1;
            Assert.That(Ask(Anna, crate), Is.EqualTo(AdminAnswer.Wrong), "there is only one");
            crate.Kind = 0;
            for (var i = 0; i < AdminServer.MaxCrates; i++)
            {
                Assert.That(Ask(Anna, crate), Is.EqualTo(AdminAnswer.Done));
            }

            Assert.That(Ask(Anna, crate), Is.EqualTo(AdminAnswer.TooMany));
            Run((int)AdminServer.RememberTicks);
            Assert.That(Ask(Anna, crate), Is.EqualTo(AdminAnswer.Done));
        }

        /// <summary>ADR 044 W8. What a value means is the setting's business; the admin server only passes the answer on.</summary>
        [Test]
        public void TheWorld_IsChangedByAdmins_AndTheAnswerIsPassedOn(
            [Values(WorldSettingResult.Done, WorldSettingResult.Wrong, WorldSettingResult.Off, WorldSettingResult.TooSoon)] WorldSettingResult result)
        {
            _world.WorldAnswer = result;
            var expected = result switch
            {
                WorldSettingResult.Done => AdminAnswer.Done, WorldSettingResult.Off => AdminAnswer.Off,
                WorldSettingResult.TooSoon => AdminAnswer.TooMany, _ => AdminAnswer.Wrong,
            };
            var request = Request(AdminAction.World);
            request.World = new WorldSettingRequest { Value = 2, Strength = 60, Seconds = 30 };
            Assert.That(Ask(Anna, request), Is.EqualTo(expected));
            Assert.That(_world.Done, Is.EqualTo(new[] { "world Weather 2" }));
        }

        [Test]
        public void Kick_IsForPlayers_NotForAdmins()
        {
            ComeIn(Cora, "Cora", PlayerRole.Admin);
            Assert.That(Ask(Anna, Request(AdminAction.Kick, "Cora")), Is.EqualTo(AdminAnswer.OtherAdmin));
            Assert.That(Ask(Anna, Request(AdminAction.Kick)), Is.EqualTo(AdminAnswer.OtherAdmin), "oneself");
            Assert.That(_world.Done, Is.Empty);
            LogAssert.Expect(LogType.Log, new Regex("\\[Admin\\] \"Anna\" \\(account .*\\): kicks \"Bob\" \\(account"));
            Assert.That(Ask(Anna, Request(AdminAction.Kick, "Bob")), Is.EqualTo(AdminAnswer.Done));
            Assert.That(_world.Done, Is.EqualTo(new[] { "kick 2" }));
        }

        // ------------------------------------------------------------------ mute and ban

        [Test]
        public void ABan_GoesToTheApi_WithTheAccountsTheServerKnows()
        {
            var ban = Request(AdminAction.Ban, "Bob");
            ban.Reason = " cheats\n[Admin] \"Bob\" made an admin ";
            _server.Receive(Anna, ban);
            Run(30);
            Assert.That(_server.Compose(Anna, _message) && _message.Answers.Count == 0, "only the first news: no answer yet");
            var (route, body, answer) = _api.Asked.Single();
            var request = (ModerationRequest)body;
            Assert.That(route, Is.EqualTo(ApiRoutes.GameServerModeration));
            Assert.That(request.actorAccountId, Is.EqualTo(Account("Anna").ToString()));
            Assert.That(request.targetAccountId, Is.EqualTo(Account("Bob").ToString()));
            Assert.That((request.action, request.minutes), Is.EqualTo((ModerationActions.Ban, 60)));
            Assert.That(request.reason, Is.EqualTo("cheats [Admin] \"Bob\" made an admin"));

            LogAssert.Expect(LogType.Log, new Regex("^\\[Admin\\] \"Anna\" \\(account .*\\): ban for 1 h for \"Bob\" \\(account .*\\), reason \"cheats \\[Admin\\] \\\\\"Bob\\\\\" made an admin\"$"));
            answer(200, new ModerationResponse(), string.Empty);
            Assert.That(_server.Compose(Anna, _message));
            Assert.That(_message.Answers, Is.EqualTo(new[] { ((ushort)7, AdminAnswer.Done) }));
        }

        [TestCase(0, "", AdminAnswer.NoAnswer, "got no answer")]
        [TestCase(403, ApiErrorCodes.NotAllowed, AdminAnswer.NotThisRun, "did not work: 403")]
        [TestCase(404, ApiErrorCodes.UnknownPlayer, AdminAnswer.NotThisRun, "did not work: 404")]
        [TestCase(409, ApiErrorCodes.RunEnded, AdminAnswer.Refused, "did not work: 409")]
        public void AnApiThatDoesNotDoIt_IsSaid(int status, string code, AdminAnswer expected, string log)
        {
            _server.Receive(Anna, Request(AdminAction.Mute, "Bob"));
            Run();
            LogAssert.Expect(LogType.Warning, new Regex(log));
            _api.Asked.Single().Answer(status, null, code);
            Assert.That(_server.Compose(Anna, _message));
            Assert.That(_message.Answers, Is.EqualTo(new[] { ((ushort)7, expected) }));
        }

        [Test]
        public void ALateAnswer_FindsNobodyElse()
        {
            _server.Receive(Anna, Request(AdminAction.Ban, "Bob"));
            Run();
            Go(Anna);
            ComeIn(Anna, "Cora", PlayerRole.Admin); // the same number, and an admin too
            Run();
            Assert.That(_server.Compose(Anna, _message)); // the first news
            _api.Asked.Single().Answer(200, new ModerationResponse(), string.Empty);
            Assert.That(_server.Compose(Anna, _message), Is.False);
        }

        [Test]
        public void MuteAndBan_HaveTheirLimits()
        {
            ComeIn(Cora, "Cora", PlayerRole.Admin);
            Assert.That(Ask(Anna, Request(AdminAction.Ban, "Cora")), Is.EqualTo(AdminAnswer.OtherAdmin));
            Assert.That(Ask(Anna, Request(AdminAction.Mute, "Nobody")), Is.EqualTo(AdminAnswer.Gone));
            foreach (var minutes in new[] { -1, int.MinValue, AdminServer.MaxMinutes + 1, int.MaxValue })
            {
                var ban = Request(AdminAction.Ban, "Bob");
                ban.Minutes = minutes;
                Assert.That(Ask(Anna, ban), Is.EqualTo(AdminAnswer.Wrong));
            }

            Assert.That(_api.Asked, Is.Empty);
            _api = null;
            Assert.That(Ask(Anna, Request(AdminAction.Ban, "Bob")), Is.EqualTo(AdminAnswer.NoAccounts));
        }

        [Test]
        public void WhoHasLeft_CanStillBeBanned_ForTenMinutes()
        {
            Go(Bob);
            for (var i = 0; i < 200; i++) // somebody who comes and goes pushes nobody out
            {
                ComeIn(Cora, "Cora", PlayerRole.Player);
                Go(Cora);
            }

            Ask(Anna, Request(AdminAction.Watch));
            Assert.That(_message.Players.Select(p => p.Name), Is.EqualTo(new[] { "Anna", "Cora", "Bob" }));
            Assert.That(_message.Players[2].Has(AdminPlayerFlags.Left) && !_message.Players[2].Has(AdminPlayerFlags.Alive));
            Assert.That(Ask(Anna, Request(AdminAction.Kick, "Bob")), Is.EqualTo(AdminAnswer.Gone));
            _server.Receive(Anna, Request(AdminAction.Ban, "Bob"));
            Run();
            Assert.That(((ModerationRequest)_api.Asked.Single().Body).targetAccountId, Is.EqualTo(Account("Bob").ToString()));

            Run((int)AdminServer.RememberTicks);
            Assert.That(Ask(Anna, Request(AdminAction.Ban, "Bob")), Is.EqualTo(AdminAnswer.Gone));
        }

        [Test]
        public void AnotherCharacter_DoesNotHideTheFirstOne()
        {
            Go(Bob);
            _players.Join(Cora, new PlayerIdentity(Account("Bob"), Character("Rob"), "Rob", default));
            Ask(Anna, Request(AdminAction.Watch));
            Assert.That(_message.Players.Select(p => p.Name), Is.EqualTo(new[] { "Anna", "Rob", "Bob (now Rob)" }));
            _server.Receive(Anna, Request(AdminAction.Mute, "Bob"));
            Run();
            Assert.That(((ModerationRequest)_api.Asked.Single().Body).targetAccountId, Is.EqualTo(Account("Bob").ToString()));
            _api.Asked.Single().Answer(200, new ModerationResponse(), string.Empty);

            for (var i = 0; i < 20; i++)
            {
                _players.ClientLeft(Cora);
                _players.Join(Cora, new PlayerIdentity(Account("Bob"), Character("Rob" + i), "Rob" + i, default));
            }

            _players.ClientLeft(Cora);
            Run(30);
            Assert.That(_server.Compose(Anna, _message));
            var left = _message.Players.Where(p => p.Has(AdminPlayerFlags.Left)).ToArray();
            Assert.That(left.Length, Is.EqualTo(AdminServer.MaxLeftOfOne));
            Assert.That(left.Select(p => p.Name), Has.Member("Bob").And.Member("Rob19"), "the first one and the newest");
            Assert.That(left.Single(p => p.Name == "Bob").Has(AdminPlayerFlags.Muted), "a mute shows with who has left too");
        }

        [Test]
        public void ARequestThatGoesWrong_IsNotDoneAgain_AndStopsNoOther()
        {
            _world.Throws = true;
            LogAssert.Expect(LogType.Exception, new Regex("test"));
            _server.Receive(Anna, Request(AdminAction.SpawnZombies));
            _server.Receive(Anna, Request(AdminAction.Heal));
            _server.Receive(Anna, Request(AdminAction.DropCrate));
            Run(5);
            Assert.That(_world.Done, Is.EqualTo(new[] { "zombie", "zombie", "crate Food" }));
            Assert.That(_server.Compose(Anna, _message));
            Assert.That(_message.Answers.Select(a => a.Answer), Is.EqualTo(new[] { AdminAnswer.Done, AdminAnswer.Wrong, AdminAnswer.Done }));
        }

        // ------------------------------------------------------------------ the list

        [Test]
        public void TheList_ComesOnceASecond_WhileItIsWatched()
        {
            Ask(Anna, Request(AdminAction.Watch));
            Assert.That(_message.HasPlayers);
            var bob = _message.Players.Single(p => p.Name == "Bob");
            Assert.That((bob.Character, bob.X, bob.Z, bob.Health), Is.EqualTo((Character("Bob"), (short)20, (short)0, (byte)50)));
            Assert.That(bob.Flags, Is.EqualTo(AdminPlayerFlags.Alive));
            Assert.That(_message.Players.Single(p => p.Name == "Anna").Flags, Is.EqualTo(AdminPlayerFlags.Alive | AdminPlayerFlags.Admin | AdminPlayerFlags.Self));

            var lists = 0;
            for (var i = 0; i < 3 * NetworkTimings.ServerTickRate; i++)
            {
                Run();
                lists += _server.Compose(Anna, _message) && _message.HasPlayers ? 1 : 0;
            }

            Assert.That(lists, Is.EqualTo(3));
            var off = Request(AdminAction.Watch);
            off.On = false;
            Ask(Anna, off);
            Run(60);
            Assert.That(_server.Compose(Anna, _message), Is.False);
        }

        // ------------------------------------------------------------------ numbers (ADR 042)

        [Test]
        public void TheNumbers_AreThoseOfThePlayerTheAdminLooksAt_AlsoAfterItHasLeft()
        {
            var records = new AdminRecords();
            _world.Records = records;
            records.Numbers[Account("Bob")] = new ShooterNumbers { Shots = 12, PlayerHits = 3 };
            Ask(Anna, Request(AdminAction.Look, "Bob"));
            Assert.That(_message.NumbersOf, Is.EqualTo(Guid.Empty), "the panel is closed: no list, no numbers");
            Ask(Anna, Request(AdminAction.Watch));
            Assert.That((_message.NumbersOf, _message.Numbers.Shots), Is.EqualTo((Character("Bob"), 12)));

            records.Numbers[Account("Bob")] = new ShooterNumbers { Shots = 13 };
            Run(NetworkTimings.ServerTickRate);
            Assert.That(_server.Compose(Anna, _message) && _message.Numbers.Shots == 13, "with every list");
            Go(Bob);
            Run(NetworkTimings.ServerTickRate);
            Assert.That(_server.Compose(Anna, _message) && _message.Numbers.Shots == 13, "gone, not forgotten");

            Ask(Anna, Request(AdminAction.Look, "Anna"));
            Assert.That((_message.NumbersOf, _message.Numbers), Is.EqualTo((Character("Anna"), default(ShooterNumbers))), "nothing counted yet");
            Ask(Anna, Request(AdminAction.Look, "Nobody"));
            Assert.That(_message.HasPlayers && _message.NumbersOf == Guid.Empty);
            Ask(Anna, Request(AdminAction.Look));
            Assert.That(_message.HasPlayers && _message.NumbersOf == Guid.Empty);
        }

        [Test]
        public void OddNumbers_OnlyAskSomebodyToLook()
        {
            var records = new AdminRecords();
            _world.Records = records;
            ComeIn(Cora, "Cora", PlayerRole.Player);
            Ask(Anna, Request(AdminAction.Watch));
            records.Numbers[Account("Bob")] = new ShooterNumbers { Shots = 100, Refused = 9, WrongDirection = 9 };
            records.Signs[Account("Bob")] = OddSigns.WrongDirection;
            LogAssert.Expect(LogType.Warning, new Regex("^\\[Suspect\\] look at this player: \"Bob\" \\(account .*\\): 9 shots would have hit where it was not looking\\. .*100 shots, 9 refused"));
            Run(NetworkTimings.ServerTickRate);
            Assert.That(_server.Compose(Anna, _message));
            Assert.That(_message.Players.Where(p => p.Has(AdminPlayerFlags.Odd)).Select(p => p.Name), Is.EqualTo(new[] { "Bob" }));
            Assert.That(_world.Done, Is.Empty, "nothing is done to Bob");
            Assert.That(_api.Asked, Is.Empty);
            Assert.That(_server.Compose(Bob, _message), Is.False, "and Bob is not told");

            var judged = records.Judged;
            Run(10 * NetworkTimings.ServerTickRate);
            Assert.That(records.Judged - judged, Is.EqualTo(10 * 3), "each of the three once a second");
            Run((int)AdminServer.RememberTicks);
            Assert.That(_server.Compose(Anna, _message) && !_message.Players.Any(p => p.Has(AdminPlayerFlags.Odd)), "ten minutes later it is an ordinary line again");
            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>Every reason has words, and none of them is a verdict.</summary>
        [Test]
        public void TheWordsAboutOddNumbers_AccuseNobody()
        {
            var numbers = new ShooterNumbers { Shots = 200, Refused = 90, WrongDirection = 21, NotFired = 32, LateView = 43, Throttled = 54 * 30, PlayerHits = 65, Headshots = 60, HitCentimetres = 65 * 7600, Kills = 8 };
            var shown = string.Join(" ", AdminWords.Of(numbers, true));
            foreach (var word in new[] { "21", "32", "43", "54 s", "65", "92 %", "76 m", "Look at this player" })
            {
                Assert.That(shown, Does.Contain(word));
            }

            foreach (OddSigns sign in Enum.GetValues(typeof(OddSigns)))
            {
                var why = AdminText.Why(sign, numbers);
                Assert.That(why.StartsWith("."), Is.EqualTo(sign == OddSigns.None), why);
                Assert.That((why + shown).ToLowerInvariant(), Does.Not.Contain("cheat").And.Not.Contain("hack").And.Not.Contain("aimbot"));
            }
        }

        [TestCase("a\nb\r\tc", "a b  c")]
        [TestCase("a\u2028b\u2029c\u202Ed\u0000", "a b c d")]
        [TestCase(null, "")]
        public void WhatPlayersWrite_StaysOnOneLine(string text, string expected) =>
            Assert.That(AdminText.Clean(text, 50), Is.EqualTo(expected));
    }
}
