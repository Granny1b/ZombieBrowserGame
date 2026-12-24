using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Game.Admin;
using Game.Admin.Server;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Game.Contracts.Content;
using Game.Contracts.GameServer;
using Game.DevTools.Editor;
using Game.Inventory;
using Game.Inventory.Editor;
using Game.Net;
using Game.Weapons;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Game.Tests.Admin
{
    /// <summary>
    /// ADR 045 on the server: new weapon numbers, the countdown to a restart, lines for everybody, and the smaller wishes of an
    /// admin. That others can do none of it is in <see cref="AdminServerTests"/>.
    /// </summary>
    public sealed class AdminWeaponsTests
    {
        private const int Anna = 1, Bob = 2, Cora = 3; // Anna and Cora are admins
        private const string Rifle = "weapon.ar_carbine";

        private WeaponCatalog _build, _activeBefore;
        private PlayerDirectory _players;
        private AdminWorld _world;
        private AdminApi _api;
        private AdminServer _server;
        private readonly AdminMessage _message = new AdminMessage();
        private readonly List<ServerNews> _news = new List<ServerNews>();
        private readonly List<string> _log = new List<string>();
        private uint _tick;

        [SetUp]
        public void SetUp()
        {
            _activeBefore = WeaponCatalog.Active;
            _build = PublishedCatalog.Copy(ItemContentGenerator.LoadItems().Weapons);
            foreach (var weapon in _build.Weapons.Where(w => StarterWeaponsGenerator.WeaponIds.Contains(w.Id)))
            {
                StarterWeaponsGenerator.FillWeapon(weapon, weapon.Id); // the owner's own numbers may be anything
            }

            RunningWeapons.Begin(_build, ItemContent.ProblemsWith);
            RunningWeapons.Asked = WeaponVersionLoader.Latest;
            _players = new PlayerDirectory();
            _world = new AdminWorld();
            _api = new AdminApi();
            _server = new AdminServer();
            _server.Begin(_world, _players, null, () => _api);
            _tick = 1000;
            _log.Clear();
            Application.logMessageReceived += OnLog;
            ComeIn(Anna, "Anna", PlayerRole.Admin);
            ComeIn(Bob, "Bob", PlayerRole.Player);
            ComeIn(Cora, "Cora", PlayerRole.Admin);
            Run();
        }

        [TearDown]
        public void TearDown()
        {
            Application.logMessageReceived -= OnLog;
            _server.End();
            var used = WeaponCatalog.Active;
            RunningWeapons.Begin(null);
            WeaponCatalog.SetActive(_activeBefore);
            if (used != null && used != _build)
            {
                PublishedCatalog.Drop(used);
            }

            PublishedCatalog.Drop(_build);
        }

        private void OnLog(string text, string stack, LogType type) => _log.Add(text);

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

        private void Run(int ticks = 1)
        {
            for (var i = 0; i < ticks; i++)
            {
                _server.Tick(++_tick);
            }
        }

        /// <summary>Sends it; the answer may come later.</summary>
        private void Send(int client, in AdminRequest request)
        {
            Run(6); // not too often
            _server.Receive(client, request);
            Run();
        }

        private AdminAnswer Ask(int client, in AdminRequest request)
        {
            Send(client, request);
            return Answer(client);
        }

        private AdminAnswer Answer(int client)
        {
            Assert.That(_server.Compose(client, _message) && _message.Answers.Count == 1, "there is one answer");
            return _message.Answers[0].Answer;
        }

        private bool HasAnswer(int client) => _server.Compose(client, _message) && _message.Answers.Count > 0;

        private static ServerNewsKind[] Kinds(IEnumerable<ServerNews> news) => news.Select(n => n.Kind).ToArray();

        private List<ServerNews> NewsOf(int client)
        {
            _server.ComposeNews(client, _news);
            return _news.ToList();
        }

        private bool IsRestarting => _world.Done.Any(d => d.StartsWith("restart"));

        private WeaponChange Damage(int steps = 1)
        {
            var number = WeaponTuning.Find(WeaponTuning.Damage);
            var weapon = _build.IndexOf(Rifle);
            return new WeaponChange(weapon, number.Key, number.Get(WeaponCatalog.Active.Weapons[weapon]) + steps * number.Step);
        }

        private AdminRequest Publish(params WeaponChange[] changes) => new AdminRequest
        {
            Number = 7, Action = AdminAction.Publish, Seen = RunningWeapons.Version, Seconds = 30, Changes = changes.Length > 0 ? changes : new[] { Damage() },
        };

        private static ContentVersionListResponse List(params long[] ids) => new ContentVersionListResponse
        {
            versions = ids.Select(id => new ContentVersionDto { id = id, publishedAt = "2026-12-24T10:00:00Z", publishedBy = "in the game", notes = "" }).ToArray(),
        };

        private static ContentSnapshotResponse Stored(PublishContentRequest request, long id)
        {
            var sent = JsonUtility.FromJson<PublishContentRequest>(JsonUtility.ToJson(request));
            return new ContentSnapshotResponse
            {
                version = new ContentVersionDto { id = id, contentHash = sent.contentHash }, schemaVersion = sent.schemaVersion,
                weapons = sent.weapons, ammo = sent.ammo, rules = sent.rules,
            };
        }

        private static PublishContentResponse Made(long id) => new PublishContentResponse { version = new ContentVersionDto { id = id } };

        /// <summary>The server started with this version.</summary>
        private void Play(long version)
        {
            var problems = new List<string>();
            Assert.That(RunningWeapons.TryUse(Stored(WeaponContentMapper.ToPublishRequest(_build, "", "x"), version), problems), string.Join("\n", problems));
            RunningWeapons.Asked = WeaponVersionLoader.Latest;
        }

        private void NobodyWasDisturbed()
        {
            Run();
            Assert.That(IsRestarting, Is.False);
            Assert.That(NewsOf(Bob), Is.Empty);
        }

        // ------------------------------------------------------------------ publish

        /// <summary>Seen in a browser: after the first change there was no version to go back to.</summary>
        [Test]
        public void TheVeryFirstChange_StoresTheNumbersOfTheBuildBefore()
        {
            WeaponCatalog.Active.Manifest.VersionId = 3; // a build that was published to another database once
            var change = Damage();
            var old = WeaponCatalog.Active.FindWeapon(Rifle).DamageCentiHp;
            Send(Anna, Publish(change));
            _api.Asked[0].Answer(200, List(), "");
            var first = ((RunPublishRequest)_api.Asked[1].Body).content;
            Assert.That((first.baseVersionId, first.weapons.Single(w => w.id == Rifle).damageCentiHp), Is.EqualTo((0L, old)));
            NobodyWasDisturbed();
            _api.Asked[1].Answer(201, Made(1), "");
            NobodyWasDisturbed();
            var second = ((RunPublishRequest)_api.Asked[2].Body).content;
            Assert.That((second.baseVersionId, second.weapons.Single(w => w.id == Rifle).damageCentiHp), Is.EqualTo((1L, change.Value)));
            _api.Asked[2].Answer(201, Made(2), "");
            Assert.That(Answer(Anna), Is.EqualTo(AdminAnswer.Done));
            Assert.That(_message.Published, Is.EqualTo(2));
            Assert.That(_world.Done, Is.EqualTo(new[] { "restart 30" }));
        }

        [Test]
        public void WhenOnlyTheNumbersOfTheBuildWereStored_TheNextTryGoesOn()
        {
            Send(Anna, Publish());
            _api.Asked[0].Answer(200, List(), "");
            _api.Asked[1].Answer(201, Made(1), "");
            _api.Asked[2].Answer(400, null, "");
            Assert.That(Answer(Anna), Is.EqualTo(AdminAnswer.BadNumbers));
            NobodyWasDisturbed();

            // The page allows the next try only when the newest version runs.
            Send(Anna, new AdminRequest { Number = 8, Action = AdminAction.Versions });
            _api.Asked[3].Answer(200, List(1), "");
            Assert.That(Answer(Anna), Is.EqualTo(AdminAnswer.Done));
            Assert.That((_message.HasVersions, _message.Running, _message.Newest), Is.EqualTo((true, 1L, 1L)));

            Send(Anna, Publish());
            _api.Asked[4].Answer(200, List(1), "");
            Assert.That(((RunPublishRequest)_api.Asked[5].Body).content.baseVersionId, Is.EqualTo(1));
            _api.Asked[5].Answer(201, Made(2), "");
            Assert.That(IsRestarting, Is.True);
        }

        [Test]
        public void NewNumbers_AreCheckedStoredAndOnlyThenTheCountdownStarts()
        {
            Play(12);
            var hash = WeaponCatalog.Active.ComputeHash();
            var change = Damage();
            Send(Anna, Publish(change));
            Assert.That(_api.Asked.Single().Route, Is.EqualTo(ApiRoutes.ContentVersions));
            _api.Asked[0].Answer(200, List(12, 11), "");
            Assert.That(_api.Asked.Count, Is.EqualTo(2));
            Assert.That(_api.Asked[1].Route, Is.EqualTo(ApiRoutes.GameServerContentWeapons));
            var body = (RunPublishRequest)_api.Asked[1].Body;
            Assert.That((body.actorAccountId, body.content.baseVersionId), Is.EqualTo((Account("Anna").ToString(), 12L)));
            Assert.That(body.content.weapons.Single(w => w.id == Rifle).damageCentiHp, Is.EqualTo(change.Value));
            Assert.That(body.content.publishedBy + body.content.notes, Does.Not.Contain("Anna"));
            NobodyWasDisturbed();
            Assert.That(HasAnswer(Anna), Is.False, "not stored yet");

            _api.Asked[1].Answer(201, Made(13), "");
            Assert.That(_world.Done, Is.EqualTo(new[] { "restart 30" }));
            Assert.That(Answer(Anna), Is.EqualTo(AdminAnswer.Done));
            Assert.That((_message.HasReport, _message.ReportOf, _message.Published, _message.Problems.Count), Is.EqualTo((true, (ushort)7, 13L, 0)));
            Run();
            foreach (var client in new[] { Anna, Bob, Cora })
            {
                var news = NewsOf(client).Single();
                Assert.That((news.Kind, news.Seconds), Is.EqualTo((ServerNewsKind.RestartForWeapons, (byte)30)));
            }

            Assert.That((WeaponCatalog.Active.ComputeHash(), RunningWeapons.Version), Is.EqualTo((hash, 12L)), "the running game keeps its numbers");
            Assert.That(_log.Single(l => l.Contains("publishes")), Does.Match("^\\[Admin\\] \"Anna\" \\(account .*\\): publishes version 13 of the weapon numbers \\(before: 12\\): .+ -> "));
        }

        private static IEnumerable<TestCaseData> Refusals()
        {
            TestCaseData Of(string name, AdminAnswer answer, Action<AdminWeaponsTests> before, Func<AdminRequest, AdminRequest> change = null) =>
                new TestCaseData(answer, before, change ?? (r => r)).SetName("ARefusal_DisturbsNobody: " + name);
            yield return Of("the build's numbers", AdminAnswer.NotLatest, _ => RunningWeapons.Asked = 0);
            yield return Of("a fixed version", AdminAnswer.NotLatest, _ => RunningWeapons.Asked = 12);
            yield return Of("the page saw other numbers", AdminAnswer.Outdated, _ => { }, r => { r.Seen = 5; return r; });
            yield return Of("not saving", AdminAnswer.NotSaving, t => t._world.Trouble = RestartAnswer.NotSaving);
            yield return Of("just started", AdminAnswer.TooSoon, t => t._world.Trouble = RestartAnswer.TooSoon);
            yield return Of("ending", AdminAnswer.Ending, t => t._world.Trouble = RestartAnswer.Ending);
            yield return Of("nothing starts it again", AdminAnswer.NoRestart, t => t._world.Trouble = RestartAnswer.NotThisServer);
            yield return Of("a countdown runs", AdminAnswer.RestartPlanned, t => t._world.Trouble = RestartAnswer.AlreadyPlanned);
            yield return Of("no accounts", AdminAnswer.NoAccounts, t => t._api = null);
            yield return Of("15 seconds", AdminAnswer.Wrong, _ => { }, r => { r.Seconds = 15; return r; });
            yield return Of("no changes", AdminAnswer.Wrong, _ => { }, r => { r.Changes = Array.Empty<WeaponChange>(); return r; });
            yield return Of("null for changes", AdminAnswer.Wrong, _ => { }, r => { r.Changes = null; return r; });
            yield return Of("too many changes", AdminAnswer.Wrong, _ => { }, r => { r.Changes = Enumerable.Repeat(r.Changes[0], AdminLimits.Changes + 1).ToArray(); return r; });
            yield return Of("back to nothing", AdminAnswer.Wrong, _ => { }, r => { (r.Action, r.Version) = (AdminAction.BackTo, 0); return r; });
        }

        [TestCaseSource(nameof(Refusals))]
        public void ARefusal_DisturbsNobody(AdminAnswer expected, Action<AdminWeaponsTests> before, Func<AdminRequest, AdminRequest> change)
        {
            var api = _api;
            before(this);
            Assert.That(Ask(Anna, change(Publish())), Is.EqualTo(expected));
            Assert.That(api.Asked, Is.Empty, "the API was not even asked");
            NobodyWasDisturbed();
        }

        [Test]
        public void NumbersThatBreakARule_AreRefusedInPlainWords()
        {
            var weapon = _build.IndexOf(Rifle);
            foreach (var change in new[]
                     {
                         new WeaponChange(weapon, WeaponTuning.Damage, 100), new WeaponChange(weapon, WeaponTuning.Damage, int.MaxValue),
                         new WeaponChange(weapon, 200, 1), new WeaponChange(60000, WeaponTuning.Damage, 3000),
                     })
            {
                Assert.That(Ask(Anna, Publish(change)), Is.EqualTo(AdminAnswer.BadNumbers));
                Assert.That(_message.HasReport && _message.Published == 0 && _message.Problems.Count > 0);
                Assert.That(_message.Problems.All(p => p.Length > 10 && !p.Contains(Rifle)), string.Join("\n", _message.Problems));
            }

            Assert.That(_api.Asked, Is.Empty);
            NobodyWasDisturbed();
        }

        [Test]
        public void WhenTheApiHasNewerNumbers_NothingIsStored()
        {
            Play(12);
            Send(Anna, Publish());
            _api.Asked[0].Answer(200, List(13, 12), "");
            Assert.That(Answer(Anna), Is.EqualTo(AdminAnswer.Outdated));
            Assert.That(_api.Asked.Count, Is.EqualTo(1));
            NobodyWasDisturbed();
        }

        [TestCase(409, ApiErrorCodes.ContentOutdated, "x", AdminAnswer.Outdated)]
        [TestCase(400, ApiErrorCodes.InvalidRequest, "The rifle is too strong.", AdminAnswer.BadNumbers)]
        [TestCase(403, ApiErrorCodes.NotAllowed, "x", AdminAnswer.Refused)]
        [TestCase(404, "", "", AdminAnswer.OldApi)]
        [TestCase(500, "", "", AdminAnswer.Refused)]
        [TestCase(201, "", "", AdminAnswer.NoAnswer)]
        public void WhatTheApiRefuses_IsSaid_AndDisturbsNobody(int status, string code, string text, AdminAnswer expected)
        {
            Play(12);
            _api.Text = text;
            Send(Anna, Publish());
            _api.Asked[0].Answer(200, List(12), "");
            LogAssert.Expect(LogType.Warning, new Regex("did not publish weapon numbers: " + expected));
            _api.Asked[1].Answer(status, null, code);
            Assert.That(Answer(Anna), Is.EqualTo(expected));
            Assert.That(_message.Problems, Is.EqualTo(text.Length > 0 && status >= 400 ? new[] { text } : Array.Empty<string>()));
            NobodyWasDisturbed();

            Send(Cora, Publish());
            Assert.That(HasAnswer(Cora), Is.False, "the next one can try at once");
        }

        [Test]
        public void WithoutAnAnswer_TheSameIsSentOnceMore()
        {
            Play(12);
            Send(Anna, Publish());
            _api.Asked[0].Answer(200, List(12), "");
            _api.Asked[1].Answer(0, null, "");
            Assert.That(_api.Asked.Count, Is.EqualTo(3));
            Assert.That(((RunPublishRequest)_api.Asked[2].Body).content, Is.SameAs(((RunPublishRequest)_api.Asked[1].Body).content));
            NobodyWasDisturbed();
            _api.Asked[2].Answer(200, Made(1), ""); // it had been stored the first time
            Assert.That(Answer(Anna), Is.EqualTo(AdminAnswer.Done));
            Assert.That(IsRestarting);
        }

        /// <summary>It may be stored: it is asked about again, whatever has happened here meanwhile.</summary>
        [TestCase(200)]
        [TestCase(403)]
        public void WithoutAnAnswer_TheSameIsSentOnceMore_AlsoWhenTheAdminHasLeft(int status)
        {
            Play(12);
            Send(Anna, Publish());
            _api.Asked[0].Answer(200, List(12), "");
            Go(Anna);
            if (status == 403)
            {
                LogAssert.Expect(LogType.Warning, new Regex("did not publish weapon numbers: NoAnswer .they may be stored all the same"));
            }

            _api.Asked[1].Answer(0, null, "");
            Assert.That(_api.Asked.Count, Is.EqualTo(3));
            _api.Asked[2].Answer(status, status == 200 ? Made(1) : null, status == 200 ? "" : ApiErrorCodes.NotAllowed);
            Assert.That(IsRestarting, Is.EqualTo(status == 200));
        }

        [Test]
        public void WithoutAnyAnswer_ItIsSaid()
        {
            Play(12);
            Send(Anna, Publish());
            _api.Asked[0].Answer(200, List(12), "");
            _api.Asked[1].Answer(0, null, "");
            _api.Asked[2].Answer(0, null, "");
            Assert.That(Answer(Anna), Is.EqualTo(AdminAnswer.NoAnswer));
            Assert.That(_api.Asked.Count, Is.EqualTo(3));
            NobodyWasDisturbed();
        }

        [Test]
        public void TwoAdmins_CannotPublishAtTheSameTime()
        {
            Play(12);
            Send(Anna, Publish());
            Assert.That(Ask(Cora, Publish(Damage(2))), Is.EqualTo(AdminAnswer.Busy));
            Assert.That(Ask(Cora, new AdminRequest { Action = AdminAction.Restart, Seconds = 10 }), Is.EqualTo(AdminAnswer.Busy));
            _api.Asked[0].Answer(200, List(12), "");
            _api.Asked[1].Answer(201, Made(1), "");
            Assert.That(Answer(Anna), Is.EqualTo(AdminAnswer.Done));
            Assert.That(Ask(Cora, Publish(Damage(2))), Is.EqualTo(AdminAnswer.RestartPlanned));
            Assert.That(Ask(Cora, new AdminRequest { Action = AdminAction.Restart, Seconds = 10 }), Is.EqualTo(AdminAnswer.RestartPlanned));

            Assert.That(Ask(Cora, new AdminRequest { Action = AdminAction.StopRestart }), Is.EqualTo(AdminAnswer.Done), "any admin can stop it");
            Send(Cora, Publish(Damage(2)));
            _api.Asked.Last().Answer(200, List(1), "");
            Assert.That(Answer(Cora), Is.EqualTo(AdminAnswer.Outdated), "Anna's numbers are stored but not played yet: they must not be undone");
            Assert.That(_world.Done, Is.EqualTo(new[] { "restart 30", "stop" }));
        }

        [Test]
        public void ARoleThatGoesMeanwhile_StoresNothing()
        {
            Play(12);
            Send(Anna, Publish());
            _players.SetStanding(Character("Anna"), new PlayerStanding { Role = PlayerRole.Player });
            _api.Asked[0].Answer(200, List(12), "");
            Assert.That(_api.Asked.Count, Is.EqualTo(1));
            Assert.That(HasAnswer(Anna), Is.False);
            NobodyWasDisturbed();
        }

        [Test]
        public void ARestartThatIsNotPossibleAnyMore_StoresNothing()
        {
            Play(12);
            Send(Anna, Publish());
            _world.Trouble = RestartAnswer.NotSaving;
            _api.Asked[0].Answer(200, List(12), "");
            Assert.That(Answer(Anna), Is.EqualTo(AdminAnswer.NotSaving));
            Assert.That(_api.Asked.Count, Is.EqualTo(1));
        }

        [Test]
        public void OnceStored_TheRestartComes_AlsoWhenTheAdminHasLeft()
        {
            Play(12);
            Send(Anna, Publish());
            _api.Asked[0].Answer(200, List(12), "");
            Go(Anna);
            _api.Asked[1].Answer(201, Made(1), "");
            Assert.That(IsRestarting);
            Run();
            Assert.That(Kinds(NewsOf(Bob)), Is.EqualTo(new[] { ServerNewsKind.RestartForWeapons }));
        }

        [Test]
        public void StoredButNoRestart_IsSaid()
        {
            Play(12);
            Send(Anna, Publish());
            _api.Asked[0].Answer(200, List(12), "");
            _world.Trouble = RestartAnswer.NotSaving; // between the question and the answer
            LogAssert.Expect(LogType.Warning, new Regex("no restart now \\(NotSaving\\): version 1 is played after the next one"));
            _api.Asked[1].Answer(201, Made(1), "");
            Assert.That(Answer(Anna), Is.EqualTo(AdminAnswer.Later));
            Assert.That(_message.Published, Is.EqualTo(1));
        }

        [Test]
        public void AnAnswerAfterTheServerStopped_DoesNothing()
        {
            Play(12);
            Send(Anna, Publish());
            _server.End();
            _api.Asked[0].Answer(200, List(12), "");
            Assert.That(_api.Asked.Count, Is.EqualTo(1));
            Assert.That(IsRestarting, Is.False);
        }

        [Test]
        public void SomethingThatGoesWrongOnTheWay_DoesNotBlockTheNextOne()
        {
            Send(Anna, Publish());
            LogAssert.Expect(LogType.Exception, new Regex("NullReference"));
            _api.Asked[0].Answer(200, new ContentVersionListResponse { versions = new ContentVersionDto[] { null } }, "");
            Assert.That(Answer(Anna), Is.EqualTo(AdminAnswer.Wrong));
            Send(Cora, Publish());
            Assert.That(_api.Asked.Count, Is.EqualTo(2));
        }

        // ------------------------------------------------------------------ back to an older version

        private AdminRequest Back(long version) => new AdminRequest
        {
            Number = 8, Action = AdminAction.BackTo, Seen = RunningWeapons.Version, Version = version, Seconds = 10,
        };

        [Test]
        public void AnOlderVersion_IsPublishedAsANewOne()
        {
            var changed = Damage(2);
            var old = Stored(WeaponPublishing.FromChanges(new[] { changed }, new List<string>()), 5);
            Play(12);
            Send(Anna, Back(5));
            _api.Asked[0].Answer(200, List(12, 5), "");
            Assert.That(_api.Asked[1].Route, Is.EqualTo(ApiRoutes.ContentVersionWeaponsFor(5)));
            _api.Asked[1].Answer(200, old, "");
            var body = (RunPublishRequest)_api.Asked[2].Body;
            Assert.That((body.content.contentHash, body.content.baseVersionId), Is.EqualTo((old.version.contentHash, 12L)));
            _api.Asked[2].Answer(201, Made(13), "");
            Assert.That(Answer(Anna), Is.EqualTo(AdminAnswer.Done));
            Assert.That(_message.Published, Is.EqualTo(13));
            Assert.That(_world.Done, Is.EqualTo(new[] { "restart 10" }));
        }

        [Test]
        public void AVersionThatIsNotThere_OrChangesNothing_IsRefusedInWords()
        {
            Play(12);
            Send(Anna, Back(5));
            _api.Asked[0].Answer(200, List(12), "");
            _api.Asked[1].Answer(404, null, "");
            Assert.That(Answer(Anna), Is.EqualTo(AdminAnswer.BadNumbers));
            Assert.That(_message.Problems, Is.EqualTo(new[] { "There is no version 5." }));

            Send(Anna, Back(12));
            _api.Asked[2].Answer(200, List(12), "");
            _api.Asked[3].Answer(200, Stored(WeaponContentMapper.ToPublishRequest(_build, "", "x"), 12), "");
            Assert.That(Answer(Anna), Is.EqualTo(AdminAnswer.BadNumbers));
            Assert.That(_message.Problems.Single(), Does.StartWith("Nothing would change"));
            Assert.That(_api.Asked.Count, Is.EqualTo(4), "nothing was stored");
            NobodyWasDisturbed();
        }

        [Test]
        public void TheVersions_AreTheNewestTen_AndWhatRunsIsKnownWithoutTheApi()
        {
            Play(12);
            var ask = new AdminRequest { Action = AdminAction.Versions };
            Send(Anna, ask);
            _api.Asked[0].Answer(200, List(Enumerable.Range(1, 14).Select(i => (long)i).ToArray()), "");
            Assert.That(Answer(Anna), Is.EqualTo(AdminAnswer.Done));
            Assert.That((_message.HasVersions, _message.Running, _message.Asked, _message.Newest), Is.EqualTo((true, 12L, WeaponVersionLoader.Latest, 14L)));
            Assert.That(_message.Versions.Select(v => v.Id), Is.EqualTo(new long[] { 14, 13, 12, 11, 10, 9, 8, 7, 6, 5 }));
            Assert.That(DateTimeOffset.FromUnixTimeSeconds(_message.Versions[0].PublishedAt).UtcDateTime, Is.EqualTo(new DateTime(2026, 12, 24, 10, 0, 0)));

            Send(Anna, ask);
            _api.Asked[1].Answer(0, null, "");
            Assert.That(Answer(Anna), Is.EqualTo(AdminAnswer.NoAnswer));
            Assert.That((_message.HasVersions, _message.Running, _message.Newest, _message.Versions.Count), Is.EqualTo((true, 12L, -1L, 0)));
            _api = null;
            Assert.That(Ask(Anna, ask), Is.EqualTo(AdminAnswer.NoAccounts));
            Assert.That(_message.HasVersions && _message.Running == 12);
        }

        // ------------------------------------------------------------------ restart and lines for everybody

        [Test]
        public void ACountdown_IsToldOnceToEverybody_AndToWhoComesLater_AlsoWithoutItsAdmin()
        {
            Assert.That(Ask(Anna, new AdminRequest { Action = AdminAction.Restart, Seconds = 60 }), Is.EqualTo(AdminAnswer.Done));
            Assert.That(Kinds(NewsOf(Bob)), Is.EqualTo(new[] { ServerNewsKind.Restart }));
            Assert.That(NewsOf(Bob), Is.Empty);
            Go(Anna);
            _world.RestartIn = 41.2f;
            Run(30);
            Assert.That(NewsOf(Bob), Is.Empty);
            ComeIn(9, "Dan", PlayerRole.Player);
            Assert.That(NewsOf(9).Single().Seconds, Is.EqualTo(42));
            Go(9);
            ComeIn(9, "Eve", PlayerRole.Player);
            Assert.That(NewsOf(9).Count, Is.EqualTo(1), "the same number, another player");
        }

        [Test]
        public void AStoppedCountdown_IsTold_AndTheNextOneIsNews()
        {
            Assert.That(Ask(Anna, new AdminRequest { Action = AdminAction.StopRestart }), Is.EqualTo(AdminAnswer.Nothing));
            Ask(Anna, new AdminRequest { Action = AdminAction.Restart, Seconds = 60 });
            NewsOf(Bob);
            Assert.That(Ask(Cora, new AdminRequest { Action = AdminAction.StopRestart }), Is.EqualTo(AdminAnswer.Done));
            Assert.That(Kinds(NewsOf(Bob)), Is.EqualTo(new[] { ServerNewsKind.RestartStopped }));
            Run();
            Assert.That(NewsOf(Bob), Is.Empty);
            Ask(Anna, new AdminRequest { Action = AdminAction.Restart, Seconds = 10 });
            Assert.That(NewsOf(Bob).Single().Seconds, Is.EqualTo(10));

            _world.RestartIn = null; // it is over, or the server ends for another reason: nobody stopped it
            Run();
            Assert.That(NewsOf(Bob), Is.Empty);
        }

        [TestCase(0)]
        [TestCase(11)]
        [TestCase(255)]
        public void OtherTimes_AreRefused(int seconds) =>
            Assert.That(Ask(Anna, new AdminRequest { Action = AdminAction.Restart, Seconds = (byte)seconds }), Is.EqualTo(AdminAnswer.Wrong));

        [Test]
        public void ThePage_OffersTheTimesOfTheRules() => Assert.That(AdminLimits.RestartSeconds.All(s => ServerRestart.IsChoice(s)));

        [Test]
        public void ALineForEverybody_IsClean_ComesOnce_AndIsInNoLog()
        {
            Assert.That(Ask(Anna, new AdminRequest { Action = AdminAction.Say, Text = " the secret\nword " }), Is.EqualTo(AdminAnswer.Done));
            foreach (var client in new[] { Anna, Bob, Cora })
            {
                var line = NewsOf(client).Single();
                Assert.That((line.Kind, line.Text), Is.EqualTo((ServerNewsKind.Message, "the secret word")));
            }

            Run();
            Assert.That(NewsOf(Bob), Is.Empty);
            Assert.That(_log.Single(l => l.Contains("writes a line to everybody (15 characters)")), Does.Contain("\"Anna\""));
            Assert.That(_log.Any(l => l.Contains("secret")), Is.False);
            foreach (var nothing in new[] { null, "", " \n\u202E " })
            {
                Assert.That(Ask(Anna, new AdminRequest { Action = AdminAction.Say, Text = nothing }), Is.EqualTo(AdminAnswer.Wrong));
                Assert.That(NewsOf(Bob), Is.Empty);
            }
        }

        // ------------------------------------------------------------------ bag, crate, zombies

        [Test]
        public void ALookIntoABag_IsAnsweredOnce_AndIsLogged()
        {
            _world.Carried.Add(new CarriedItem(InventoryPlace.Backpack, 2, 4, 30, 0, 0, default));
            var look = new AdminRequest { Action = AdminAction.Bag, Player = Character("Bob") };
            Assert.That(Ask(Anna, look), Is.EqualTo(AdminAnswer.Done));
            Assert.That((_message.HasBag, _message.BagOf), Is.EqualTo((true, Character("Bob"))));
            Assert.That(_message.Bag, Is.EqualTo(_world.Carried));
            Assert.That(_log.Any(l => l.Contains("looks at what \"Bob\"")));
            _server.Receive(Anna, new AdminRequest { Action = AdminAction.Watch, On = true });
            Run(40);
            Assert.That(_server.Compose(Anna, _message) && _message.HasPlayers && !_message.HasBag, "one answer for one click");
            Assert.That(_server.Compose(Cora, _message) && !_message.HasBag, "and not for the other admin");

            _world.Bodies[Bob + 100] = default;
            Assert.That(Ask(Anna, look), Is.EqualTo(AdminAnswer.Dead));
            look.Player = Character("Nobody");
            Assert.That(Ask(Anna, look), Is.EqualTo(AdminAnswer.Gone));
        }

        [TestCase(0, 1, true)]
        [TestCase(0, 20 * 30, true)]
        [TestCase(0, 20 * 30 + 1, false)]
        [TestCase(0, 0, false)]
        [TestCase(0, 65535, false)]
        [TestCase(1, 20, true)]
        [TestCase(1, 21, false)]
        [TestCase(2, 1, false)]
        [TestCase(65535, 1, false)]
        public void ACrateWithOneThing_HasLimits(int item, int amount, bool isFine)
        {
            var crate = new AdminRequest { Action = AdminAction.ItemCrate, Item = (ushort)item, Amount = (ushort)amount };
            Assert.That(Ask(Anna, crate), Is.EqualTo(isFine ? AdminAnswer.Done : AdminAnswer.Wrong));
            Assert.That(_world.Done.Count, Is.EqualTo(isFine ? 1 : 0));
        }

        [Test]
        public void CratesOfBothKinds_CountTogether()
        {
            var crate = new AdminRequest { Action = AdminAction.ItemCrate, Item = 0, Amount = 5 };
            for (var i = 0; i < AdminServer.MaxCrates; i++)
            {
                Assert.That(Ask(Anna, crate), Is.EqualTo(AdminAnswer.Done));
            }

            Assert.That(Ask(Cora, crate), Is.EqualTo(AdminAnswer.TooMany));
        }

        [Test]
        public void ZombiesNear_AreRemoved_WithinLimits()
        {
            var remove = new AdminRequest { Action = AdminAction.RemoveZombies, Metres = 25 };
            Assert.That(Ask(Anna, remove), Is.EqualTo(AdminAnswer.Done));
            Assert.That(_world.Done, Is.EqualTo(new[] { "remove 25" }));
            _world.ZombiesNear = 0;
            Assert.That(Ask(Anna, remove), Is.EqualTo(AdminAnswer.Nothing));
            foreach (var metres in new byte[] { 0, AdminLimits.RemoveMetres + 1, 255 })
            {
                Assert.That(Ask(Anna, new AdminRequest { Action = AdminAction.RemoveZombies, Metres = metres }), Is.EqualTo(AdminAnswer.Wrong));
            }

            _world.HasZombies = false;
            Assert.That(Ask(Anna, remove), Is.EqualTo(AdminAnswer.NoZombies));
            _world.HasZombies = true;
            _world.Bodies[Anna + 100] = default;
            Assert.That(Ask(Anna, remove), Is.EqualTo(AdminAnswer.Dead));
            Assert.That(_world.Done.Count, Is.EqualTo(2));
        }

        // ------------------------------------------------------------------ bans

        [Test]
        public void TheListOfBans_GoesToWhoAsked()
        {
            Send(Anna, new AdminRequest { Action = AdminAction.Bans });
            Assert.That(_api.Asked.Single().Route, Is.EqualTo(ApiRoutes.GameServerBans));
            Assert.That(((BanListRequest)_api.Asked[0].Body).actorAccountId, Is.EqualTo(Account("Anna").ToString()));
            _api.Asked[0].Answer(200, new BanListResponse
            {
                more = true,
                bans = new[]
                {
                    new BanDto { accountId = Account("Zoe").ToString(), action = ModerationActions.Ban, characterNames = new[] { "Zoe", "Zo\ne" }, until = "2027-01-01T00:00:00Z", givenAt = "", reason = "why\n" },
                    new BanDto { accountId = Account("Zoe").ToString(), action = ModerationActions.Mute },
                    new BanDto { accountId = "nonsense", action = ModerationActions.Mute },
                    new BanDto { accountId = Account("Yan").ToString(), action = "something new" },
                },
            }, "");
            Assert.That(Answer(Anna), Is.EqualTo(AdminAnswer.Done));
            Assert.That(_message.HasBans && _message.MoreBans && _message.Bans.Count == 2);
            var ban = _message.Bans[0];
            Assert.That((ban.Account, ban.IsMute, ban.Names, ban.Reason, ban.GivenAt), Is.EqualTo((Account("Zoe"), false, "Zoe, Zo e", "why", 0L)));
            Assert.That(DateTimeOffset.FromUnixTimeSeconds(ban.Until).Year, Is.EqualTo(2027));
            Assert.That((_message.Bans[1].IsMute, _message.Bans[1].Names, _message.Bans[1].Reason), Is.EqualTo((true, "", "")));
            Assert.That(_server.Compose(Cora, _message) && !_message.HasBans);
        }

        [TestCase(true, ModerationActions.Ban)]
        [TestCase(false, ModerationActions.Mute)]
        public void ABan_EndsAlsoForSomebodyWhoWasNeverHere(bool isBan, string action)
        {
            var end = new AdminRequest { Action = AdminAction.EndBan, Account = Account("Zoe"), On = isBan };
            Send(Anna, end);
            var body = (ModerationRequest)_api.Asked.Single().Body;
            Assert.That((body.actorAccountId, body.targetAccountId, body.action, body.minutes),
                Is.EqualTo((Account("Anna").ToString(), Account("Zoe").ToString(), action, 0)));
            _api.Asked[0].Answer(200, new ModerationResponse(), "");
            Assert.That(Answer(Anna), Is.EqualTo(AdminAnswer.Done));
            Send(Anna, end);
            _api.Asked[1].Answer(403, null, ApiErrorCodes.NotAllowed);
            Assert.That(Answer(Anna), Is.EqualTo(AdminAnswer.NotThisRun), "an admin now");
            end.Account = Guid.Empty;
            Assert.That(Ask(Anna, end), Is.EqualTo(AdminAnswer.Wrong));
        }

        [Test]
        public void WithAnOldApi_TheListOfBansSaysSo()
        {
            Send(Anna, new AdminRequest { Action = AdminAction.Bans });
            _api.Asked[0].Answer(404, null, "");
            Assert.That(Answer(Anna), Is.EqualTo(AdminAnswer.OldApi));
            Assert.That(_message.HasBans, Is.False);
        }

        // ------------------------------------------------------------------ the client's copy

        [Test]
        public void TheClient_KeepsEachPartUntilANewOneComes()
        {
            var client = new ClientAdmin();
            var full = new AdminMessage { HasBag = true, BagOf = Character("Bob"), HasVersions = true, Running = 12, Asked = -1, Newest = 12, HasBans = true, HasReport = true, ReportOf = 7 };
            full.Bag.Add(new CarriedItem(InventoryPlace.Backpack, 0, 1, 1, 0, 0, default));
            full.Problems.Add("why");
            full.Answers.Add((7, AdminAnswer.BadNumbers));
            var problems = string.Empty;
            client.Answered += (_, _) => problems = client.Report.Problems[0];
            client.Apply(full);
            Assert.That(problems, Is.EqualTo("why"), "the parts are there when the answer is told");
            full.Clear(); // the buffer is used again
            client.Apply(full);
            Assert.That((client.Bag.Of, client.Bag.Items.Count, client.Versions.Running, client.Bans.List.Count), Is.EqualTo((Character("Bob"), 1, 12L, 0)));
            client.Clear();
            Assert.That(client.Bag == null && client.Versions == null && client.Bans == null && client.Report == null);
        }

        [Test]
        public void TheCountdownOnTheClient_GoesDownByItself()
        {
            var client = new ClientNews();
            Assert.That(client.TryGetRestart(100f, out _), Is.False);
            client.Apply(new ServerNews { Kind = ServerNewsKind.RestartForWeapons, Seconds = 30 }, 100f);
            Assert.That(client.TryGetRestart(100.5f, out var left) && left == 30 && client.IsForWeapons);
            client.Apply(new ServerNews { Kind = ServerNewsKind.Message, Text = "hello" }, 101f);
            Assert.That(client.TryGetRestart(140f, out left) && left == 0, "it waits for the saving");
            Assert.That((client.Line.Text, client.LineAt), Is.EqualTo(("hello", 101f)));
            client.Apply(new ServerNews { Kind = ServerNewsKind.RestartStopped }, 141f);
            Assert.That(client.IsRestarting, Is.False);
            Assert.That(client.Line.Kind, Is.EqualTo(ServerNewsKind.RestartStopped));
            client.Clear();
            Assert.That(client.Line.Kind, Is.EqualTo(ServerNewsKind.None));
        }
    }
}
