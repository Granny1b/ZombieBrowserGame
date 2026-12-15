using System.Collections.Generic;
using System.Linq;
using Game.Net;
using Game.Net.Combat;
using Game.Net.Server;
using Game.Zombies;
using Game.Zombies.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Game.Tests.Zombies
{
    /// <summary>Content, hit shapes and the damage rules of ADR 006 (Z2, Z3, Z4).</summary>
    public sealed class ZombieCombatTests
    {
        private ZombieTestWorld _world;

        [SetUp]
        public void SetUp() => _world = new ZombieTestWorld();

        [TearDown]
        public void TearDown() => _world.Dispose();

        [Test]
        public void CommittedContent_IsValid_AndFoundAtRuntime()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<ZombieCatalog>(ZombieContentGenerator.CatalogPath);
            Assert.That(catalog, Is.Not.Null);
            Assert.That(Resources.Load<ZombieCatalog>(ZombieCatalog.ResourcePath), Is.SameAs(catalog));
            Assert.That(catalog.Assets, Is.Not.Null);
            Assert.That(catalog.IndexOf("zombie.infected"), Is.EqualTo(0));
            foreach (var definition in catalog.Definitions)
            {
                Assert.That(definition.Validate(), Is.Empty);
            }
        }

        [Test]
        public void Validation_FindsAPartThatCannotBeHit_AndBadNumbers()
        {
            var settings = _world.Definition.Settings;
            Assert.That(_world.Definition.Validate(), Is.Empty);
            var hash = _world.Definition.ComputeHash();
            settings.Crawl = settings.Crawl.Where(c => c.Part != ZombiePart.FootL).ToArray();
            settings.HandHealthCentiHp = 0;
            settings.RunCmPerS = 900;
            var problems = string.Join("\n", _world.Definition.Validate());
            Assert.That(problems, Does.Contain("FootL has no hit capsule"));
            Assert.That(problems, Does.Contain("HandL health"));
            Assert.That(problems, Does.Contain("Run speed"));
            Assert.That(_world.Definition.ComputeHash(), Is.Not.EqualTo(hash));
        }

        private static IEnumerable<Vector3> Directions()
        {
            for (var pitch = -80; pitch <= 80; pitch += 20)
            for (var yaw = 0; yaw < 360; yaw += 15)
            {
                yield return Quaternion.Euler(pitch, yaw, 0f) * Vector3.forward;
            }
        }

        [Test]
        public void EveryPart_CanBeHit_InEveryStance_AndIsSkippedOnceMissing(
            [Values(ZombieStance.Stand, ZombieStance.Run, ZombieStance.Crawl)] ZombieStance stance)
        {
            var body = ZombieHitShapes.Body(0, stance);
            var pose = new HitboxPose { EntityId = CrowdIds.ToEntity(5), Feet = new Vector3(12f, 1f, -7f), Yaw = 73f, Body = body };
            for (var i = 0; i < ZombieAnatomy.Count; i++)
            {
                var part = (ZombiePart)i;
                pose.Missing = 0;
                Assert.That(HitBodies.Get(body).TryGetCentre(pose, i, out var centre), Is.True);
                var hits = 0;
                foreach (var direction in Directions())
                {
                    if (!HitboxLayout.Raycast(pose, centre - direction * 8f, direction, 20f, out HitboxHit hit)) Assert.Fail("a ray at the centre misses the body");
                    if (hit.Part != i) continue;
                    hits++;
                    Assert.That(hit.EntityId, Is.EqualTo(pose.EntityId));
                    Assert.That(hit.Region, Is.EqualTo(ZombieHitShapes.Region(part)));
                }

                Assert.That(hits, Is.GreaterThan(20), $"{part} is hidden inside other shapes ({stance})");
                if (part == ZombiePart.Torso) continue;
                pose.Missing = (ushort)ZombieAnatomy.Sever(LimbLoss.None, part);
                Assert.That(HitBodies.Get(body).TryGetCentre(pose, i, out _), Is.False);
                foreach (var direction in Directions())
                {
                    HitboxLayout.Raycast(pose, centre - direction * 8f, direction, 20f, out HitboxHit hit);
                    Assert.That(!hit.IsHit || !ZombieAnatomy.Missing((LimbLoss)pose.Missing, (ZombiePart)hit.Part), $"{part} gone, hit {(ZombiePart)hit.Part}");
                }
            }
        }

        [Test]
        public void Shapes_TurnWithTheBody_AndAMeleeSweepFindsThePart()
        {
            var body = ZombieHitShapes.Body(0, ZombieStance.Stand);
            // Facing +X its left hand is at +Z... and the left arm hangs on the -X side when it faces +Z.
            var pose = new HitboxPose { EntityId = CrowdIds.ToEntity(0), Feet = Vector3.zero, Yaw = 90f, Body = body };
            HitBodies.Get(body).TryGetCentre(pose, (int)ZombiePart.UpperArmL, out var left);
            HitBodies.Get(body).TryGetCentre(pose, (int)ZombiePart.UpperArmR, out var right);
            Assert.That(left.z, Is.GreaterThan(0.15f));
            Assert.That(right.z, Is.LessThan(-0.15f));

            var eye = new Vector3(1.6f, 1.6f, 0f);
            HitBodies.Get(body).TryGetCentre(pose, (int)ZombiePart.Head, out var head);
            Assert.That(HitboxLayout.Sweep(pose, eye, (head - eye).normalized, 1.8f, 0.1f, out HitboxHit hit, out var point), Is.True);
            Assert.That(hit.Region, Is.EqualTo(HitboxRegion.Head));
            Assert.That(Vector3.Distance(point, head), Is.LessThan(0.3f));
            Assert.That(HitboxLayout.Sweep(pose, eye, Vector3.right, 1.8f, 0.1f, out hit, out _), Is.False, "nothing behind the attacker");
        }

        [Test]
        public void APointBlankSwing_HitsTheZombieInTheCrosshair_WhateverOrderTheyAreIn([Values] bool sideFirst)
        {
            var body = ZombieHitShapes.Body(0, ZombieStance.Stand);
            var eye = new Vector3(0f, 1.6f, 0f);
            var ahead = new HitboxPose { EntityId = CrowdIds.ToEntity(1), Feet = new Vector3(0f, 0f, 0.6f), Yaw = 180f, Body = body };
            var beside = new HitboxPose { EntityId = CrowdIds.ToEntity(2), Feet = new Vector3(0.52f, 0f, 0.3f), Yaw = 240f, Body = body };
            foreach (var pose in new[] { ahead, beside })
            {
                Assert.That(HitboxLayout.Sweep(pose, eye, Vector3.forward, 1.8f, 0.3f, out HitboxHit hit, out _), Is.True);
                Assert.That(hit.Distance, Is.EqualTo(0f), "the swing starts inside both");
            }

            var history = new HitboxHistory(4);
            history.Record(new NetTick(1), sideFirst ? beside : ahead);
            history.Record(new NetTick(1), sideFirst ? ahead : beside);
            Assert.That(history.Sweep(eye, Vector3.forward, 1.8f, 0.3f, -1, out var first), Is.True);
            Assert.That(first.EntityId, Is.EqualTo(ahead.EntityId));
        }

        [Test]
        public void AllLosses_GiveALegalSpeed_Stance_AndAttack()
        {
            var settings = _world.Definition.Settings;
            for (var bits = 0; bits < 8192; bits++)
            {
                var loss = ZombieAnatomy.Normalize((LimbLoss)(bits << 1));
                foreach (var running in new[] { false, true })
                {
                    var speed = settings.SpeedCmPerS(loss, running);
                    var stance = ZombieSettings.Stance(loss, running);
                    var legs = ((int)loss & 0x3f00) == 0;
                    Assert.That(stance == ZombieStance.Crawl, Is.EqualTo(!legs));
                    if (ZombieAnatomy.Headless(loss) || !ZombieAnatomy.CanMove(loss)) Assert.That(speed, Is.EqualTo(0));
                    else Assert.That(speed, Is.InRange(1, legs ? settings.RunCmPerS : settings.CrawlCmPerS));
                }

                var attack = settings.Attack(loss);
                Assert.That(attack.DamageCentiHp, Is.GreaterThan(0));
                Assert.That(attack.ReachCm, Is.InRange(50, 130));
                if (ZombieSettings.Hands(loss) == 0) Assert.That(attack.DamageCentiHp, Is.LessThan(settings.StandingAttack.DamageCentiHp));
            }
        }

        [Test]
        public void Rule1_ATorsoHit_HurtsTheBody_AndRule5_TheBodyAtZeroDies()
        {
            var z = _world.Zombie(_world.Spawn(Vector3.zero));
            _world.Hit(0, ZombiePart.Torso, 60);
            _world.Step();
            Assert.That(z.Health[0], Is.EqualTo(4000));
            Assert.That(z.Alive, Is.True);
            _world.Hit(0, ZombiePart.Torso, 60);
            _world.Step();
            Assert.That(z.Alive, Is.False);
            Assert.That(z.Loss, Is.EqualTo(LimbLoss.None), "it dies with its limbs on");
            Assert.That(_world.In.Confirms.Single().Killed, Is.True);
        }

        [Test]
        public void Rule2And3_ALimb_TakesTheFullHit_TheBodyAShare_AndComesOffAtZeroWithEverythingBelow()
        {
            var z = _world.Zombie(_world.Spawn(Vector3.zero));
            _world.Hit(0, ZombiePart.UpperArmL, 19);
            _world.Step();
            Assert.That(z.Health[(int)ZombiePart.UpperArmL], Is.EqualTo(2100));
            Assert.That(z.Health[0], Is.EqualTo(10000 - 665));
            Assert.That(z.Loss, Is.EqualTo(LimbLoss.None));
            _world.Hit(0, ZombiePart.UpperArmL, 50, input: 2);
            _world.Step();
            Assert.That(z.Loss, Is.EqualTo(LimbLoss.UpperArmL | LimbLoss.ForearmL | LimbLoss.HandL));
            Assert.That(z.Health[(int)ZombiePart.UpperArmR], Is.EqualTo(4000), "surplus damage goes nowhere");
            Assert.That(z.Health[0], Is.EqualTo(10000 - 665 - 1750));
            Assert.That(z.Alive, Is.True);
            var sever = _world.Server.Events.Single();
            Assert.That(sever.Kind, Is.EqualTo(ZombieEventKind.Sever));
            Assert.That(sever.Part, Is.EqualTo(ZombiePart.UpperArmL));
        }

        [Test]
        public void Rule4_TheHeadAtZero_IsDeath()
        {
            var z = _world.Zombie(_world.Spawn(Vector3.zero));
            _world.Hit(0, ZombiePart.Head, 49);
            _world.Step();
            Assert.That(z.Alive, Is.True);
            Assert.That(z.Health[0], Is.EqualTo(10000), "a head hit is not a limb hit");
            _world.Hit(0, ZombiePart.Head, 1, input: 2);
            _world.Step();
            Assert.That(z.Alive, Is.False);
            Assert.That(ZombieAnatomy.Headless(z.Loss), Is.True);
            Assert.That(_world.Server.Events.Select(e => e.Kind), Is.EqualTo(new[] { ZombieEventKind.Sever, ZombieEventKind.Death }));
        }

        [Test]
        public void Rule6_ALostLegSegment_MakesItFallAndCrawl_AndWithoutHandsAndFeetItStays()
        {
            var z = _world.Zombie(_world.Spawn(Vector3.zero));
            _world.Players.Add(new ZombiePrey { EntityId = 1, Feet = new Vector3(0f, 0f, 15f) });
            _world.Step(30);
            Assert.That(z.To.Position.z, Is.GreaterThan(1f), "it runs at the player");
            _world.Hit(0, ZombiePart.FootL, 40);
            _world.Step(7);
            var fell = z.To.Position;
            Assert.That(ZombieAnatomy.Crawling(z.Loss), Is.True);
            _world.Step(24);
            Assert.That(z.To.Position, Is.EqualTo(fell), "nothing moves while it falls");
            _world.Step(60);
            var speed = (z.To.Position.z - fell.z) / 2f;
            Assert.That(speed, Is.InRange(0.25f, 0.5f), "then it crawls on");
            _world.Hit(0, ZombiePart.FootR, 40, input: 3);
            _world.Hit(0, ZombiePart.HandL, 20, input: 4);
            _world.Hit(0, ZombiePart.HandR, 20, input: 5);
            _world.Step(7);
            Assert.That(z.Alive, Is.True);
            var stays = z.To.Position;
            _world.Step(60);
            Assert.That(z.To.Position, Is.EqualTo(stays));
        }

        [Test]
        public void Rule7_AHitOnALimbThatIsGone_OnlyHurtsTheBody()
        {
            var z = _world.Zombie(_world.Spawn(Vector3.zero));
            _world.Hit(0, ZombiePart.ForearmR, 30, client: 1, input: 1);
            _world.Hit(0, ZombiePart.HandR, 20, client: 2, input: 2);
            _world.Step();
            Assert.That(z.Loss, Is.EqualTo(LimbLoss.ForearmR | LimbLoss.HandR));
            Assert.That(z.Health[0], Is.EqualTo(10000 - 1050 - 700));
            Assert.That(_world.Server.Events.Count(e => e.Kind == ZombieEventKind.Sever), Is.EqualTo(1));
        }

        [Test]
        public void TheOrderOfArrival_DoesNotMatter()
        {
            var results = new List<(LimbLoss, int, bool)>();
            foreach (var reversed in new[] { false, true })
            {
                var world = new ZombieTestWorld();
                var z = world.Zombie(world.Spawn(Vector3.zero));
                var shots = new[] { (ZombiePart.ShinL, 45, 1u), (ZombiePart.FootL, 30, 2u), (ZombiePart.Torso, 70, 3u), (ZombiePart.Head, 20, 4u) };
                foreach (var (part, hp, input) in reversed ? shots.Reverse() : shots) world.Hit(0, part, hp, input: input);
                world.Step();
                results.Add((z.Loss, z.Health[0], z.Alive));
                world.Dispose();
            }

            Assert.That(results[0], Is.EqualTo(results[1]));
        }

        [Test]
        public void PelletsOfOneShot_AreOneBurstAndOneConfirm()
        {
            _world.Spawn(Vector3.zero);
            _world.Step();
            for (var i = 0; i < 6; i++) _world.Hit(0, ZombiePart.Torso, 5, kind: ShotKind.Pellets);
            _world.Step();
            Assert.That(_world.In.Events.Count, Is.EqualTo(1));
            Assert.That(_world.In.Events[0].Own, Is.True);
            Assert.That(_world.In.Confirms.Single().DamageCentiHp, Is.EqualTo(3000));
        }

        [Test]
        public void TheRouter_KeepsZombiesAwayFromThePlayerService_AndPlayersAwayFromZombies()
        {
            _world.Spawn(Vector3.zero);
            var router = new ShotResultRouter(_world.PlayerHits, _world.Server);
            router.OnHit(new ShotHit { VictimId = CrowdIds.ToEntity(0), Part = 0, Region = HitboxRegion.Torso }, ZombieTestWorld.Gun(10));
            Assert.That(_world.PlayerHits.Hits, Is.Empty);
            router.OnHit(new ShotHit { VictimId = 65535, Region = HitboxRegion.Torso }, ZombieTestWorld.Gun(10));
            Assert.That(_world.PlayerHits.Hits.Count, Is.EqualTo(1));
            _world.Step();
            Assert.That(_world.Server.Stats.Hits, Is.EqualTo(1));
        }

        private sealed class Deaths : IDamageOutput
        {
            public readonly List<DeathEvent> All = new List<DeathEvent>();
            public int Damaged;
            public void OnDamaged(in DamageEvent damage) => Damaged++;
            public void OnDeath(in DeathEvent death) => All.Add(death);
        }

        [Test]
        public void ThePlayerDamageService_AcceptsAZombiesAttacks_UpToThePlayersDeath()
        {
            var damage = new DamageService();
            damage.Configure(CombatRulesSettings.Default);
            damage.Register(9, 4);
            _world.Spawn(new Vector3(0f, 0f, 1f), 180f);
            _world.Players.Add(new ZombiePrey { EntityId = 9, Feet = Vector3.zero });
            var deaths = new Deaths();
            for (var t = 0; t < 900 && deaths.All.Count == 0; t++)
            {
                _world.Tick++;
                _world.Server.Step(_world.Tick, _world.Players, _world.Validation, damage);
                damage.Flush(_world.Tick, deaths);
            }

            Assert.That(deaths.All.Count, Is.EqualTo(1));
            Assert.That(deaths.Damaged, Is.EqualTo(7), "100 HP at 15 per attack");
            Assert.That(deaths.All[0].KillerClientId, Is.EqualTo(KillFeed.ZombieClientId));
            Assert.That(deaths.All[0].VictimClientId, Is.EqualTo(4));
        }

        [Test]
        public void AZombieKill_IsNotCreditedToAPlayer_OnTheKillFeed()
        {
            var line = KillFeed.FromWire(KillFeed.ToWire(new DeathEvent { KillerClientId = KillFeed.ZombieClientId, VictimClientId = 4, WeaponIndex = -1 }));
            Assert.That(line.KillerClientId, Is.EqualTo(KillFeed.ZombieClientId));
            Assert.That(line.VictimClientId, Is.EqualTo(4));
        }
    }
}
