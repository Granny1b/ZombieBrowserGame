using System;
using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using Game.Net.Server;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>A feature's say in who can be hurt, and healing.</summary>
    public sealed class DamageRulesTests
    {
        private const int Attacker = 3;
        private const int Victim = 7;

        private sealed class Rule : IDamageRule
        {
            public Func<ShotHit, bool> Hit = _ => true;
            public Func<int, Vector3, bool> Prey = (_, _) => true;
            public Action<ShotHit> OnLanded = _ => { };
            public readonly List<int> Landed = new List<int>();

            public bool Allows(in ShotHit hit) => Hit(hit);

            void IDamageRule.Landed(in ShotHit hit)
            {
                Landed.Add(hit.VictimId);
                OnLanded(hit);
            }

            public bool IsPrey(int entityId, Vector3 feet) => Prey(entityId, feet);
        }

        private sealed class Vest : IArmorSource
        {
            public int Stopped;

            public int ArmorPermille(int entityId, HitboxRegion region) => 500;

            public void OnStopped(int entityId, HitboxRegion region, int centiHp) => Stopped += centiHp;
        }

        private sealed class Output : IDamageOutput
        {
            public readonly List<string> Lines = new List<string>();

            public void OnDamaged(in DamageEvent damage) => Lines.Add($"damaged {damage.VictimId} {damage.FinalCentiHp}");

            public void OnDeath(in DeathEvent death) => Lines.Add($"died {death.VictimId}");

            public void OnHealed(int entityId, int healthCentiHp) => Lines.Add($"healed {entityId} {healthCentiHp}");
        }

        private static readonly WeaponSettings Weapon = new WeaponSettings
        {
            DamageCentiHp = 2000, HeadPermille = 1000, TorsoPermille = 1000, LegsPermille = 1000, AmmoDamagePermille = 1000, PelletCount = 1,
        };

        private static readonly ShotHit Hit = new ShotHit
        {
            AttackerId = Attacker, VictimId = Victim, Region = HitboxRegion.Torso, Kind = ShotKind.Melee,
        };

        private readonly List<Rule> _added = new List<Rule>();
        private DamageService _damage;
        private Output _output;
        private int _full;

        [SetUp]
        public void SetUp()
        {
            (_damage, _output) = (new DamageService(), new Output());
            _damage.Configure(CombatRulesSettings.Default);
            _damage.Register(Attacker, 1);
            _damage.Register(Victim, 2);
            _full = _damage.HealthCentiHp(Victim);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var rule in _added)
            {
                DamageRules.Remove(rule);
            }

            _added.Clear();
        }

        private Rule Add(Rule rule)
        {
            _added.Add(rule);
            DamageRules.Add(rule);
            return rule;
        }

        [Test]
        public void WithoutRules_AHitIsAHit()
        {
            _damage.OnHit(Hit, Weapon);
            Assert.That(_damage.Pending, Is.EqualTo(1));
            _damage.Flush(1, _output);
            Assert.That(_damage.HealthCentiHp(Victim), Is.EqualTo(_full - 2000));
            Assert.That(_output.Lines, Is.EqualTo(new[] { "damaged 7 2000" }));
            Assert.That(_damage.Stats.Refused, Is.Zero);
            Assert.That(DamageRules.IsPrey(Victim, Vector3.zero));
        }

        [Test]
        public void ARefusedHit_NeverHappened()
        {
            var vest = new Vest();
            _damage.Armor = vest;
            Add(new Rule());
            Add(new Rule { Hit = hit => hit.AttackerId != Attacker || hit.VictimId != Victim });
            _damage.OnHit(Hit, Weapon);
            Assert.That(_damage.Pending, Is.Zero);
            _damage.Flush(1, _output);
            Assert.That(vest.Stopped, Is.Zero);
            Assert.That(_damage.HealthCentiHp(Victim), Is.EqualTo(_full));
            Assert.That(_output.Lines, Is.Empty);
            Assert.That((_damage.Stats.Hits, _damage.Stats.Refused, _damage.Stats.Events), Is.EqualTo((1, 1, 0)));

            var back = Hit;
            (back.AttackerId, back.VictimId) = (Victim, Attacker);
            _damage.OnHit(back, Weapon);
            Assert.That(_damage.Pending, Is.EqualTo(1), "the other way round nobody forbids");
        }

        /// <summary>A rule may remember a hit only once all of them said yes: whatever order they were added in.</summary>
        [Test]
        public void EveryRule_IsToldOfEveryHitThatLanded_AndOfNoOther_InEveryOrder()
        {
            foreach (var noAt in new[] { 0, 1, 2 })
            {
                var rules = new[] { new Rule(), new Rule(), new Rule() };
                rules[noAt].Hit = hit => hit.VictimId != Victim;
                foreach (var rule in rules)
                {
                    Add(rule);
                }

                var other = Hit;
                other.VictimId = Attacker;
                Assert.That(DamageRules.Allows(Hit), Is.False);
                Assert.That(DamageRules.Allows(other));
                foreach (var rule in rules)
                {
                    Assert.That(rule.Landed, Is.EqualTo(new[] { Attacker }), $"the one that says no is number {noAt}");
                }

                TearDown();
            }
        }

        [Test]
        public void ARuleThatThrowsWhenTold_StopsNeitherTheHitNorTheOthers()
        {
            var first = Add(new Rule { OnLanded = _ => throw new InvalidOperationException("broken") });
            var second = Add(new Rule());
            UnityEngine.TestTools.LogAssert.Expect(LogType.Exception, "InvalidOperationException: broken");
            Assert.That(DamageRules.Allows(Hit));
            Assert.That(DamageRules.Allows(Hit));
            UnityEngine.TestTools.LogAssert.NoUnexpectedReceived();
            Assert.That((first.Landed.Count, second.Landed.Count), Is.EqualTo((2, 2)));
        }

        [Test]
        public void ARuleThatIsTakenAway_HasNoSayAnyMore()
        {
            var rule = Add(new Rule { Hit = _ => false, Prey = (_, _) => false });
            DamageRules.Add(rule); // added twice is still one
            Assert.That(DamageRules.Allows(Hit) || DamageRules.IsPrey(Victim, Vector3.zero), Is.False);
            DamageRules.Remove(rule);
            Assert.That(DamageRules.Allows(Hit) && DamageRules.IsPrey(Victim, Vector3.zero));
            DamageRules.Add(null);
            Assert.That(DamageRules.Allows(Hit));
        }

        [Test]
        public void Prey_IsDecidedByWhoAndWhere()
        {
            Add(new Rule { Prey = (id, feet) => id != Victim || feet.x > 10f });
            Assert.That(DamageRules.IsPrey(Victim, Vector3.zero), Is.False);
            Assert.That(DamageRules.IsPrey(Victim, new Vector3(11f, 0f, 0f)));
            Assert.That(DamageRules.IsPrey(Attacker, Vector3.zero));
        }

        [Test]
        public void Healing_FillsUpToFull_AndIsToldBeforeTheDamageOfTheSameTick()
        {
            Assert.That(_damage.Heal(Victim, 100), Is.False, "full already");
            _damage.OnHit(Hit, Weapon);
            _damage.Flush(1, _output);
            _output.Lines.Clear();

            Assert.That(_damage.Heal(Victim, 500));
            Assert.That(_damage.HealthCentiHp(Victim), Is.EqualTo(_full - 1500), "at once");
            _damage.OnHit(Hit, Weapon);
            _damage.Flush(2, _output);
            Assert.That(_output.Lines, Is.EqualTo(new[] { $"healed 7 {_full - 1500}", "damaged 7 2000" }));
            _output.Lines.Clear();

            Assert.That(_damage.Heal(Victim, int.MaxValue));
            Assert.That(_damage.HealthCentiHp(Victim), Is.EqualTo(_full));
            _damage.Flush(3, _output);
            _damage.Flush(4, _output);
            Assert.That(_output.Lines, Is.EqualTo(new[] { $"healed 7 {_full}" }), "told once");
        }

        [Test]
        public void TheDeadAndTheUnknown_AreNotHealed()
        {
            Assert.That(_damage.Heal(99, 100), Is.False);
            for (var i = 0; i <= _full / 2000; i++)
            {
                _damage.OnHit(Hit, Weapon);
                _damage.Flush((uint)i + 1, _output);
            }

            Assert.That(_output.Lines, Has.Member("died 7"));
            Assert.That(_damage.Heal(Victim, 100), Is.False);
            Assert.That(_damage.HealthCentiHp(Victim), Is.Zero);
            Assert.That(_damage.Heal(Attacker, 0) || _damage.Heal(Attacker, -5), Is.False);
        }

        [Test]
        public void ARuleThatThrows_SaysNo_AndIsToldOnce()
        {
            var rule = new Rule { Hit = _ => throw new InvalidOperationException("broken"), Prey = (_, _) => throw new InvalidOperationException("broken") };
            DamageRules.Add(rule);
            try
            {
                UnityEngine.TestTools.LogAssert.Expect(LogType.Exception, "InvalidOperationException: broken");
                Assert.That(DamageRules.Allows(new ShotHit()), Is.False);
                Assert.That(DamageRules.IsPrey(Victim, Vector3.zero), Is.False);
                Assert.That(DamageRules.Allows(new ShotHit()), Is.False);
                UnityEngine.TestTools.LogAssert.NoUnexpectedReceived();
            }
            finally
            {
                DamageRules.Remove(rule);
            }
        }
    }
}
