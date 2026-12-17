using System.Collections.Generic;
using System.Linq;
using System.Text;
using Game.Net;
using Game.Net.Combat;
using Game.Weapons;
using Game.Zombies;
using Game.Zombies.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Game.Tests.Zombies
{
    /// <summary>One shot per limb (ADR 015): the numbers of every weapon, and which limbs a blast takes.</summary>
    public sealed class ZombieLimbRuleTests
    {
        private static readonly int[] Metres = { 5, 15, 25, 40 };
        private ZombieTestWorld _world;
        private ZombieSettings _settings;

        [SetUp]
        public void SetUp()
        {
            _world = new ZombieTestWorld();
            _settings = _world.Definition.Settings;
            _settings.OneShotSeversLimbs = true;
            _settings.WanderRadiusCm = 0;
        }

        [TearDown]
        public void TearDown() => _world.Dispose();

        private static WeaponCatalog Weapons() => AssetDatabase.LoadAssetAtPath<WeaponCatalog>("Assets/Game/Content/Weapons/WeaponCatalog.asset");

        private static ZombieDefinition Infected() => AssetDatabase.LoadAssetAtPath<ZombieDefinition>(ZombieContentGenerator.DefinitionPath);

        private static IEnumerable<ZombiePart> Limbs()
        {
            for (var p = ZombiePart.UpperArmL; p <= ZombiePart.FootR; p++) yield return p;
        }

        private ZombieEvent[] Severed() => _world.Server.Events.Where(e => e.Kind == ZombieEventKind.Sever).ToArray();

        private void Pellet(int index, ZombiePart part, int hp, uint input = 1, int shooter = ZombieTestWorld.Shooter, int pellet = -1) =>
            _world.Hit(index, part, hp, input: input, kind: ShotKind.Pellets, shooter: shooter, pellet: pellet);

        /// <summary>The table the owner asked for: hits on a limb until it is off. Printed, and checked against the rule.</summary>
        [Test]
        public void EveryWeapon_TakesEveryLimb_InOneShot_AtItsRange()
        {
            var catalog = Weapons();
            var table = new StringBuilder("hits until the part is off (shotgun: pellets on it), at 5 / 15 / 25 / 40 m\n");
            JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(Infected().Settings), _settings);
            _settings.WanderRadiusCm = 0;
            _settings.CorpseMs = 33;
            Assert.That(_settings.OneShotSeversLimbs, Is.True, "the committed zombie has the rule");
            var old = new ZombieSettings();
            foreach (var definition in catalog.Weapons)
            {
                var weapon = catalog.Bake(definition);
                foreach (var part in Limbs().Take(3).Concat(Limbs().Skip(6).Take(3)))
                {
                    table.Append(definition.Id.PadRight(24)).Append(part.ToString().PadRight(10));
                    foreach (var metres in Metres)
                    {
                        if (metres * 100 > weapon.MaxRangeCm && !(weapon.IsMelee && metres == Metres[0]))
                        {
                            table.Append("    -    ");
                            continue;
                        }

                        var cm = weapon.IsMelee ? 150 : metres * 100;
                        var index = _world.Spawn(new Vector3(0f, 0f, 5f));
                        var hits = 0;
                        while (!ZombieAnatomy.Missing(_world.Zombie(index).Loss, part) && hits < 200)
                        {
                            _world.Zombie(index).Health[0] = 10000; // only the limb is measured
                            _world.Hit(index, part, weapon, cm, input: (uint)++hits, kind: weapon.ShotKind);
                            _world.Step();
                        }

                        var price = DamageModel.HitCentiHp(weapon, HitboxRegion.Torso, cm);
                        Assert.That(hits, Is.EqualTo(_settings.HitsToSever(part, price, weapon.ShotKind)), $"{definition.Id} {part} {metres} m");
                        if (weapon.ShotKind != ShotKind.Pellets || metres < 24) Assert.That(hits, Is.EqualTo(1), $"{definition.Id} {part} {metres} m");
                        table.Append($" {hits,2} (was {old.HitsToSever(part, price, weapon.ShotKind),2})");
                        _world.Hit(index, ZombiePart.Head, 500, input: 999);
                        _world.Step(3);
                    }

                    table.Append('\n');
                }
            }

            Debug.Log(table);
        }

        [Test]
        public void TheOldRule_IsStillThere_WhenTheSwitchIsOff()
        {
            Assert.That(new ZombieSettings().OneShotSeversLimbs, Is.False);
            _settings.OneShotSeversLimbs = false;
            var index = _world.Spawn(Vector3.zero);
            foreach (var part in new[] { ZombiePart.HandL, ZombiePart.HandR, ZombiePart.FootL })
            {
                for (var i = 0; i < 2; i++) Pellet(index, part, 15);
            }

            _world.Step();
            Assert.That(Severed().Length, Is.EqualTo(3), "by the health of the parts, without a limit per shot");
            _world.Hit(index, ZombiePart.ThighR, 59, input: 2);
            _world.Step();
            Assert.That(ZombieAnatomy.Missing(_world.Zombie(index).Loss, ZombiePart.ThighR), Is.False);
        }

        [Test]
        public void TheLimb_ComesOffWhereItWasHit_AndTheBodyTakesItsShareAsBefore()
        {
            var index = _world.Spawn(Vector3.zero);
            _world.Hit(index, ZombiePart.HandL, 19);
            _world.Step();
            var z = _world.Zombie(index);
            Assert.That(z.Loss, Is.EqualTo(LimbLoss.HandL), "a shot in the hand takes the hand");
            Assert.That(z.Health[0], Is.EqualTo(10000 - 665));
            Assert.That(_world.In.Confirms.Single().DamageCentiHp, Is.EqualTo(1900));
            _world.Hit(index, ZombiePart.ThighR, 19, input: 2);
            _world.Step();
            Assert.That(z.Loss, Is.EqualTo(LimbLoss.HandL | LimbLoss.ThighR | LimbLoss.ShinR | LimbLoss.FootR), "one in the thigh the whole leg");
            Assert.That(z.Alive, Is.True);
            Assert.That(z.BusyUntil, Is.GreaterThan(_world.Tick), "it falls");
            _world.Hit(index, ZombiePart.ForearmL, 45, input: 3, kind: ShotKind.Melee);
            _world.Step();
            Assert.That(ZombieAnatomy.Missing(z.Loss, ZombiePart.ForearmL), Is.True, "the axe too, and above an old cut");
        }

        [Test]
        public void AWeakHit_WearsThePartDown()
        {
            var index = _world.Spawn(Vector3.zero);
            for (var i = 0; i < 2; i++)
            {
                _world.Hit(index, ZombiePart.HandR, 5, input: (uint)i + 1);
                _world.Step();
                Assert.That(_world.Zombie(index).Loss, Is.EqualTo(LimbLoss.None));
            }

            _world.Hit(index, ZombiePart.HandR, 5, input: 3);
            _world.Step();
            Assert.That(_world.Zombie(index).Loss, Is.EqualTo(LimbLoss.HandR));
        }

        [Test]
        public void ABlast_TakesTheMostHitLimbs_AndNeverMoreThanTwo()
        {
            var index = _world.Spawn(Vector3.zero);
            Pellet(index, ZombiePart.Torso, 1);
            Pellet(index, ZombiePart.HandR, 12);
            Pellet(index, ZombiePart.ShinL, 12);
            Pellet(index, ZombiePart.FootL, 12);
            Pellet(index, ZombiePart.UpperArmL, 12);
            Pellet(index, ZombiePart.HandL, 12);
            Pellet(index, ZombiePart.ForearmL, 12);
            _world.Step();
            var z = _world.Zombie(index);
            Assert.That(z.Loss, Is.EqualTo(ZombieAnatomy.Sever(ZombieAnatomy.Sever(LimbLoss.None, ZombiePart.UpperArmL), ZombiePart.ShinL)),
                "three on the left arm and two on the left leg, each cut at the uppermost part that was hit");
            Assert.That(Severed().Select(e => e.Part), Is.EqualTo(new[] { ZombiePart.UpperArmL, ZombiePart.ShinL }));
            Assert.That(z.Health[(int)ZombiePart.HandR], Is.EqualTo(300), "the third limb is only wounded");
            Assert.That(z.Health[0], Is.EqualTo(10000 - 100 - 6 * 420));
            Assert.That(_world.In.Confirms.Single().DamageCentiHp, Is.EqualTo(100 + 6 * 1200));
            Pellet(index, ZombiePart.HandR, 12, input: 2);
            _world.Step();
            Assert.That(ZombieAnatomy.Missing(z.Loss, ZombiePart.HandR), Is.True, "the next shot takes it");
        }

        [Test]
        public void TheLimbOfTheCentrePellet_AlwaysGoes_EvenWhenOthersCaughtMore()
        {
            var index = _world.Spawn(Vector3.zero);
            Pellet(index, ZombiePart.ShinR, 12);
            foreach (var part in new[] { ZombiePart.ThighL, ZombiePart.ShinL, ZombiePart.HandL, ZombiePart.HandL, ZombiePart.HandL })
            {
                Pellet(index, part, 12);
            }

            _world.Step();
            Assert.That(Severed().Select(e => e.Part), Is.EqualTo(new[] { ZombiePart.ShinR, ZombiePart.HandL }));
        }

        [Test]
        public void AStrayPellet_IsNotTheCentreOne_WhenThatOneMissed()
        {
            var index = _world.Spawn(Vector3.zero);
            Pellet(index, ZombiePart.HandR, 12, pellet: 1);
            Pellet(index, ZombiePart.ThighL, 12, pellet: 5);
            Pellet(index, ZombiePart.ShinL, 12, pellet: 6);
            Pellet(index, ZombiePart.ShinR, 12, pellet: 7);
            Pellet(index, ZombiePart.ShinR, 12, pellet: 8);
            _world.Step();
            Assert.That(Severed().Select(e => e.Part), Is.EquivalentTo(new[] { ZombiePart.ThighL, ZombiePart.ShinR }));
        }

        [Test]
        public void TheInspectorsTable_CountsWearingDownToo()
        {
            _settings.PelletsToSeverLimb = 3;
            Assert.That(_settings.HitsToSever(ZombiePart.HandL, 1200, ShotKind.Pellets), Is.EqualTo(2));
            var index = _world.Spawn(Vector3.zero);
            Pellet(index, ZombiePart.HandL, 12);
            Pellet(index, ZombiePart.HandL, 12);
            _world.Step();
            Assert.That(Severed().Single().Part, Is.EqualTo(ZombiePart.HandL));
        }

        [Test]
        public void WearingDown_DoesNotGetAroundTheLimitOfAShot()
        {
            var index = _world.Spawn(Vector3.zero);
            foreach (var part in new[] { ZombiePart.ThighL, ZombiePart.ThighR, ZombiePart.HandL })
            {
                for (var i = 0; i < 3; i++) Pellet(index, part, part == ZombiePart.HandL ? 5 : 12);
            }

            _world.Step();
            var z = _world.Zombie(index);
            Assert.That(Severed().Length, Is.EqualTo(2));
            Assert.That(ZombieAnatomy.Missing(z.Loss, ZombiePart.HandL), Is.False);
            Assert.That(z.Health[(int)ZombiePart.HandL], Is.EqualTo(1), "it hangs by a thread");
        }

        [Test]
        public void WhenLimbsAreHitAlike_TheOneHitFirstGoes_AndAShotgunsCentrePelletIsFirst()
        {
            _settings.MaxLimbsPerShot = 1;
            foreach (var first in new[] { ZombiePart.ShinR, ZombiePart.ForearmL })
            {
                var index = _world.Spawn(Vector3.zero);
                Pellet(index, first, 12);
                Pellet(index, first == ZombiePart.ShinR ? ZombiePart.ForearmL : ZombiePart.ShinR, 12);
                _world.Step();
                Assert.That(Severed().Single().Part, Is.EqualTo(first));
            }
        }

        [Test]
        public void PelletsNeeded_AreCountedPerLimb_AndPerShot()
        {
            _settings.PelletsToSeverLimb = 2;
            var index = _world.Spawn(Vector3.zero);
            Pellet(index, ZombiePart.ShinL, 12);
            Pellet(index, ZombiePart.ShinL, 12, input: 2);
            Pellet(index, ZombiePart.ShinL, 12, shooter: 8);
            _world.Step();
            Assert.That(Severed(), Is.Empty, "three shots of one pellet each");
            Pellet(index, ZombiePart.ShinR, 12, input: 3);
            Pellet(index, ZombiePart.ThighR, 12, input: 3);
            _world.Step();
            Assert.That(Severed().Single().Part, Is.EqualTo(ZombiePart.ThighR));
            _world.Hit(index, ZombiePart.HandL, 12, input: 4);
            _world.Step();
            Assert.That(Severed().Single().Part, Is.EqualTo(ZombiePart.HandL), "a bullet is not a pellet");
        }

        [Test]
        public void TheCuts_ComeBeforeTheDeath_SoAClientShowsThem()
        {
            var index = _world.Spawn(Vector3.zero);
            _world.Step(3);
            for (var i = 0; i < 9; i++) Pellet(index, i < 7 ? ZombiePart.Torso : ZombiePart.UpperArmR, 15);
            _world.Step();
            Assert.That(_world.Zombie(index).Alive, Is.False);
            Assert.That(_world.In.Events.Select(e => e.Kind).Last(), Is.EqualTo(ZombieEventKind.Death));
            Assert.That(_world.In.Events.First().Kind, Is.EqualTo(ZombieEventKind.Sever));
            _world.Crowd.Advance(new ViewTime(_world.Tick, 0f));
            _world.Crowd.TryGet(index, out var ghost);
            Assert.That(ghost.Loss, Is.EqualTo(_world.Zombie(index).Loss));
            Assert.That(ghost.Loss, Is.Not.EqualTo(LimbLoss.None));
            Assert.That(ghost.Dead, Is.True);
        }

        [Test]
        public void ManyShooters_InOneTick_GiveTheSameResult_InAnyOrder([Values(1, 2, 3)] int seed)
        {
            var random = new System.Random(seed);
            var shots = new List<(ZombiePart Part, uint Input, int Shooter)>();
            for (var s = 0; s < 5; s++)
            for (var p = 0; p < 9; p++)
            {
                shots.Add(((ZombiePart)random.Next(2, ZombieAnatomy.Count), (uint)(10 + s % 2), 3 + s));
            }

            var results = new List<string>();
            foreach (var reversed in new[] { false, true })
            {
                var world = new ZombieTestWorld();
                world.Definition.Settings.OneShotSeversLimbs = true;
                world.Spawn(Vector3.zero);
                // The pellets of one shot always come together and in order; the shots of a tick in any order.
                var groups = shots.GroupBy(s => s.Shooter);
                foreach (var shot in (reversed ? groups.Reverse() : groups).SelectMany(g => g))
                {
                    world.Hit(0, shot.Part, 7, input: shot.Input, kind: ShotKind.Pellets, shooter: shot.Shooter);
                }

                world.Step();
                var z = world.Zombie(0);
                results.Add($"{z.Loss} {string.Join(",", z.Health)} {z.Alive} " +
                            string.Join(";", world.Server.Events.Select(e => $"{e.Kind} {e.Part}")));
                world.Dispose();
            }

            Assert.That(results[0], Is.EqualTo(results[1]));
        }

        /// <summary>
        /// The real shotgun, through the real hit validation with its spread: how often a blast aimed at the middle of a limb
        /// takes that limb, and how often any.
        /// </summary>
        [Test]
        public void TheShotgun_TakesTheLimbItIsAimedAt()
        {
            const int Shots = 30;
            var catalog = Weapons();
            var weapon = catalog.Bake(catalog.Weapons.Single(w => w.PelletCount > 1));
            var table = new StringBuilder($"shotgun, aimed at a limb of a standing zombie: that limb off / hit but spared by the limit / any limb off / killed, of {Shots}\n");
            foreach (var aiming in new[] { false, true })
            foreach (var part in new[] { ZombiePart.UpperArmL, ZombiePart.ForearmR, ZombiePart.HandL, ZombiePart.ThighL, ZombiePart.ShinR })
            {
                table.Append(aiming ? "aimed " : "hip   ").Append(part.ToString().PadRight(10));
                foreach (var metres in new[] { 3, 5, 10, 15, 20, 25, 40 })
                {
                    int shots = 0, limb = 0, spared = 0, any = 0, killed = 0;
                    for (var shot = 0; shots < Shots; shot++)
                    {
                        var world = new ZombieTestWorld(1, (uint)(shot + 1)) { Tick = (uint)(100 + shot * 37) };
                        JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(Infected().Settings), world.Definition.Settings);
                        world.Definition.Settings.WanderRadiusCm = 0;
                        world.Spawn(new Vector3(0f, 0f, metres), 180f + (shot % 7 - 3) * 20f);
                        world.Step(8);
                        var view = new ViewTime(world.Tick - 3, 0.5f);
                        world.Crowd.Advance(view);
                        world.Crowd.TryGet(0, out var ghost);
                        HitBodies.Get(ghost.Pose.Body).TryGetCentre(ghost.Pose, (int)part, out var centre);
                        var eye = new Vector3(0f, 1.6f, 0f);
                        world.Crowd.Raycast(eye, (centre - eye).normalized, 100f, out var aimed, out _);
                        if (ZombieAnatomy.Limb((ZombiePart)aimed.Part) != ZombieAnatomy.Limb(part))
                        {
                            world.Dispose(); // another part is in front of it: not what somebody aims at
                            continue;
                        }

                        shots++;
                        world.Fire(eye, (centre - eye).normalized, view, weapon, aiming);
                        world.Step();
                        var loss = world.Zombie(0).Loss;
                        var first = 2 + ZombieAnatomy.Limb(part) * 3;
                        if (((int)loss & 7 << first) != 0) limb++;
                        else if (Enumerable.Range(first, 3).Any(p => world.Zombie(0).Health[p] < world.Definition.Settings.PartHealthCentiHp((ZombiePart)p))) spared++;
                        if ((loss & ~LimbLoss.Head) != 0) any++;
                        if (!world.Zombie(0).Alive) killed++;
                        Assert.That(world.Server.Events.Count(e => e.Kind == ZombieEventKind.Sever && e.Part != ZombiePart.Head),
                            Is.LessThanOrEqualTo(2));
                        world.Dispose();
                    }

                    table.Append($"  {metres,2} m {limb,2}/{spared}/{any,2}/{killed,2}");
                    if (metres <= 5) Assert.That(limb, Is.GreaterThanOrEqualTo(Shots - 2), $"{part} at {metres} m, aiming {aiming}\n{table}");
                }

                table.Append('\n');
            }

            Debug.Log(table);
        }
    }
}
