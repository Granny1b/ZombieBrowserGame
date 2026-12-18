using System;
using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using Game.Net.Server;
using Game.SafeZone;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Tests.SafeZone
{
    /// <summary>Nobody is hurt in a safe zone or from inside one (ADR 020 Z1, V5), through the real damage service.</summary>
    public sealed class SafeZoneRuleTests
    {
        private const int Anna = 3, Bo = 7, Zombie = 70000;
        private const int AnnaClient = 1, BoClient = 2;
        private static readonly Vector3 In = new Vector3(3f, 0f, 0f);
        private static readonly Vector3 Out = new Vector3(20f, 0f, 0f);

        private static readonly WeaponSettings Weapon = new WeaponSettings
        {
            DamageCentiHp = 100, HeadPermille = 1000, TorsoPermille = 1000, LegsPermille = 1000, AmmoDamagePermille = 1000, PelletCount = 1,
        };

        private sealed class NoOutput : IDamageOutput
        {
            public void OnDamaged(in DamageEvent damage)
            {
            }

            public void OnDeath(in DeathEvent death)
            {
            }

            public void OnHealed(int entityId, int healthCentiHp)
            {
            }
        }

        private readonly Dictionary<int, Vector3> _places = new Dictionary<int, Vector3>();
        private MapInfo _map;
        private DamageService _damage;
        private IDamageRule _rule;
        private double _now;
        private uint _tick;

        [SetUp]
        public void SetUp()
        {
            _map = new GameObject("Map").AddComponent<MapInfo>();
            _map.Zones = new[]
            {
                new MapZone { Id = "safe", Radius = 10f, IsSafe = true }, new MapZone { Id = "danger", Centre = Out, Radius = 5f, Tier = 5 },
            };
            MapInfo.Active = _map;
            (_damage, _now, _tick) = (new DamageService(), 100d, 0u);
            _damage.Configure(CombatRulesSettings.Default);
            _places.Clear();
            foreach (var (entity, client) in new[] { (Anna, AnnaClient), (Bo, BoClient) })
            {
                _damage.Register(entity, client);
                _places[entity] = Out;
            }
        }

        [TearDown]
        public void TearDown()
        {
            DamageRules.Remove(_rule);
            _rule = null;
            PlayerServices.Directory.Clear();
            MapInfo.Active = null;
            Object.DestroyImmediate(_map.gameObject);
        }

        private void Use(float hurtSeconds = 0f)
        {
            _rule = SafeZoneRuleFactory.Create((int id, out Vector3 feet) => _places.TryGetValue(id, out feet), () => _now, hurtSeconds);
            Assert.That(_rule, Is.Not.Null, "the editor has the server's parts");
            DamageRules.Add(_rule);
        }

        private bool Hurts(int attacker, int victim, Vector3 from, Vector3 at, int client = AnnaClient, ShotKind kind = ShotKind.Melee)
        {
            var before = _damage.HealthCentiHp(victim);
            _damage.OnHit(new ShotHit
            {
                AttackerId = attacker, AttackerClientId = client, VictimId = victim, Region = HitboxRegion.Torso, Kind = kind,
                Origin = from + Vector3.up * 1.6f, VictimFeet = at,
            }, Weapon);
            _damage.Flush(++_tick, new NoOutput());
            return _damage.HealthCentiHp(victim) < before;
        }

        [Test]
        public void AShot_In_Out_AndInside_DoesNothing_AndOutsideItHurts()
        {
            Use();
            Assert.That(Hurts(Anna, Bo, Out, Out + Vector3.right));
            _places[Bo] = In;
            Assert.That(Hurts(Anna, Bo, Out, In), Is.False, "in");
            Assert.That(Hurts(Anna, Bo, -In, In), Is.False, "inside");
            _places[Bo] = Out;
            Assert.That(Hurts(Anna, Bo, In, Out), Is.False, "out");
        }

        /// <summary>A shot is judged in the past, and an arrow flies a while: the one who was hit has moved since.</summary>
        [Test]
        public void WhoHasGotIn_OrWasInWhenItWasHit_IsSafe()
        {
            Use();
            _places[Bo] = In;
            Assert.That(Hurts(Anna, Bo, Out, Out + Vector3.right), Is.False, "hit outside, and inside by now");
            _places[Bo] = Out;
            Assert.That(Hurts(Anna, Bo, Out, In), Is.False, "hit inside, and outside by now");
            _places.Remove(Bo);
            Assert.That(Hurts(Anna, Bo, Out, Out + Vector3.right), "no object any more: where it was hit counts");
        }

        [Test]
        public void ZombiesHurtNobodyInside_AndDoNotGoForAnybodyThere()
        {
            Use();
            _places[Bo] = In;
            Assert.That(Hurts(Zombie, Bo, In + Vector3.right, In, KillFeed.ZombieClientId), Is.False);
            Assert.That(DamageRules.IsPrey(Bo, In), Is.False);
            Assert.That(DamageRules.IsPrey(Bo, Out));
            _places[Bo] = Out;
            Assert.That(Hurts(Zombie, Bo, Out, Out, KillFeed.ZombieClientId));
        }

        [Test]
        public void WaterAndFalling_HurtEverywhere()
        {
            Use(10f);
            _places[Bo] = In;
            Assert.That(Hurts(Bo, Bo, In, In, KillFeed.WaterClientId));
        }

        [Test]
        public void WithoutAMap_OrASafeZone_EverythingIsAsBefore()
        {
            Use();
            _places[Bo] = In;
            _map.Zones = Array.Empty<MapZone>();
            Assert.That(Hurts(Anna, Bo, In, In));
            MapInfo.Active = null;
            Assert.That(Hurts(Anna, Bo, In, In));
            Assert.That(DamageRules.IsPrey(Bo, In));
        }

        // ------------------------------------------------------------------ the setting that is off by default

        private static Guid Who(int n) => new Guid(n, 0, 0, new byte[8]);

        private static void Play(int client, int entity, Guid character, Guid party = default)
        {
            var all = PlayerServices.Directory;
            all.Join(client, new PlayerIdentity(character, character, "P" + client, new PlayerStanding { Party = party }));
            all.SetBody(entity, client);
        }

        [Test]
        public void ByDefault_EverybodyIsSafe_WhateverItDidBefore()
        {
            Play(AnnaClient, Anna, Who(1));
            Play(BoClient, Bo, Who(2));
            Use();
            Assert.That(Hurts(Anna, Bo, Out, Out));
            _places[Anna] = In;
            Assert.That(Hurts(Bo, Anna, Out, In, BoClient), Is.False);
        }

        [Test]
        public void WithTheSetting_WhoHurtSomebody_IsNotSafeForAWhile()
        {
            Play(AnnaClient, Anna, Who(1));
            Play(BoClient, Bo, Who(2));
            Use(10f);
            Assert.That(Hurts(Anna, Bo, Out, Out));
            _places[Anna] = In;
            _now += 9d;
            Assert.That(Hurts(Bo, Anna, Out, In, BoClient), "nine seconds after");
            Assert.That(Hurts(Bo, Anna, In + Vector3.right, In, BoClient), Is.False, "nobody shoots from inside, ever");
            _now += 2d;
            Assert.That(Hurts(Bo, Anna, Out, In, BoClient), Is.False, "eleven seconds after");
            _places[Bo] = In;
            Assert.That(Hurts(Anna, Bo, Out, In), "Bo has hurt Anna since");
        }

        [Test]
        public void TheSetting_GoesByCharacter_NotByBody()
        {
            Play(AnnaClient, Anna, Who(1));
            Play(BoClient, Bo, Who(2));
            Use(10f);
            Assert.That(Hurts(Anna, Bo, Out, Out));
            PlayerServices.Directory.BodyGone(Anna);
            const int next = 12;
            _damage.Register(next, AnnaClient);
            PlayerServices.Directory.SetBody(next, AnnaClient);
            _places[next] = In;
            Assert.That(Hurts(Bo, next, Out, In, BoClient), "another life does not wash anybody clean");

            // Somebody else with the old body's number has done nothing.
            Play(9, Anna, Who(3));
            _places[Anna] = In;
            Assert.That(Hurts(Bo, Anna, Out, In, BoClient), Is.False);
        }

        [Test]
        public void FightingZombies_OrFriends_DoesNotCount()
        {
            Play(AnnaClient, Anna, Who(1), Who(50));
            Play(BoClient, Bo, Who(2), Who(50));
            Use(10f);
            _damage.Register(Zombie, KillFeed.ZombieClientId);
            Hurts(Anna, Zombie, Out, Out);
            Hurts(Anna, Bo, Out, Out);
            _places[Anna] = In;
            Assert.That(Hurts(Zombie, Anna, Out, In, KillFeed.ZombieClientId), Is.False);
            Assert.That(Hurts(Bo, Anna, Out, In, BoClient), Is.False);
        }

        /// <summary>
        /// Bleeding (ADR 023 S5) carries the id of whoever started it, from the victim's own feet: it is no new attack by them,
        /// and it hurts nobody inside (D12).
        /// </summary>
        [Test]
        public void Bleeding_IsNoNewAttack_AndHurtsNobodyInside()
        {
            Play(AnnaClient, Anna, Who(1));
            Play(BoClient, Bo, Who(2));
            Use(10f);
            Assert.That(Hurts(Anna, Bo, Out, Out));
            _now += 9d;
            Assert.That(Hurts(Anna, Bo, Out, Out, AnnaClient, ShotKind.Survival), "Bo bleeds outside");
            _places[Anna] = In;
            _now += 2d;
            Assert.That(Hurts(Bo, Anna, Out, In, BoClient), Is.False, "the bleeding was no new attack by Anna");
            _places[Bo] = In;
            Assert.That(Hurts(Anna, Bo, In, In, AnnaClient, ShotKind.Survival), Is.False, "nobody bleeds inside");
        }

        [TestCase("", 0f, 0)]
        [TestCase("-safeZoneHurt 10", 10f, 0)]
        [TestCase("-SAFEZONEHURT 2.5 -x", 2.5f, 0)]
        [TestCase("-safeZoneHurt 10 -safeZoneHurt 0", 0f, 0)]
        [TestCase("-safeZoneHurt", 0f, 1)]
        [TestCase("-safeZoneHurt -3", 0f, 1)]
        [TestCase("-safeZoneHurt NaN", 0f, 1)]
        [TestCase("-safeZoneHurt 601", 0f, 1)]
        public void TheOption_IsRead(string line, float seconds, int warnings)
        {
            var told = new List<string>();
            Assert.That(SafeZoneLaunchOptions.Parse(line.Split(' '), told).HurtSeconds, Is.EqualTo(seconds));
            Assert.That(told, Has.Count.EqualTo(warnings));
        }
    }
}
