using System.Collections.Generic;
using System.Linq;
using Game.Core;
using Game.Net;
using Game.Net.Combat;
using Game.UI;
using Game.Zombies;
using Game.Zombies.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Game.Tests.Zombies
{
    /// <summary>Helmet and vest (ADR 015): what they stop, who sees them go, and what the shooter is told.</summary>
    public sealed class ZombieArmorTests
    {
        private ZombieTestWorld _world;
        private ZombieSettings _settings;

        [SetUp]
        public void SetUp() => Begin(64);

        [TearDown]
        public void TearDown() => _world.Dispose();

        private void Begin(int capacity)
        {
            _world = new ZombieTestWorld(capacity);
            _settings = _world.Definition.Settings;
            _settings.HelmetHits = 1;
            _settings.WanderRadiusCm = 0;
        }

        private int Spawn() => _world.Spawn(new Vector3(0f, 0f, 8f));

        private IEnumerable<ZombieEventKind> Kinds => _world.In.Events.Select(e => e.Kind);

        [Test]
        public void TheFirstShotInTheHead_TakesTheHelmet_TheSecondKills()
        {
            var index = Spawn();
            _world.Step(3);
            _world.Hit(index, ZombiePart.Head, 655);
            _world.Step();
            var z = _world.Zombie(index);
            Assert.That(z.Alive, Is.True);
            Assert.That(z.Health[(int)ZombiePart.Head], Is.EqualTo(5000), "the head took nothing");
            Assert.That(z.Health[0], Is.EqualTo(10000));
            Assert.That(Kinds, Is.EqualTo(new[] { ZombieEventKind.HelmetLost }));
            Assert.That(_world.In.Events[0].Own, Is.True);
            var confirm = _world.In.Confirms.Single();
            Assert.That((confirm.Blocked, confirm.Killed, confirm.DamageCentiHp), Is.EqualTo((true, false, 0)));
            Assert.That(z.Heard, Is.True, "it knows where that came from");

            _world.Hit(index, ZombiePart.Head, 655, input: 2);
            _world.Step();
            Assert.That(z.Alive, Is.False);
            Assert.That(_world.In.Confirms.Single().Blocked, Is.False);
            Assert.That(_world.In.Confirms.Single().Killed, Is.True);
            Assert.That(_world.Server.Stats.HelmetsLost, Is.EqualTo(1));
        }

        [Test]
        public void OneBlast_NeverTakesTheHelmetAndKills_HoweverManyPelletsMeetTheHead([Values(1, 2, 9)] int pellets)
        {
            var index = Spawn();
            _world.Step();
            for (var i = 0; i < pellets; i++) _world.Hit(index, ZombiePart.Head, 655, kind: ShotKind.Pellets);
            _world.Step();
            Assert.That(_world.Zombie(index).Alive, Is.True);
            Assert.That(_world.Zombie(index).HelmetLost, Is.True);
            Assert.That(Kinds, Is.EqualTo(new[] { ZombieEventKind.HelmetLost }));
            _world.Hit(index, ZombiePart.Head, 655, input: 2, kind: ShotKind.Pellets);
            _world.Step();
            Assert.That(_world.Zombie(index).Alive, Is.False);
        }

        [Test]
        public void TheOtherPellets_StillHurtTheBodyAndTheLimbs()
        {
            _settings.OneShotSeversLimbs = true;
            var index = Spawn();
            _world.Step();
            foreach (var part in new[] { ZombiePart.Torso, ZombiePart.Head, ZombiePart.UpperArmL, ZombiePart.Head, ZombiePart.Torso })
            {
                _world.Hit(index, part, 12, kind: ShotKind.Pellets);
            }

            _world.Step();
            var z = _world.Zombie(index);
            Assert.That(z.Alive, Is.True);
            Assert.That(z.Health[0], Is.EqualTo(10000 - 2 * 1200 - 420));
            Assert.That(z.Loss, Is.EqualTo(LimbLoss.UpperArmL | LimbLoss.ForearmL | LimbLoss.HandL));
            Assert.That(Kinds, Is.EquivalentTo(new[] { ZombieEventKind.HelmetLost, ZombieEventKind.Sever, ZombieEventKind.Hit }));
            var confirm = _world.In.Confirms.Single();
            Assert.That((confirm.Blocked, confirm.DamageCentiHp), Is.EqualTo((true, 3 * 1200)));
        }

        /// <summary>Documented, not a hole: the helmet guards the head; a body that is nearly gone can still fall to the same blast.</summary>
        [Test]
        public void ANearlyDeadBody_DiesFromTheBodyPelletsOfSuchABlast_ButAFreshOneCannot()
        {
            var index = Spawn();
            for (var i = 0; i < 9; i++) _world.Hit(index, i == 0 ? ZombiePart.Head : ZombiePart.Torso, 12, kind: ShotKind.Pellets);
            _world.Step();
            Assert.That(_world.Zombie(index).Alive, Is.True, "8 x 12 HP of 100");
            var hurt = Spawn();
            _world.Zombie(hurt).Health[0] = 1000;
            _world.Hit(hurt, ZombiePart.Head, 12, input: 2, kind: ShotKind.Pellets);
            _world.Hit(hurt, ZombiePart.Torso, 12, input: 2, kind: ShotKind.Pellets);
            _world.Step();
            Assert.That(_world.Zombie(hurt).Alive, Is.False);
            Assert.That(ZombieAnatomy.Headless(_world.Zombie(hurt).Loss), Is.False, "by the body, not by the head");
        }

        [Test]
        public void TwoShooters_InOneTick_TheSecondKills_AndEachIsToldTheirOwn([Values] bool reversed)
        {
            var index = Spawn();
            _world.Step();
            foreach (var shooter in reversed ? new[] { 5, 4 } : new[] { 4, 5 })
            {
                _world.Hit(index, ZombiePart.Head, 655, client: shooter == 4 ? 2 : ZombieTestWorld.Client, shooter: shooter);
            }

            _world.Step();
            Assert.That(_world.Zombie(index).Alive, Is.False);
            Assert.That(Kinds, Is.EqualTo(new[] { ZombieEventKind.HelmetLost, ZombieEventKind.Sever, ZombieEventKind.Death }));
            var mine = _world.In.Confirms.Single();
            Assert.That((mine.Blocked, mine.Killed), Is.EqualTo((false, true)), "the higher attacker id comes second");
        }

        [Test]
        public void AHelmetOfMoreShots_ShowsSparks_UntilItFalls()
        {
            _settings.HelmetHits = 3;
            var index = Spawn();
            _world.Step();
            for (var shot = 1u; shot <= 3u; shot++)
            {
                _world.Hit(index, ZombiePart.Head, 655, input: shot);
                _world.Step();
                var e = _world.In.Events.Single();
                Assert.That(e.Kind, Is.EqualTo(shot < 3 ? ZombieEventKind.Hit : ZombieEventKind.HelmetLost));
                Assert.That((int)e.Data, Is.EqualTo(shot < 3 ? 1 : 0));
                Assert.That(_world.Zombie(index).HelmetLost, Is.EqualTo(shot == 3));
            }

            _world.Hit(index, ZombiePart.Head, 655, input: 4);
            _world.Step();
            Assert.That(_world.Zombie(index).Alive, Is.False);
        }

        [Test]
        public void TheVest_WeakensHitsOnTheTorsoOnly_AndPenetrationCounts()
        {
            _settings.BodyArmorPermille = 500;
            var gun = ZombieTestWorld.Gun(20);
            gun.ArmorPenetrationPermille = 0;
            var index = Spawn();
            _world.Hit(index, ZombiePart.Torso, gun, 0);
            _world.Step();
            var z = _world.Zombie(index);
            Assert.That(z.Health[0], Is.EqualTo(9000));
            gun.ArmorPenetrationPermille = 600;
            _world.Hit(index, ZombiePart.Torso, gun, 0, input: 2);
            _world.Step();
            Assert.That(z.Health[0], Is.EqualTo(9000 - 1600), "40 % of the vest is left");
            gun.ArmorPenetrationPermille = 0;
            _world.Hit(index, ZombiePart.ThighL, gun, 0, input: 3);
            _world.Step();
            Assert.That(z.Health[(int)ZombiePart.ThighL], Is.EqualTo(4000), "an arm or a leg wears no vest");
            Assert.That(z.Health[0], Is.EqualTo(9000 - 1600 - 700));
        }

        [Test]
        public void ALateJoiner_SeesTheRightHelmet_WithoutAnyEffect()
        {
            int bare = Spawn(), worn = _world.Spawn(new Vector3(3f, 0f, 8f));
            _world.ClientListens = false;
            _world.Step(5);
            _world.Hit(bare, ZombiePart.Head, 100);
            _world.Step(5);
            _world.ClientListens = true;
            var events = 0;
            for (var i = 0; i < 3; i++)
            {
                _world.Step();
                events += _world.In.Events.Count;
            }

            _world.Crowd.Advance(new ViewTime(_world.Tick, 0f));
            _world.Crowd.TryGet(bare, out var lost);
            _world.Crowd.TryGet(worn, out var has);
            Assert.That(lost.HelmetLost, Is.True);
            Assert.That(has.HelmetLost, Is.False);
            Assert.That(events, Is.EqualTo(0));
        }

        [Test]
        public void TheHelmet_GoesWhenTheViewReachesThatTick_AndAJumpOfTheViewSkipsTheEffect()
        {
            var index = Spawn();
            _world.Step(5);
            _world.Hit(index, ZombiePart.Head, 100);
            _world.Step();
            var lost = _world.Tick;
            _world.Crowd.Advance(new ViewTime(lost - 1, 0.4f));
            _world.Crowd.TryGet(index, out var ghost);
            Assert.That(ghost.HelmetLost, Is.False);
            _world.Step(60);
            _world.Crowd.Advance(new ViewTime(lost + ZombieCrowd.MaxCatchUpTicks + 5, 0f));
            Assert.That(ghost.HelmetLost, Is.True);
        }

        [Test]
        public void AReusedPlace_StartsWithANewHelmet_AlsoOnTheClient()
        {
            _world.Dispose();
            Begin(1);
            _settings.CorpseMs = 2000;
            var index = Spawn();
            _world.Step(3);
            _world.Hit(index, ZombiePart.Head, 100);
            _world.Step();
            _world.Hit(index, ZombiePart.Head, 100, input: 2);
            _world.Step(130);
            Assert.That(Spawn(), Is.EqualTo(index));
            _world.Step(3);
            _world.Crowd.Advance(new ViewTime(_world.Tick, 0f));
            _world.Crowd.TryGet(index, out var ghost);
            Assert.That(ghost.Dead, Is.False);
            Assert.That(ghost.HelmetLost, Is.False);
            _world.Hit(index, ZombiePart.Head, 100, input: 3);
            _world.Step();
            Assert.That(_world.Zombie(index).Alive, Is.True);
        }

        [Test]
        public void WithoutAHelmet_NothingIsSaidAboutOne()
        {
            _settings.HelmetHits = 0;
            var index = Spawn();
            _world.Step(3);
            Assert.That(_world.Zombie(index).HelmetLost, Is.False);
            _world.Hit(index, ZombiePart.Head, 100);
            _world.Step();
            Assert.That(_world.Zombie(index).Alive, Is.False);
            Assert.That(Kinds, Is.EqualTo(new[] { ZombieEventKind.Sever, ZombieEventKind.Death }));
        }

        private static byte[] Wire(bool armor)
        {
            var m = new ZombieMessage { Tick = 1 };
            m.Enters.Add(new ZombieEnter { Outfit = 0x0FFFFFFF, HelmetLost = armor, To = new ZombieKey { Tick = 1 } });
            m.Events.Add(new ZombieEvent { Kind = armor ? ZombieEventKind.HelmetLost : ZombieEventKind.Hit, Part = ZombiePart.FootR, Own = true });
            m.Confirms.Add(new ZombieConfirm { Region = HitboxRegion.Head, Blocked = armor, Killed = true });
            var bytes = new List<byte>();
            var sink = new ByteSink { Bytes = bytes };
            ZombieCodec.Write(ref sink, m);
            return bytes.ToArray();
        }

        [Test]
        public void TheWire_CostsNoExtraByte_AndAnUnknownEventIsRefused()
        {
            var with = Wire(true);
            Assert.That(with.Length, Is.EqualTo(Wire(false).Length));
            var at = System.Array.FindIndex(with, b => b == (128 | 64 | (int)ZombiePart.FootR << 2));
            Assert.That(at, Is.GreaterThan(0));
            with[at] |= 1; // kind 5
            var source = new ByteSource { Cursor = new ByteCursor { Bytes = with } };
            Assert.That(ZombieCodec.Read(ref source, new ZombieMessage()), Is.False);
            Assert.That(ZombieCodec.WireVersion, Is.EqualTo(3u));
        }

        [Test]
        public void TheHitMarker_TellsABlockedShotFromAHeadshot()
        {
            var blocked = new HitConfirmInfo { Region = HitboxRegion.Head, Blocked = true };
            var body = new HitConfirmInfo { Region = HitboxRegion.Torso };
            var head = new HitConfirmInfo { Region = HitboxRegion.Head };
            var kill = new HitConfirmInfo { Region = HitboxRegion.Head, Blocked = true, Killed = true };
            Assert.That(HitMarkerState.Classify(blocked), Is.EqualTo(HitMarkerKind.Blocked));
            Assert.That(HitMarkerState.ColourOf(HitMarkerKind.Blocked), Is.Not.EqualTo(HitMarkerState.ColourOf(HitMarkerKind.Body)));
            Assert.That(HitMarkerState.ColourOf(HitMarkerKind.Blocked), Is.Not.EqualTo(HitMarkerState.ColourOf(HitMarkerKind.Head)));
            Assert.That(HitMarkerState.Classify(kill), Is.EqualTo(HitMarkerKind.Kill));
            foreach (var (first, second, stays) in new[]
                     {
                         (blocked, body, HitMarkerKind.Blocked), (body, blocked, HitMarkerKind.Blocked), (blocked, head, HitMarkerKind.Head),
                         (head, blocked, HitMarkerKind.Head), (kill, blocked, HitMarkerKind.Kill), (blocked, kill, HitMarkerKind.Kill),
                     })
            {
                var marker = default(HitMarkerState);
                marker.Trigger(first, 1f);
                marker.Trigger(second, 1.05f);
                Assert.That(marker.Kind, Is.EqualTo(stays));
            }

            Assert.That(HitMarkerState.Duration(HitMarkerKind.Blocked), Is.GreaterThan(0f));

            // A burst that goes on into the body looks like one soon.
            var burst = default(HitMarkerState);
            burst.Trigger(blocked, 1f);
            for (var shot = 1; shot <= 4; shot++) burst.Trigger(body, 1f + shot * 0.086f);
            Assert.That(burst.Kind, Is.EqualTo(HitMarkerKind.Body));
            Assert.That(burst.Alpha(1.35f), Is.GreaterThan(0.9f));
        }

        [Test]
        public void TheGreyBox_WearsItsHelmetAndVest_AndLosesOnlyTheHelmet()
        {
            var root = new GameObject("views").transform;
            try
            {
                var index = Spawn();
                _world.Step(3);
                _world.Crowd.Advance(new ViewTime(_world.Tick, 0f));
                _world.Crowd.TryGet(index, out var ghost);
                var view = new GreyBoxZombieView(root, null, true, true);
                view.Show(ghost);
                int Visible() => root.GetComponentsInChildren<MeshRenderer>().Length;
                Assert.That(Visible(), Is.EqualTo(ZombieAnatomy.Count + 2));
                _world.Hit(index, ZombiePart.Head, 100);
                _world.Step();
                _world.Crowd.Advance(new ViewTime(_world.Tick, 0f));
                view.Place(ghost, new ZombieDraw { Distance = 5f, FullMotion = true });
                Assert.That(Visible(), Is.EqualTo(ZombieAnatomy.Count + 1));
            }
            finally
            {
                Object.DestroyImmediate(root.gameObject);
            }
        }

        [Test]
        public void TheClientShowsSparks_NotBlood_OnAHelmet()
        {
            _settings.HelmetHits = 2;
            var catalog = ScriptableObject.CreateInstance<ZombieCatalog>();
            var committed = AssetDatabase.LoadAssetAtPath<ZombieCatalog>(ZombieContentGenerator.CatalogPath);
            catalog.Configure(new[] { _world.Definition }, committed.Assets, committed.Placeholder);
            var views = new ZombieViews(catalog, forceGreyBox: true);
            _world.Crowd.Listener = views;
            try
            {
                var index = Spawn();
                _world.Step(3);
                _world.Crowd.Advance(new ViewTime(_world.Tick, 0f));
                _world.Hit(index, ZombiePart.Head, 100, client: 2);
                _world.Step();
                _world.Crowd.Advance(new ViewTime(_world.Tick, 0f));
                Assert.That(views.Blood.Live(BloodBurst.Sparks), Is.EqualTo(1));
                Assert.That(views.Blood.LiveBursts, Is.EqualTo(1));
                Assert.That(views.Blood.LiveStains, Is.EqualTo(0));

                // The player's own shot at the head shows it at once, at another part it is blood.
                _world.Crowd.TryGet(index, out var ghost);
                HitBodies.Get(ghost.Pose.Body).TryGetCentre(ghost.Pose, (int)ZombiePart.Head, out var head);
                HitBodies.Get(ghost.Pose.Body).TryGetCentre(ghost.Pose, (int)ZombiePart.ThighL, out var thigh);
                _world.Crowd.OwnShot(CrowdIds.ToEntity(index), head + Vector3.back * 0.15f, Vector3.forward);
                Assert.That(views.Blood.Live(BloodBurst.Sparks), Is.EqualTo(2));
                _world.Crowd.OwnShot(CrowdIds.ToEntity(index), thigh + Vector3.back * 0.12f, Vector3.forward);
                Assert.That(views.Blood.Live(BloodBurst.Graze), Is.EqualTo(1));

                // The centre of a blast met the thigh, side pellets the helmet: the server's word still brings sparks.
                var before = views.Blood.Live(BloodBurst.Sparks);
                _world.Hit(index, ZombiePart.Head, 12, kind: ShotKind.Pellets);
                _world.Step();
                _world.Crowd.Advance(new ViewTime(_world.Tick, 0f));
                Assert.That(ghost.HelmetLost, Is.True);
                Assert.That(views.Blood.Live(BloodBurst.Sparks), Is.EqualTo(before + 1));
            }
            finally
            {
                _world.Crowd.Listener = null;
                views.Dispose();
                Object.DestroyImmediate(catalog);
            }
        }

        [Test]
        public void TheLocalSoldiers_HideTheirSmallGear_FarAway_ButNeverTheHelmet(
            [Values("zombie.military_sentry", "zombie.military_corpsman", "zombie.military_breacher")] string id)
        {
            var prefab = AssetRegistry.Resolve(id, null)?.Prefab;
            if (prefab == null)
            {
                Assert.Ignore("No local soldiers here.");
            }

            var body = Object.Instantiate(prefab);
            try
            {
                var look = new ZombieArmorLook(body.transform);
                Assert.That(look.HasHelmet, Is.True);
                var gear = body.GetComponentsInChildren<MeshRenderer>(true);
                foreach (var r in gear) TestContext.WriteLine($"{r.name} {r.bounds.size.magnitude:0.00} m, {r.sharedMaterials.Length} material(s)");
                look.SetDetail(false);
                var hidden = gear.Where(r => r.forceRenderingOff).ToArray();
                TestContext.WriteLine($"{id}: {hidden.Length} of {gear.Length} hidden");
                Assert.That(hidden.Length, Is.GreaterThanOrEqualTo(gear.Length / 2));
                Assert.That(hidden.Any(r => r.GetComponentInParent<Transform>().name == ZombieArmorLook.HelmetName), Is.False);
                look.SetDetail(true);
                Assert.That(gear.Any(r => r.forceRenderingOff), Is.False);
            }
            finally
            {
                Object.DestroyImmediate(body);
            }
        }

        [Test]
        public void TheSoldiers_AppearOnlyInTheHighTiers_AmongOrdinaryOnes([Values(0, 1, 2, 3, 4, 5)] int tier)
        {
            var catalog = AssetDatabase.LoadAssetAtPath<ZombieCatalog>(ZombieContentGenerator.CatalogPath);
            var count = new int[catalog.Definitions.Length];
            for (var i = 0; i < 1000; i++) count[ZombieSpawnRules.Pick(catalog.Definitions, tier, i / 1000f)]++;
            Assert.That(count[0], Is.GreaterThan(250), "ordinary ones everywhere");
            for (var i = 1; i < count.Length; i++)
            {
                Assert.That(count[i], tier >= 4 && catalog.Definitions[i].SpawnWeight > 0 ? Is.GreaterThan(50) : Is.EqualTo(0), catalog.Definitions[i].Id);
                Assert.That(ZombieSpawnRules.Share(catalog.Definitions, catalog.Definitions[i], tier), Is.EqualTo(count[i] / 1000f).Within(0.002f));
            }
        }

        [Test]
        public void TheSoldiers_AreInTheCatalog_AfterTheInfected()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<ZombieCatalog>(ZombieContentGenerator.CatalogPath);
            var infected = catalog.Definitions[0].Settings;
            Assert.That(infected.HelmetHits + infected.BodyArmorPermille, Is.EqualTo(0));
            foreach (var id in new[] { "zombie.military_sentry", "zombie.military_corpsman", "zombie.military_breacher" })
            {
                var soldier = catalog.Get(catalog.IndexOf(id));
                Assert.That(soldier, Is.Not.Null, id);
                Assert.That(soldier.Settings.HelmetHits, Is.GreaterThan(0));
                Assert.That(soldier.Settings.BodyArmorPermille, Is.GreaterThan(0));
                Assert.That(soldier.Settings.OneShotSeversLimbs, Is.True);
                Assert.That(soldier.AssetId, Is.EqualTo(id));
                Assert.That(soldier.Outfits.Length, Is.EqualTo(1));
            }
        }

        [Test]
        public void TheNewNumbers_AreCheckedAndHashed()
        {
            var definition = _world.Definition;
            var hash = definition.ComputeHash();
            foreach (var change in new System.Action<ZombieSettings>[]
                     {
                         s => s.OneShotSeversLimbs ^= true, s => s.SeverMinCentiHp++, s => s.PelletsToSeverLimb++, s => s.MaxLimbsPerShot--,
                         s => s.HelmetHits++, s => s.BodyArmorPermille++,
                     })
            {
                change(_settings);
                Assert.That(definition.ComputeHash(), Is.Not.EqualTo(hash));
                hash = definition.ComputeHash();
                Assert.That(definition.Validate(), Is.Empty);
            }

            _settings.SeverMinCentiHp = 0;
            _settings.MaxLimbsPerShot = 5;
            _settings.HelmetHits = -1;
            _settings.BodyArmorPermille = 1000;
            Assert.That(definition.Validate().Count, Is.EqualTo(4));
        }
    }
}
