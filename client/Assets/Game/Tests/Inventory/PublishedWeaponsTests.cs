using System;
using System.Collections.Generic;
using System.Linq;
using Game.Contracts.Api;
using Game.Contracts.Content;
using Game.Core;
using Game.Inventory.Editor;
using Game.Net;
using Game.Net.Combat;
using Game.Weapons;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Game.Inventory.Tests
{
    /// <summary>A published version of the weapon numbers in the running game (ADR 040).</summary>
    public sealed class PublishedWeaponsTests
    {
        private const string Rifle = "weapon.ar_carbine";

        private WeaponCatalog _build, _activeBefore;
        private List<string> _problems;

        [SetUp]
        public void Begin()
        {
            _activeBefore = WeaponCatalog.Active;
            _build = ItemContentGenerator.LoadItems().Weapons;
            _problems = new List<string>();
            RunningWeapons.Begin(_build, ItemContent.ProblemsWith);
        }

        [TearDown]
        public void End()
        {
            RunningWeapons.Begin(null);
            WeaponCatalog.SetActive(_activeBefore);
        }

        /// <summary>What the API answers for this catalog, through real JSON.</summary>
        internal static ContentSnapshotResponse Publish(WeaponCatalog catalog, long id = 7)
        {
            var sent = JsonUtility.FromJson<PublishContentRequest>(JsonUtility.ToJson(WeaponContentMapper.ToPublishRequest(catalog, "test", "test")));
            return new ContentSnapshotResponse
            {
                version = new ContentVersionDto { id = id, contentHash = sent.contentHash, publishedAt = "2026-12-23T12:00:00Z", publishedBy = "test", notes = "" },
                schemaVersion = sent.schemaVersion, weapons = sent.weapons, ammo = sent.ammo, rules = sent.rules,
            };
        }

        /// <summary>A version in which the owner changed something.</summary>
        internal static ContentSnapshotResponse Changed(WeaponCatalog build, Action<WeaponCatalog> edit, long id = 7)
        {
            var edited = PublishedCatalog.Copy(build);
            edit(edited);
            var snapshot = Publish(edited, id);
            PublishedCatalog.Drop(edited);
            return snapshot;
        }

        private static void OneMoreRound(WeaponCatalog c) => c.FindWeapon(Rifle).MagazineSize++;

        [Test]
        public void EveryWeapon_ComesBackWithTheSameHash()
        {
            var copy = PublishedCatalog.TryMake(_build, Publish(_build), _problems, ItemContent.ProblemsWith);

            Assert.That(_problems, Is.Empty);
            Assert.That(copy.Weapons.Select(w => (w.Id, w.ComputeHash())), Is.EqualTo(_build.Weapons.Select(w => (w.Id, w.ComputeHash()))));
            Assert.That(copy.Ammo.Select(a => (a.Id, a.ComputeHash())), Is.EqualTo(_build.Ammo.Select(a => (a.Id, a.ComputeHash()))));
            Assert.That(copy.ComputeHash(), Is.EqualTo(_build.ComputeHash()));
            Assert.That(copy.StarterKit.ComputeHash(), Is.EqualTo(_build.StarterKit.ComputeHash()));
            Assert.That(copy.PublishedVersion, Is.EqualTo(7));
        }

        [Test]
        public void ANewNumber_IsInTheGame_AndNotInTheFiles()
        {
            var before = EditorJsonUtility.ToJson(_build.FindWeapon(Rifle));

            Assert.That(RunningWeapons.TryUse(Changed(_build, OneMoreRound), _problems), Is.True, string.Join("\n", _problems));

            Assert.That(WeaponCatalog.Active.FindWeapon(Rifle).MagazineSize, Is.EqualTo(_build.FindWeapon(Rifle).MagazineSize + 1));
            Assert.That(RunningWeapons.Version, Is.EqualTo(7));
            Assert.That(EditorJsonUtility.ToJson(_build.FindWeapon(Rifle)), Is.EqualTo(before));
            Assert.That(EditorUtility.IsDirty(_build.FindWeapon(Rifle)), Is.False);
        }

        [Test]
        public void TheJoinHash_FollowsTheNumbers_ThereAndBack()
        {
            var ofBuild = SharedContent.Hash;
            RunningWeapons.TryUse(Changed(_build, OneMoreRound), _problems);
            Assert.That(SharedContent.Hash, Is.Not.EqualTo(ofBuild));

            RunningWeapons.UseBuild();
            Assert.That(SharedContent.Hash, Is.EqualTo(ofBuild));
            Assert.That(WeaponCatalog.Active, Is.SameAs(_build));
        }

        [Test]
        public void NamesAndModels_StayThoseOfTheBuild()
        {
            var snapshot = Changed(_build, c =>
            {
                c.FindWeapon(Rifle).DisplayName = "Other";
                c.FindWeapon(Rifle).ModelId = "weapon.other";
                c.Ammo[0].DisplayName = "Other";
            });
            var copy = PublishedCatalog.TryMake(_build, snapshot, _problems);
            Assert.That(copy.FindWeapon(Rifle).DisplayName, Is.EqualTo(_build.FindWeapon(Rifle).DisplayName));
            Assert.That(copy.FindWeapon(Rifle).ModelId, Is.EqualTo(_build.FindWeapon(Rifle).ModelId));
            Assert.That(copy.Ammo[0].DisplayName, Is.EqualTo(_build.Ammo[0].DisplayName));
        }

        private static readonly (string Name, Action<ContentSnapshotResponse> Break, string Says)[] Bad =
        {
            ("no version", s => s.version = null, "no complete version"),
            ("no rules", s => s.rules = null, "no complete version"),
            ("another layout", s => s.schemaVersion++, "layout"),
            ("a missing weapon", s => s.weapons = s.weapons.Skip(1).ToArray(), "is missing"),
            ("a weapon too many", s => s.weapons = s.weapons.Append(new WeaponDefinitionDto { id = "weapon.new" }).ToArray(), "not in this build"),
            ("weapons in another order", s => Array.Reverse(s.weapons), "another order"),
            ("a weapon twice", s => s.weapons = s.weapons.Append(s.weapons[0]).ToArray(), "another order"),
            ("missing ammo", s => s.ammo = s.ammo.Skip(1).ToArray(), "is missing"),
            ("ammo in another order", s => Array.Reverse(s.ammo), "another order"),
            ("another type", s => s.weapons[0].weaponClass = s.weapons[0].weaponClass == WeaponClasses.Sniper ? WeaponClasses.Shotgun : WeaponClasses.Sniper, "the type"),
            ("other places for parts", s => s.weapons[0].attachmentSlots = new[] { "nowhere" }, "places for parts"),
            ("a number that was not published", s => s.weapons[0].damageCentiHp++, "was published"),
            ("a word nobody knows", s => s.rules.respawnRule = "?", "respawn rule"),
        };

        [TestCaseSource(nameof(BadNames))]
        public void AVersionThatDoesNotFit_IsRefused_AndNothingChanges(string name)
        {
            var (_, breakIt, says) = Bad.Single(b => b.Name == name);
            var hash = SharedContent.Hash;
            var snapshot = Publish(_build);
            breakIt(snapshot);

            Assert.That(RunningWeapons.TryUse(snapshot, _problems), Is.False);

            Assert.That(string.Join("\n", _problems), Does.Contain(says));
            Assert.That(WeaponCatalog.Active, Is.SameAs(_build));
            Assert.That(RunningWeapons.Version, Is.Zero);
            Assert.That(SharedContent.Hash, Is.EqualTo(hash));
        }

        private static IEnumerable<string> BadNames() => Bad.Select(b => b.Name);

        [Test]
        public void NumbersAgainstTheRules_AreRefused_AlsoWhenTheHashIsRight()
        {
            var snapshot = Changed(_build, c => c.FindWeapon(Rifle).Rpm = 100000);
            Assert.That(RunningWeapons.TryUse(snapshot, _problems), Is.False);
            Assert.That(string.Join("\n", _problems), Does.Contain(Rifle));
        }

        [Test]
        public void TheStarterKit_IsMadeFromTheNewNumbers()
        {
            var id = _build.StarterKit.Sidearm.Id;
            RunningWeapons.TryUse(Changed(_build, c => c.FindWeapon(id).MagazineSize++), _problems);
            Assert.That(_problems, Is.Empty);

            Assert.That(WeaponCatalog.Active.StarterKit.TryBuild(WeaponCatalog.Active, out var loadout, out _), Is.True);
            Assert.That(loadout.Sidearm.Settings.MagazineSize, Is.EqualTo(_build.FindWeapon(id).MagazineSize + 1));
        }

        // ------------------------------------------------------------------ from the API

        private sealed class Api : IApiHttp
        {
            public readonly List<string> Asked = new List<string>();
            public int Status = 200;
            public string Body = string.Empty;

            public void Get(string route, string bearer, Action<int, string> answer)
            {
                Assert.That(bearer, Is.Empty, "this route needs no login, so none is sent");
                Asked.Add(route);
                answer(Status, Body);
            }

            public void Post(string route, string bearer, object body, Action<int, string> answer, float seconds) => throw new NotSupportedException();
        }

        private static WeaponVersionResult Load(Api api, long version)
        {
            LogAssert.ignoreFailingMessages = true; // a refused version is an error line
            WeaponVersionResult? result = null;
            new WeaponVersionLoader(api).Load(version, r => result = r);
            return result.Value;
        }

        [Test]
        public void AVersion_IsAskedForOnce()
        {
            var api = new Api { Body = JsonUtility.ToJson(Changed(_build, OneMoreRound)) };
            Assert.That(Load(api, 7), Is.EqualTo(WeaponVersionResult.Used));
            var active = WeaponCatalog.Active;
            Assert.That(Load(api, 7), Is.EqualTo(WeaponVersionResult.Used));

            Assert.That(api.Asked, Is.EqualTo(new[] { ApiRoutes.ContentVersionWeaponsFor(7) }));
            Assert.That(WeaponCatalog.Active, Is.SameAs(active));
            Assert.That(Load(api, 0), Is.EqualTo(WeaponVersionResult.Used));
            Assert.That(WeaponCatalog.Active, Is.SameAs(_build));
        }

        [TestCase(0, "", WeaponVersionResult.NoAnswer, JoinRefusal.NotReady)]
        [TestCase(502, "<html>", WeaponVersionResult.NoAnswer, JoinRefusal.NotReady)]
        [TestCase(200, "", WeaponVersionResult.NoAnswer, JoinRefusal.NotReady)]
        [TestCase(200, "{}", WeaponVersionResult.Refused, JoinRefusal.OtherVersion)]
        [TestCase(404, "{\"error\":\"no\"}", WeaponVersionResult.Refused, JoinRefusal.OtherVersion)]
        public void WhatDoesNotArrive_ChangesNothing(int status, string body, WeaponVersionResult expected, JoinRefusal why)
        {
            var api = new Api { Status = status, Body = body };
            Assert.That(Load(api, 7), Is.EqualTo(expected));
            JoinRefusal? said = null;
            ((IJoinContent)new WeaponVersionLoader(api)).Prepare(7, w => said = w);
            Assert.That(said, Is.EqualTo(why));
            Assert.That(WeaponCatalog.Active, Is.SameAs(_build));
            Assert.That(RunningWeapons.Version, Is.Zero);
        }

        [Test]
        public void AnotherVersionThanAskedFor_IsRefused()
        {
            var api = new Api { Body = JsonUtility.ToJson(Changed(_build, OneMoreRound, id: 8)) };
            Assert.That(Load(api, 7), Is.EqualTo(WeaponVersionResult.Refused));
        }

        [Test]
        public void TheLatest_IsNamedByItsNumber_AndNothingPublishedIsTheBuild()
        {
            var api = new Api { Body = JsonUtility.ToJson(Changed(_build, OneMoreRound, id: 12)) };
            Assert.That(Load(api, WeaponVersionLoader.Latest), Is.EqualTo(WeaponVersionResult.Used));
            Assert.That(RunningWeapons.Version, Is.EqualTo(12));

            Assert.That(Load(new Api { Status = 404, Body = "{\"error\":\"none\"}" }, WeaponVersionLoader.Latest), Is.EqualTo(WeaponVersionResult.Used));
            Assert.That(RunningWeapons.Version, Is.Zero);
        }

        // ------------------------------------------------------------------ late answers, and a server's start

        /// <summary>Answers when the test says so.</summary>
        private sealed class SlowApi : IApiHttp
        {
            public readonly List<Action<int, string>> Answers = new List<Action<int, string>>();

            public void Get(string route, string bearer, Action<int, string> answer) => Answers.Add(answer);

            public void Post(string route, string bearer, object body, Action<int, string> answer, float seconds) => throw new NotSupportedException();
        }

        [Test]
        public void AnAnswerThatComesTooLate_ChangesNothing()
        {
            var api = new SlowApi();
            var loader = new WeaponVersionLoader(api);
            var said = new List<string>();
            loader.Load(7, r => said.Add("7 " + r));
            loader.Load(8, r => said.Add("8 " + r));
            api.Answers[1](200, JsonUtility.ToJson(Changed(_build, OneMoreRound, id: 8)));
            api.Answers[0](200, JsonUtility.ToJson(Changed(_build, OneMoreRound, id: 7)));
            Assert.That((RunningWeapons.Version, string.Join(",", said)), Is.EqualTo((8L, "8 Used")));

            loader.Load(7, r => said.Add("7 " + r));
            loader.Cancel();
            api.Answers[2](200, JsonUtility.ToJson(Changed(_build, OneMoreRound, id: 7)));
            Assert.That((RunningWeapons.Version, said.Count), Is.EqualTo((8L, 1)));
        }

        [Test]
        public void AServer_WaitsForItsVersion()
        {
            var api = new SlowApi();
            var start = new ServerWeaponStart(new WeaponVersionLoader(api), 7);
            Assert.That(start.Tick(100f), Is.False);
            Assert.That(start.Tick(105f), Is.False);
            Assert.That(api.Answers, Has.Count.EqualTo(1), "one question at a time");
            api.Answers[0](0, string.Empty);
            Assert.That(start.Tick(105.1f), Is.False);
            Assert.That(api.Answers, Has.Count.EqualTo(2));
            api.Answers[1](200, JsonUtility.ToJson(Changed(_build, OneMoreRound)));
            Assert.That(start.Tick(106f), Is.True);
            Assert.That(RunningWeapons.Version, Is.EqualTo(7));
        }

        [Test]
        public void AServerWithoutAnAnswer_PlaysWithTheBuild_AndStaysWithIt()
        {
            LogAssert.ignoreFailingMessages = true;
            var api = new SlowApi();
            var start = new ServerWeaponStart(new WeaponVersionLoader(api), 7);
            start.Tick(0f);
            Assert.That(start.Tick(ServerWeaponStart.GiveUpSeconds - 0.1f), Is.False);
            Assert.That(start.Tick(ServerWeaponStart.GiveUpSeconds), Is.True);
            api.Answers[0](200, JsonUtility.ToJson(Changed(_build, OneMoreRound)));
            Assert.That(RunningWeapons.Version, Is.Zero, "the port is open: too late");
            Assert.That(WeaponCatalog.Active, Is.SameAs(_build));
        }

        [Test]
        public void AServerWithAVersionItCannotPlay_StartsAtOnceWithTheBuild()
        {
            LogAssert.ignoreFailingMessages = true;
            var api = new SlowApi();
            var start = new ServerWeaponStart(new WeaponVersionLoader(api), 7);
            start.Tick(0f);
            api.Answers[0](404, "{\"error\":\"no\"}");
            Assert.That(start.Tick(0.1f), Is.True);
            Assert.That((RunningWeapons.Version, SharedContentOfTheBuild()), Is.EqualTo((0L, true)));
        }

        /// <summary>ADR 045: an admin's restart helps only where the newest version was asked for, whatever came of it.</summary>
        [Test]
        public void WhatTheServerWasAskedToPlay_StaysKnown()
        {
            Assert.That(RunningWeapons.Asked, Is.Zero);
            RunningWeapons.Asked = WeaponVersionLoader.Latest;
            Assert.That(RunningWeapons.TryUse(Changed(_build, OneMoreRound), _problems));
            Assert.That((RunningWeapons.Asked, RunningWeapons.Version), Is.EqualTo((WeaponVersionLoader.Latest, 7L)));
            RunningWeapons.UseBuild();
            Assert.That((RunningWeapons.Asked, RunningWeapons.Version), Is.EqualTo((WeaponVersionLoader.Latest, 0L)));
            RunningWeapons.Begin(_build);
            Assert.That(RunningWeapons.Asked, Is.Zero, "a new start of the game");
        }

        private bool SharedContentOfTheBuild() =>
            SharedContent.Describe().Contains("weapons " + StableHash.Format(_build.ComputeHash()));
    }
}
