using System;
using System.Collections.Generic;
using System.Linq;
using Game.Contracts.Content;
using Game.DevTools.Editor;
using Game.Inventory.Editor;
using Game.Net;
using Game.Net.Combat;
using Game.Weapons;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Inventory.Tests
{
    /// <summary>
    /// Changing weapons from inside the game (ADR 045): the list of numbers, and making a new version from changes or from an
    /// older version. The first weapons have the numbers of the code: the owner's own may be anything.
    /// </summary>
    public sealed class WeaponTuningTests
    {
        private const string Rifle = "weapon.ar_carbine", Pump = "weapon.shotgun_pump", Sniper = "weapon.sniper_bolt", Axe = "weapon.melee_fireaxe";

        private static readonly WeaponChange[] Nothing = Array.Empty<WeaponChange>();

        private WeaponCatalog _build, _activeBefore;
        private List<string> _problems;

        [SetUp]
        public void Begin()
        {
            _activeBefore = WeaponCatalog.Active;
            _build = PublishedCatalog.Copy(ItemContentGenerator.LoadItems().Weapons);
            foreach (var weapon in _build.Weapons.Where(w => StarterWeaponsGenerator.WeaponIds.Contains(w.Id)))
            {
                StarterWeaponsGenerator.FillWeapon(weapon, weapon.Id);
            }

            _problems = new List<string>();
            RunningWeapons.Begin(_build, ItemContent.ProblemsWith);
        }

        [TearDown]
        public void End()
        {
            var used = WeaponCatalog.Active;
            RunningWeapons.Begin(null);
            WeaponCatalog.SetActive(_activeBefore);
            if (used != null && used != _build)
            {
                PublishedCatalog.Drop(used);
            }

            PublishedCatalog.Drop(_build);
        }

        private static IEnumerable<string> Starters() => StarterWeaponsGenerator.WeaponIds;

        private WeaponChange Change(string id, byte number, int value) => new WeaponChange(_build.IndexOf(id), number, value);

        private PublishContentRequest Ask(params WeaponChange[] changes) => WeaponPublishing.FromChanges(changes, _problems);

        /// <summary>What the API answers after it stored this, through real JSON.</summary>
        private static ContentSnapshotResponse Stored(PublishContentRequest request, long id)
        {
            var sent = JsonUtility.FromJson<PublishContentRequest>(JsonUtility.ToJson(request));
            return new ContentSnapshotResponse
            {
                version = new ContentVersionDto { id = id, contentHash = sent.contentHash }, schemaVersion = sent.schemaVersion,
                weapons = sent.weapons, ammo = sent.ammo, rules = sent.rules,
            };
        }

        /// <summary>The server started again with this version.</summary>
        private void Use(ContentSnapshotResponse version) => Assert.That(RunningWeapons.TryUse(version, _problems), Is.True, string.Join("\n", _problems));

        private static (int, int) Copies() =>
            (Resources.FindObjectsOfTypeAll<WeaponCatalog>().Length, Resources.FindObjectsOfTypeAll<WeaponDefinition>().Length);

        // ------------------------------------------------------------------ the list of numbers

        [Test]
        public void EveryNumber_HasItsOwnKey_WordsAndLimits()
        {
            Assert.That(WeaponTuning.All.Select(n => n.Key), Is.Unique);
            foreach (var number in WeaponTuning.All)
            {
                Assert.That(WeaponTuning.Find(number.Key), Is.SameAs(number));
                Assert.That(number.Name, Is.Not.Empty);
                Assert.That((number.Key > 0, number.Per > 0, number.Step > 0, number.Min >= 0, number.Min < number.Max), Is.EqualTo((true, true, true, true, true)), number.Name);
            }

            Assert.That(WeaponTuning.Find(0), Is.Null);
            Assert.That(WeaponTuning.Find(byte.MaxValue), Is.Null);
        }

        /// <summary>The keys are on the wire: these stay as they are, new ones come behind.</summary>
        [Test]
        public void TheKeys_AreForGood() => Assert.That(
            new[]
            {
                WeaponTuning.Damage, WeaponTuning.Rate, WeaponTuning.Magazine, WeaponTuning.Reload, WeaponTuning.ReloadEmpty, WeaponTuning.ReloadRound,
                WeaponTuning.ReloadStart, WeaponTuning.Recoil, WeaponTuning.RecoilAiming, WeaponTuning.SpreadHip, WeaponTuning.SpreadAiming,
                WeaponTuning.SpreadWalking, WeaponTuning.FullDamageTo, WeaponTuning.FarDamage, WeaponTuning.FarFrom, WeaponTuning.LongestRange,
                WeaponTuning.GoodRange, WeaponTuning.Penetration, WeaponTuning.Noise, WeaponTuning.Pellets, WeaponTuning.BulletSpeed,
                WeaponTuning.BeforeHit, WeaponTuning.AfterHit, WeaponTuning.Reach,
            }, Is.EqualTo(Enumerable.Range(1, 24)));

        [TestCaseSource(nameof(Starters))]
        public void EveryNumber_WorksAtBothEnds_AndComesBack(string id)
        {
            var index = _build.IndexOf(id);
            var weapon = _build.Weapons[index];
            var hash = StableHash.Format(_build.ComputeHash());
            var numbers = WeaponTuning.On(weapon);
            Assert.That(numbers, Has.Count.GreaterThanOrEqualTo(6));
            foreach (var number in numbers)
            {
                var name = $"{id}: {number.Name}";
                var now = number.Get(weapon);
                Assert.That(WeaponTuning.Value(index, Nothing, number), Is.EqualTo(now), name);
                var (min, max) = WeaponTuning.Room(index, Nothing, number);
                Assert.That(now, Is.InRange(min, max), name);
                Assert.That((min >= number.Min, max <= number.Max, min < max), Is.EqualTo((true, true, true)), $"{name} {min} to {max}");
                foreach (var value in new[] { min, max }.Where(v => v != now))
                {
                    var request = Ask(new WeaponChange(index, number.Key, value));
                    Assert.That(string.Join("\n", _problems), Is.Empty, $"{name} = {number.Show(value)}");
                    Assert.That(request.contentHash, Is.Not.EqualTo(hash), name);

                    var played = PublishedCatalog.TryMake(_build, Stored(request, 7), _problems, ItemContent.ProblemsWith);
                    Assert.That(string.Join("\n", _problems), Is.Empty, name);
                    var arrived = number.Get(played.Weapons[index]);
                    PublishedCatalog.Drop(played);
                    Assert.That(arrived, Is.EqualTo(value), name);
                }
            }

            Assert.That(StableHash.Format(_build.ComputeHash()), Is.EqualTo(hash));
        }

        /// <summary>The outer limits are tighter than those of the game, so a refusal is always about how numbers play together.</summary>
        [TestCaseSource(nameof(Starters))]
        public void TheLimitsOfTheList_AreInsideThoseOfTheGame(string id)
        {
            var weapon = _build.FindWeapon(id);
            foreach (var number in WeaponTuning.On(weapon))
            {
                foreach (var value in new[] { number.Min, number.Max })
                {
                    var copy = Object.Instantiate(weapon);
                    number.Set(copy, value);
                    var problems = copy.Validate(_build.BakeRules(), _build.FindAmmo(copy.AmmoId));
                    Object.DestroyImmediate(copy);
                    Assert.That(problems.Where(p => p.Contains("..")), Is.Empty, $"{number.Name} = {value}");
                }
            }
        }

        [Test]
        public void AWeapon_HasOnlyTheNumbersThatDoSomething()
        {
            byte[] Keys(string id) => WeaponTuning.On(_build.FindWeapon(id)).Select(n => n.Key).ToArray();

            Assert.That(Keys(Rifle), Has.Member(WeaponTuning.Reload).And.No.Member(WeaponTuning.Pellets).And.No.Member(WeaponTuning.ReloadRound)
                .And.No.Member(WeaponTuning.BulletSpeed).And.No.Member(WeaponTuning.Reach));
            Assert.That(Keys(Pump), Has.Member(WeaponTuning.Pellets).And.Member(WeaponTuning.ReloadRound).And.No.Member(WeaponTuning.Reload));
            Assert.That(Keys(Sniper), Has.Member(WeaponTuning.BulletSpeed));
            Assert.That(Keys(Axe), Has.Member(WeaponTuning.Reach).And.Member(WeaponTuning.BeforeHit).And.No.Member(WeaponTuning.Magazine).And.No.Member(WeaponTuning.Recoil));
        }

        [Test]
        public void ANumber_IsReadAsItIsWritten()
        {
            var reload = WeaponTuning.Find(WeaponTuning.Reload);
            Assert.That(reload.Show(2400), Is.EqualTo("2.4 s"));
            foreach (var text in new[] { "2.4", "2,4", " 2.4 ", reload.Bare(2400) })
            {
                Assert.That(reload.TryRead(text, out var value), Is.True, text);
                Assert.That(value, Is.EqualTo(2400), text);
            }

            foreach (var text in new[] { null, "", "fast", "NaN", "1e30", "2.4 s", "1.000,5" })
            {
                Assert.That(reload.TryRead(text, out _), Is.False, text);
            }

            foreach (var number in WeaponTuning.All)
            {
                Assert.That(number.TryRead(number.Bare(number.Max), out var most) && most == number.Max, number.Name);
            }
        }

        // ------------------------------------------------------------------ numbers that hang together

        [Test]
        public void Recoil_IsPercentOfTheBuild_AndComesBackFromNothing()
        {
            var kicks = _build.FindWeapon(Rifle).RecoilPattern.ToArray();
            var recoil = WeaponTuning.Find(WeaponTuning.Recoil);
            var id = 0;
            foreach (var percent in new[] { 55, 0, 155, 100 })
            {
                Use(Stored(Ask(Change(Rifle, WeaponTuning.Recoil, percent)), ++id));
                Assert.That(recoil.Get(WeaponCatalog.Active.FindWeapon(Rifle)), Is.EqualTo(percent));
            }

            Assert.That(WeaponCatalog.Active.FindWeapon(Rifle).RecoilPattern, Is.EqualTo(kicks), "no rounding is left");
            Assert.That(WeaponCatalog.Active.ComputeHash(), Is.EqualTo(_build.ComputeHash()));
        }

        /// <summary>Somebody published other kicks from the editor: the page still shows how strong they are, and can go back.</summary>
        [Test]
        public void AnotherRecoil_IsShownAbout_AndCanBeReplaced()
        {
            Use(PublishedWeaponsTests.Changed(_build, c =>
            {
                c.FindWeapon(Rifle).RecoilPattern = new[] { new RecoilKick(900, 0) };
                c.FindWeapon(Rifle).RecoilLoopStart = 0;
            }));
            var recoil = WeaponTuning.Find(WeaponTuning.Recoil);
            Assert.That(recoil.Get(WeaponCatalog.Active.FindWeapon(Rifle)), Is.GreaterThan(100));

            Use(Stored(Ask(Change(Rifle, WeaponTuning.Recoil, 100)), 8));
            Assert.That(WeaponCatalog.Active.FindWeapon(Rifle).ComputeHash(), Is.EqualTo(_build.FindWeapon(Rifle).ComputeHash()));
        }

        [Test]
        public void WhatHangsOnANumber_Follows()
        {
            var sent = Ask(Change(Rifle, WeaponTuning.FullDamageTo, 12000), Change(Sniper, WeaponTuning.LongestRange, 4000), Change(Sniper, WeaponTuning.Damage, 9000),
                Change(Pump, WeaponTuning.Pellets, 8), Change(Pump, WeaponTuning.GoodRange, 800), Change(Axe, WeaponTuning.Reach, 150));
            Assert.That(string.Join("\n", _problems), Is.Empty);
            WeaponDefinitionDto Of(string id) => sent.weapons.Single(w => w.id == id);

            Assert.That(Of(Rifle).falloff[1].distanceCm, Is.GreaterThan(12000));
            Assert.That((Of(Sniper).effectiveRangeCm, Of(Sniper).zeroDistanceCm), Is.EqualTo((4000, 4000)));
            Assert.That(Of(Pump).pelletPattern, Has.Length.EqualTo(8));
            Assert.That((Of(Axe).maxRangeCm, Of(Axe).effectiveRangeCm), Is.EqualTo((150, 150)));
        }

        [Test]
        public void TheOrderOfTheChanges_DoesNotMatter()
        {
            var changes = new[]
            {
                Change(Rifle, WeaponTuning.FarFrom, 20000), Change(Rifle, WeaponTuning.FullDamageTo, 15000), Change(Rifle, WeaponTuning.GoodRange, 25000),
                Change(Rifle, WeaponTuning.LongestRange, 26000),
            };
            var one = Ask(changes);
            var other = Ask(changes.Reverse().ToArray());
            Assert.That(string.Join("\n", _problems), Is.Empty);
            Assert.That(one.contentHash, Is.EqualTo(other.contentHash));
        }

        /// <summary>More damage alone would kill too fast; with fewer shots per minute there is room for it.</summary>
        [Test]
        public void TheRoom_DependsOnTheOtherChanges()
        {
            var damage = WeaponTuning.Find(WeaponTuning.Damage);
            var index = _build.IndexOf(Rifle);
            var alone = WeaponTuning.Room(index, Nothing, damage).Max;
            var slower = WeaponTuning.Room(index, new[] { Change(Rifle, WeaponTuning.Rate, 200) }, damage).Max;
            Assert.That(slower, Is.GreaterThanOrEqualTo(alone));

            index = _build.IndexOf("weapon.pistol_light");
            alone = WeaponTuning.Room(index, Nothing, damage).Max;
            slower = WeaponTuning.Room(index, new[] { Change("weapon.pistol_light", WeaponTuning.Rate, 200) }, damage).Max;
            Assert.That(slower, Is.GreaterThan(alone));
        }

        // ------------------------------------------------------------------ refused

        private (string Name, WeaponChange[] Changes, string Says)[] Bad() => new[]
        {
            ("nothing", Nothing, "Nothing would change"),
            ("what it is already", new[] { Change(Rifle, WeaponTuning.Damage, 1900) }, "Nothing would change"),
            ("no such weapon", new[] { new WeaponChange(_build.Weapons.Length, WeaponTuning.Damage, 2000) }, "no such weapon"),
            ("a weapon below the list", new[] { new WeaponChange(-1, WeaponTuning.Damage, 2000) }, "no such weapon"),
            ("no such number", new[] { Change(Rifle, 200, 1) }, "Carbine does not have"),
            ("a number of another weapon", new[] { Change(Rifle, WeaponTuning.Reach, 200) }, "Carbine does not have"),
            ("too much", new[] { Change(Rifle, WeaponTuning.Magazine, 151) }, "Carbine: Magazine must be 1 to 150 rounds."),
            ("too little", new[] { Change(Rifle, WeaponTuning.Damage, -5) }, "Carbine: Damage must be 1 to 200 health points."),
            ("the same twice", new[] { Change(Rifle, WeaponTuning.Damage, 2000), Change(Rifle, WeaponTuning.Damage, 2100) }, "together with the other numbers"),
            ("two that do not fit", new[] { Change(Rifle, WeaponTuning.FullDamageTo, 9000), Change(Rifle, WeaponTuning.FarFrom, 5000) }, "together with the other numbers"),
            ("it kills too fast", new[] { Change(Rifle, WeaponTuning.Damage, 9000) }, "Carbine: It kills too fast"),
            ("one magazine is not enough", new[] { Change(Rifle, WeaponTuning.Magazine, 2) }, "Carbine: At"),
            ("a good one and a bad one", new[] { Change(Pump, WeaponTuning.Noise, 5000), Change(Rifle, WeaponTuning.Damage, 9000) }, "Carbine: It kills too fast"),
        };

        [Test]
        public void ARefusedChange_IsSaidInPlainWords_AndTheGameIsUntouched()
        {
            Use(Stored(Ask(Change(Rifle, WeaponTuning.Noise, 9000)), 7));
            var (active, hash, joined) = (WeaponCatalog.Active, WeaponCatalog.Active.ComputeHash(), SharedContent.Hash);
            var copies = Copies();
            foreach (var (name, changes, says) in Bad())
            {
                _problems.Clear();
                Assert.That(Ask(changes), Is.Null, name);
                var said = string.Join("\n", _problems);
                Assert.That(said, Does.Contain(says), name);
                Assert.That(said, Does.Not.Match(@"weapon\.[a-z]|permille|centi|millideg|\bRPM\b|TTK|ticks"), name);
                Assert.That(WeaponCatalog.Active, Is.SameAs(active), name);
                Assert.That((WeaponCatalog.Active.ComputeHash(), SharedContent.Hash, RunningWeapons.Version), Is.EqualTo((hash, joined, 7L)), name);
                Assert.That(Copies(), Is.EqualTo(copies), $"{name}: a copy is left");
            }
        }

        [Test]
        public void AnAcceptedChange_IsOnlyPrepared()
        {
            Use(Stored(Ask(Change(Rifle, WeaponTuning.Noise, 9000)), 7));
            var (active, hash) = (WeaponCatalog.Active, WeaponCatalog.Active.ComputeHash());
            var copies = Copies();

            var request = Ask(Change(Rifle, WeaponTuning.Damage, 2000));

            Assert.That(string.Join("\n", _problems), Is.Empty);
            Assert.That(request.baseVersionId, Is.EqualTo(7), "the API must notice a newer version");
            Assert.That(WeaponPublishing.WhatChanges(request).Select(d => d.ToString()), Is.EqualTo(new[] { "Carbine: Damage 19 health points -> 20 health points" }));
            Assert.That(WeaponCatalog.Active, Is.SameAs(active));
            Assert.That((WeaponCatalog.Active.ComputeHash(), RunningWeapons.Version), Is.EqualTo((hash, 7L)));
            Assert.That(Copies(), Is.EqualTo(copies));
        }

        [Test]
        public void WhatAPartWouldBreak_IsSaidWithTheNameOfTheWeapon()
        {
            var plain = WeaponWords.Plain($"attachment.scope_long on {Sniper}: switching away and back would fire faster than the rate.", _build);
            Assert.That(plain.Weapon, Is.SameAs(_build.FindWeapon(Sniper)));
            Assert.That(plain.ToString(), Does.StartWith(_build.FindWeapon(Sniper).DisplayName).And.Contain("shots per minute").And.Not.Contain("attachment."));
        }

        // ------------------------------------------------------------------ back to an older version

        /// <summary>The build's numbers, published before the last weapon of the list existed.</summary>
        private ContentSnapshotResponse BeforeTheLastWeapon()
        {
            var copy = PublishedCatalog.Copy(_build);
            var newest = copy.Weapons.Last();
            copy.Weapons = copy.Weapons.Take(copy.Weapons.Length - 1).ToArray();
            var old = PublishedWeaponsTests.Publish(copy, 3);
            PublishedCatalog.Drop(copy);
            Object.DestroyImmediate(newest);
            return old;
        }

        [Test]
        public void BackToAVersion_KeepsAWeaponThatIsNewer()
        {
            var newest = _build.Weapons.Last().Id;
            var older = _build.Weapons.First().Id;
            Use(PublishedWeaponsTests.Changed(_build, c =>
            {
                c.FindWeapon(older).NoiseRadiusCm += 100;
                c.FindWeapon(newest).NoiseRadiusCm += 200;
                c.Ammo[0].PenetrationPermille += 10;
                c.Rules.DeathScreenMs += 1000;
            }, 8));
            var copies = Copies();

            var request = WeaponPublishing.BackTo(BeforeTheLastWeapon(), _problems);

            Assert.That(string.Join("\n", _problems), Is.Empty);
            Assert.That(Copies(), Is.EqualTo(copies));
            Assert.That(request.baseVersionId, Is.EqualTo(8));
            Assert.That(request.weapons.Select(w => w.id), Is.EqualTo(_build.Weapons.Select(w => w.Id)));
            Use(Stored(request, 9));
            var now = WeaponCatalog.Active;
            Assert.That(now.FindWeapon(older).ComputeHash(), Is.EqualTo(_build.FindWeapon(older).ComputeHash()));
            Assert.That(now.FindWeapon(newest).NoiseRadiusCm, Is.EqualTo(_build.FindWeapon(newest).NoiseRadiusCm + 200));
            Assert.That(now.Ammo[0].PenetrationPermille, Is.EqualTo(_build.Ammo[0].PenetrationPermille));
            Assert.That(now.Rules.DeathScreenMs, Is.EqualTo(_build.Rules.DeathScreenMs));
        }

        [Test]
        public void AnOlderVersionThatCannotBeUsed_IsRefused_AndTheGameIsUntouched()
        {
            Use(PublishedWeaponsTests.Changed(_build, c => c.FindWeapon(Rifle).NoiseRadiusCm += 100, 8));
            var active = WeaponCatalog.Active;
            var copies = Copies();
            var cases = new (string Name, Action<ContentSnapshotResponse> Break, string Says)[]
            {
                ("no version", v => v.version = null, "complete"),
                ("no rules", v => v.rules = null, "complete"),
                ("another layout", v => v.schemaVersion++, "another build"),
                ("a number that is not there", v => v.weapons[0].noiseRadiusCm++, "another build"),
                ("a word nobody knows", v => v.rules.respawnRule = "?", "another build"),
                ("a weapon that is gone", v => (v.weapons[0].id, v.weapons[0].displayName) = ("weapon.gone", "Old gun"), "\"Old gun\""),
                ("ammo that is gone", v => (v.ammo[0].id, v.ammo[0].displayName) = ("ammo.gone", "Old rounds"), "\"Old rounds\""),
            };
            foreach (var (name, breakIt, says) in cases)
            {
                var old = PublishedWeaponsTests.Publish(_build, 3);
                breakIt(old);
                _problems.Clear();
                Assert.That(WeaponPublishing.BackTo(old, _problems), Is.Null, name);
                Assert.That(string.Join("\n", _problems), Does.Contain(says), name);
                Assert.That((WeaponCatalog.Active == active, RunningWeapons.Version), Is.EqualTo((true, 8L)), name);
                Assert.That(Copies(), Is.EqualTo(copies), name);
            }

            _problems.Clear();
            Assert.That(WeaponPublishing.BackTo(null, _problems), Is.Null);
            Assert.That(WeaponPublishing.BackTo(PublishedWeaponsTests.Publish(active, 8), _problems), Is.Null);
            Assert.That(_problems.Last(), Does.Contain("Nothing would change"));
        }

        // ------------------------------------------------------------------ the summary

        [Test]
        public void TheSummary_IsTheOneOfTheWeaponCreator_WithTheChanges()
        {
            foreach (var weapon in _build.Weapons)
            {
                var numbers = new WeaponNumbers(_build, weapon);
                var summary = WeaponTuning.Summary(_build.IndexOf(weapon.Id), Nothing);
                Assert.That((summary.Shots, summary.Ms), Is.EqualTo((numbers.ShotsToKill(summary.DistanceCm), numbers.TimeToKillMs(summary.DistanceCm))), weapon.Id);
            }

            var index = _build.IndexOf(Rifle);
            var hash = _build.ComputeHash();
            Assert.That(WeaponTuning.Summary(index, Nothing).Shots, Is.EqualTo(6));
            Assert.That(WeaponTuning.Summary(index, new[] { Change(Rifle, WeaponTuning.Damage, 1000) }).Shots, Is.EqualTo(10));
            var small = WeaponTuning.Summary(index, new[] { Change(Rifle, WeaponTuning.Magazine, 3) });
            Assert.That(small.Ms, Is.LessThan(0));
            Assert.That(small.ToString(), Does.Contain("more than one magazine"));
            Assert.That(_build.ComputeHash(), Is.EqualTo(hash));
            Assert.That(WeaponTuning.Summary(-1, Nothing).Shots, Is.Zero, "no such weapon");
        }
    }
}
