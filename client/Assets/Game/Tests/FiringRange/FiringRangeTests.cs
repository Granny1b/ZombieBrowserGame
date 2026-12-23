using System;
using System.Collections.Generic;
using System.Linq;
using Game.DevTools;
using Game.Inventory;
using Game.Net;
using Game.Net.Combat;
using Game.Net.Server;
using Game.Weapons;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

namespace Game.Tests.FiringRange
{
    /// <summary>
    /// The firing range (ADR 037). The bursts here take the game's whole way without a network: the weapon step, the server's
    /// check of the shot, the damage service, and the range's targets as the crowd. What the range measures has to be what
    /// <see cref="TtkModel"/> says for the same weapon, whatever numbers the owner gave it.
    /// </summary>
    public sealed class FiringRangeTests
    {
        private const int Shooter = 3;
        private const float Chest = 1.21f;

        private sealed class NoWalls : ILevelRaycaster
        {
            public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out float distance)
            {
                distance = 0f;
                return false;
            }
        }

        private sealed class Vest : IArmorSource
        {
            public int Stopped;
            public int ArmorPermille(int entityId, HitboxRegion region) => 123;
            public void OnStopped(int entityId, HitboxRegion region, int centiHp) => Stopped += centiHp;
        }

        /// <summary>A host with one player who stands still, sees every recoil kick coming, and holds the trigger.</summary>
        private sealed class Host : IDisposable
        {
            public readonly HitValidationService Shots;
            public readonly DamageService Damage = new DamageService();
            public readonly FiringRangeLog Log = new FiringRangeLog();
            public readonly FiringRangeTargets Targets;
            public MotorState State;
            public WeaponLoadout Loadout;
            public int Fired;
            public uint Now = 10;

            /// <summary>False: the mouse stays where it is and the shots climb.</summary>
            public bool HoldsAgainstRecoil = true;

            private WeaponInput _input;

            public Host(in WeaponSettings weapon, FireMode mode, in CombatRulesSettings rules, IEnumerable<Vector3> feet, bool spread = false)
            {
                Shots = new HitValidationService(HitboxHistory.DefaultCapacity, new NoWalls()) { LogShots = false, MatchSecret = 7u, ZeroSpread = !spread };
                Damage.Configure(rules);
                Shots.ResultSink = Damage;
                Take(weapon, mode, 0);
                Targets = new FiringRangeTargets(Shots, Damage, Log, feet, 180f, Held);
                Targets.Install();
                Step(false);
                Step(false);
            }

            public void Take(in WeaponSettings weapon, FireMode mode, int index)
            {
                Loadout = default;
                Loadout.Set(0, WeaponSlotLoadout.Of(weapon, weapon.MagazineSize, 0, -1, index));
                State = new MotorState { Position = Vector3.zero, Armed = true, Weapon = WeaponState.Spawn(WeaponSlot.Primary, weapon, weapon.MagazineSize) };
                State.Weapon.Mode = mode;
                _input = new WeaponInput { RequestedFireMode = mode };
            }

            private RangeShooter? Held() => new RangeShooter
            {
                WeaponIndex = Loadout.Get(0).WeaponIndex, Settings = Loadout.Get(0).Settings, Mode = State.Weapon.Mode, Aiming = State.Aiming,
                SprayIndex = Mathf.Max(0, State.Weapon.SprayIndex - 1),
            };

            /// <summary>One tick, in the order of the session: the player's step and shot, then what flies, the targets, the damage.</summary>
            public void Step(bool trigger, Vector3? at = null)
            {
                Now++;
                _input.Trigger = trigger;
                if (trigger && _input.TriggerSeq == State.Weapon.SeenTriggerSeq)
                {
                    _input.TriggerSeq = WeaponInput.NextSeq(_input.TriggerSeq);
                }

                var result = WeaponSimulation.Step(ref State.Weapon, _input, Loadout, default);
                if (result.Fired)
                {
                    Fired++;
                    AimMath.YawPitch(((at ?? new Vector3(0f, Chest, 50f)) - HitboxLayout.Eye(Vector3.zero, Posture.Stand)).normalized, out State.Yaw, out State.Pitch);
                    ShotRecoil.Offset(State, Loadout, result, out var up, out var right);
                    if (HoldsAgainstRecoil)
                    {
                        State.Yaw -= right / 1000f;
                        State.Pitch += up / 1000f;
                    }

                    var snapshot = ShooterSnapshot.FromStep(Now, Now, State, Loadout, result);
                    Shots.ValidateFire(Shooter, 0, snapshot, new NetTick(Now), 0d,
                        new FireRequest { Direction = snapshot.ShotLook, InputTick = Now, Tick = Now - 1, Alpha = 0f }, FireClaim.Miss, new Seen(Targets));
                }

                Shots.Tick(Now);
                Targets.Tick(Now);
                Damage.Flush(Now, null);
            }

            private sealed class Seen : IHitTargetFilter
            {
                private readonly FiringRangeTargets _targets;
                public Seen(FiringRangeTargets targets) => _targets = targets;
                public bool CanHit(int entityId, ViewTime view) => _targets.CanHit(0, entityId, view);
            }

            /// <summary>Until a target dies, or the magazine is empty and everything landed.</summary>
            public void ShootUntilDead(Vector3 at)
            {
                for (var after = 0; Log.Kills == 0 && after < 40;)
                {
                    Step(true, at);
                    after += State.Weapon.Magazine == 0 ? 1 : 0;
                }
            }

            public void Dispose() => Targets.Remove();
        }

        private static WeaponCatalog Catalog() =>
            AssetDatabase.LoadAssetAtPath<WeaponCatalog>("Assets/Game/Content/Weapons/WeaponCatalog.asset");

        private static IEnumerable<string> Guns() =>
            Catalog().Weapons.Where(w => w != null && !w.IsMelee).Select(w => w.Id);

        private static readonly CombatRulesSettings Rules = CombatRulesSettings.Default;

        private static WeaponSettings Rifle()
        {
            var rifle = WeaponSettings.TestRifle;
            rifle.HeadshotsKill = false;
            return rifle;
        }

        [Test]
        public void ABurst_NeedsTheShotsAndTheTimeOfTheModel([ValueSource(nameof(Guns))] string id)
        {
            var catalog = Catalog();
            var weapon = catalog.Bake(catalog.Weapons.First(w => w.Id == id));
            var rules = catalog.BakeRules();
            var armors = DevTools.FiringRange.ArmorsOf(new ItemContent(ItemCatalogDefinition.Load(), catalog), rules);
            Assert.That(armors.Select(a => a.Name).Distinct().Count(), Is.GreaterThan(1), "with and without a vest");
            var killed = 0;
            for (var target = 0; target < FiringRangeLane.Count; target++)
            {
                var metres = FiringRangeLane.MetresOf(target);
                for (var mode = FireMode.Semi; mode <= FireMode.Auto; mode++)
                {
                    if (!weapon.Supports(mode))
                    {
                        continue;
                    }

                    foreach (var armor in armors)
                    {
                        var what = $"{id} {mode} at {metres} m, armour {armor.Name}";
                        using var host = new Host(weapon, mode, rules, new[] { new Vector3(0f, 0f, metres) });
                        host.Targets.Armor = armor;
                        host.Step(false);
                        host.ShootUntilDead(new Vector3(0f, Chest, metres));
                        if (host.Log.Kills == 0)
                        {
                            // Out of its range, or more shots than a magazine holds: the model has to know the second.
                            var hit = Mathf.RoundToInt(metres * 100f);
                            Assert.That(hit + 100 > weapon.MaxRangeCm ||
                                        TtkModel.TtkMs(weapon, mode, rules.MaxHealthCentiHp, HitboxRegion.Torso, hit, 1000, armor.Body) == TtkModel.Unreachable,
                                Is.True, what + ": a magazine did not kill, and the model says it does");
                            continue;
                        }

                        killed++;
                        var kill = host.Log.LastKill;
                        Assert.That(host.Log.HitsOn(HitboxRegion.Torso), Is.GreaterThan(0), what);
                        Assert.That(host.Log.HitsOn(HitboxRegion.Head) + host.Log.HitsOn(HitboxRegion.Legs), Is.Zero, what);
                        kill.Model(kill.PelletPermille, out var shots, out var ms);
                        Assert.That(kill.Shots, Is.EqualTo(shots), what);
                        Assert.That(kill.Ms, Is.EqualTo(ms), what);
                        Assert.That(kill.PelletPermille, Is.EqualTo(1000), what);
                        Assert.That(kill.DistanceCm / 100f, Is.EqualTo(metres).Within(0.5f), what);
                        Assert.That(host.Log.DamageCentiHp, Is.EqualTo(rules.MaxHealthCentiHp), what + ": a target loses the health it has, not more");
                    }
                }
            }

            Assert.That(killed, Is.GreaterThan(0), "the gun kills at no distance: nothing was compared");
        }

        [Test]
        public void HeadsAndLegs_ArePricedByTheGame()
        {
            var weapon = WeaponSettings.TestRifle;
            weapon.HeadshotsKill = true;
            using var host = new Host(weapon, FireMode.Semi, Rules, new[] { new Vector3(0f, 0f, 10f) });
            host.ShootUntilDead(new Vector3(0f, 1.65f, 10f));
            Assert.That(host.Log.HitsOn(HitboxRegion.Head), Is.EqualTo(1));
            Assert.That(host.Log.LastKill.Shots, Is.EqualTo(1));
            Assert.That(host.Log.LastKill.Ms, Is.Zero);
            Assert.That(host.Log.DamageCentiHp, Is.EqualTo(Rules.MaxHealthCentiHp));
            host.Targets.StartOver();
            host.Step(false);
            host.ShootUntilDead(new Vector3(0f, 0.4f, 10f));
            Assert.That(host.Log.LastKill.Shots, Is.EqualTo(TtkModel.ShotsToKill(weapon, Rules.MaxHealthCentiHp, HitboxRegion.Legs, 1000)));
        }

        [Test]
        public void Pellets_CountOnePerRay_AndTheShareIsOfThoseFired()
        {
            var shotgun = Rifle();
            shotgun.PelletCount = 8;
            shotgun.DamageCentiHp = 400;
            shotgun.SpreadHipMillideg = 4000;
            shotgun.PelletJitterPermille = 1000;
            using var host = new Host(shotgun, FireMode.Semi, Rules, new[] { new Vector3(0f, 0f, 10f) }, spread: true);
            host.ShootUntilDead(new Vector3(0f, Chest, 10f));
            var log = host.Log;
            Assert.That(log.Pellets, Is.EqualTo(log.Shots * 8));
            Assert.That(log.PelletHits, Is.InRange(1, log.Pellets - 1), "at 4 degrees some of them pass the target");
            Assert.That(log.HitsOn(HitboxRegion.Head) + log.HitsOn(HitboxRegion.Torso) + log.HitsOn(HitboxRegion.Legs), Is.EqualTo(log.PelletHits));
            Assert.That(log.ShotsThatHit, Is.LessThanOrEqualTo(log.Shots));
            Assert.That(log.LastKill.Shots, Is.LessThanOrEqualTo(log.ShotsThatHit));
        }

        /// <summary>Also a measurement: the log shows what the rules and charts work out beside what steady shots at the chest do.</summary>
        [Test]
        public void ThePelletsThatArrive_GetFewerWithTheDistance()
        {
            var catalog = Catalog();
            var rules = catalog.BakeRules();
            foreach (var definition in catalog.Weapons)
            {
                if (definition == null || definition.IsMelee || catalog.Bake(definition).PelletCount < 2)
                {
                    continue;
                }

                var weapon = catalog.Bake(definition);
                foreach (var aiming in new[] { false, true })
                {
                    var before = 1001;
                    foreach (var metres in new[] { 5f, 10f, 15f, 25f, 50f })
                    {
                        int fired = 0, arrived = 0;
                        using var host = new Host(weapon, FireMode.Semi, rules, new[] { new Vector3(0f, 0f, metres) }, spread: true);
                        for (var shot = 0; shot < 300; shot++)
                        {
                            host.Take(weapon, FireMode.Semi, 0); // steady again, and loaded
                            host.State.Aiming = aiming;
                            host.Targets.StartOver();
                            host.Step(false);
                            host.Step(true, new Vector3(0f, Chest, metres));
                            fired += host.Log.Pellets;
                            arrived += host.Log.PelletHits;
                        }

                        Assert.That(fired, Is.EqualTo(300 * weapon.PelletCount));
                        var share = arrived * 1000 / fired;
                        TestContext.WriteLine($"{definition.Id} {(aiming ? "aiming" : "from the hip")} {metres} m: {share / 10} %, aiming on paper {PelletModel.HitPermille(weapon, (int)(metres * 100)) / 10} %");
                        if (aiming)
                        {
                            Assert.That(PelletModel.HitPermille(weapon, (int)(metres * 100)), Is.EqualTo(share).Within(40), $"{definition.Id} at {metres} m");
                        }

                        Assert.That(share, Is.LessThanOrEqualTo(before + 20));
                        before = share;
                    }
                }
            }
        }

        [Test]
        public void TheTrace_ShowsThePattern_AndWhatTheMouseDidAboutIt()
        {
            using var host = new Host(Rifle(), FireMode.Auto, Rules, new[] { new Vector3(0f, 0f, 1000f) });
            for (var i = 0; i < 20; i++)
            {
                host.Step(true);
            }

            var held = host.Log.Trace.ToArray();
            Assert.That(held.Length, Is.EqualTo(host.Fired).And.GreaterThan(4));
            RecoilModel.Offset(Rifle(), held.Length - 1, false, out var up, out var right);
            Assert.That(held.Last().Pattern.y, Is.EqualTo(up / 1000f).Within(1e-3f));
            Assert.That(held.Last().Pattern.x, Is.EqualTo(right / 1000f).Within(1e-3f));
            Assert.That(held.Max(p => p.Shot.magnitude), Is.LessThan(0.02f), "the mouse went against every kick");

            // After a pause the next spray draws a new picture; without the mouse both lines are the same.
            for (var i = 0; i < 90; i++)
            {
                host.Step(false);
            }

            host.HoldsAgainstRecoil = false;
            for (var i = 0; i < 20; i++)
            {
                host.Step(true);
            }

            var free = host.Log.Trace;
            Assert.That(free.Count, Is.LessThan(host.Fired));
            Assert.That(free[0].Shot, Is.EqualTo(Vector2.zero));
            foreach (var point in free)
            {
                Assert.That((point.Shot - point.Pattern).magnitude, Is.LessThan(0.02f));
            }
        }

        [Test]
        public void DamagePerSecond_IsTheWeaponsPace_AndAPauseIsNoShooting()
        {
            var weapon = Rifle();
            weapon.DamageCentiHp = 100;
            weapon.Falloff = Array.Empty<FalloffKey>();
            using var host = new Host(weapon, FireMode.Auto, Rules, new[] { new Vector3(0f, 0f, 10f) });
            var at = new Vector3(0f, Chest, 10f);
            for (var i = 0; i < 25; i++)
            {
                host.Step(true, at);
            }

            host.Step(false);
            var steady = host.Log.DamagePerSecondCentiHp;
            Assert.That(steady, Is.EqualTo(weapon.Rpm / 60f * 100f).Within(8).Percent);
            Assert.That(steady, Is.EqualTo(FiringRangeLog.ModelPerSecondCentiHp(weapon, FireMode.Auto, 1000, 1000, 0, Rules.MaxHealthCentiHp)).Within(8).Percent);
            for (var i = 0; i < 100; i++)
            {
                host.Step(false);
            }

            host.Step(true, at);
            host.Step(false);
            Assert.That(host.Log.DamagePerSecondCentiHp, Is.EqualTo(steady).Within(8).Percent);
        }

        [Test]
        public void ATarget_FallsAndStandsUpAgain_AndHealsWhenLeftAlone()
        {
            using var host = new Host(Rifle(), FireMode.Auto, Rules, new[] { new Vector3(0f, 0f, 10f) });
            var at = new Vector3(0f, Chest, 10f);
            host.ShootUntilDead(at);
            Assert.That(host.Targets.IsStanding(0), Is.False);
            var hits = host.Log.ShotsThatHit;
            for (var i = 0; i < 10; i++)
            {
                host.Step(true, at);
            }

            Assert.That(host.Log.ShotsThatHit, Is.EqualTo(hits), "nobody hits a body that lies there");
            for (var i = 0; i < FiringRangeTargets.DownTicks; i++)
            {
                host.Step(false);
            }

            Assert.That(host.Targets.IsStanding(0), Is.True);
            Assert.That(host.Targets.HealthCentiHp(0), Is.EqualTo(Rules.MaxHealthCentiHp));
            host.Take(Rifle(), FireMode.Semi, 0);
            while (host.Log.ShotsThatHit == hits)
            {
                host.Step(true, at);
            }

            Assert.That(host.Targets.HealthCentiHp(0), Is.LessThan(Rules.MaxHealthCentiHp));
            for (var i = 0; i < FiringRangeTargets.HealTicks + 2; i++)
            {
                host.Step(false);
            }

            Assert.That(host.Targets.HealthCentiHp(0), Is.EqualTo(Rules.MaxHealthCentiHp));
        }

        [Test]
        public void AnotherWeapon_FindsNewNumbersAndWholeTargets()
        {
            using var host = new Host(Rifle(), FireMode.Auto, Rules, new[] { new Vector3(0f, 0f, 10f) });
            var at = new Vector3(0f, Chest, 10f);
            while (host.Log.ShotsThatHit < 2)
            {
                host.Step(true, at);
            }

            host.Take(Rifle(), FireMode.Auto, 1);
            host.ShootUntilDead(at);
            host.Step(false);
            Assert.That(host.Log.WeaponIndex, Is.EqualTo(1));
            Assert.That(host.Log.LastKill.Shots, Is.EqualTo(TtkModel.ShotsToKill(Rifle(), Rules.MaxHealthCentiHp, HitboxRegion.Torso, 1000)));
            Assert.That(host.Log.DamageCentiHp, Is.EqualTo(Rules.MaxHealthCentiHp), "the two hits of the first weapon are not in it");
        }

        /// <summary>The key is pressed between two ticks, so the next tick may bring a shot before it starts over.</summary>
        [Test]
        public void StartOver_ForgetsAShotOfTheSameTick_WithItsHit()
        {
            using var host = new Host(Rifle(), FireMode.Semi, Rules, new[] { new Vector3(0f, 0f, 10f) });
            var at = new Vector3(0f, Chest, 10f);
            host.Targets.StartOver();
            host.Step(true, at);
            Assert.That(host.Fired, Is.EqualTo(1));
            for (var i = 0; i < 40; i++)
            {
                host.Step(false);
            }

            Assert.That(host.Log.Shots + host.Log.ShotsThatHit, Is.Zero);
            Assert.That(host.Log.DamageCentiHp, Is.Zero);
            Assert.That(host.Targets.HealthCentiHp(0), Is.EqualTo(Rules.MaxHealthCentiHp));
            host.ShootUntilDead(at);
            Assert.That(host.Log.LastKill.Shots, Is.EqualTo(TtkModel.ShotsToKill(Rifle(), Rules.MaxHealthCentiHp, HitboxRegion.Torso, 1000)));
            Assert.That(host.Log.Shots, Is.EqualTo(host.Log.LastKill.Shots));
            Assert.That(host.Log.DamageCentiHp, Is.EqualTo(Rules.MaxHealthCentiHp));
        }

        [Test]
        public void StartOver_ForgetsABoltThatIsStillInTheAir()
        {
            var bow = Rifle();
            bow.Projectile = true;
            bow.MuzzleVelocityCmPerS = 10000;
            bow.ZeroDistanceCm = 5000;
            using var host = new Host(bow, FireMode.Semi, Rules, new[] { new Vector3(0f, 0f, 50f) });
            host.Step(true, new Vector3(0f, Chest, 50f));
            Assert.That(host.Fired, Is.EqualTo(1));
            Assert.That(host.Log.ShotsThatHit, Is.Zero, "it flies for half a second");
            host.Targets.StartOver();
            var hurt = false;
            for (var i = 0; i < 40; i++)
            {
                host.Step(false);
                hurt |= host.Targets.HealthCentiHp(0) < Rules.MaxHealthCentiHp;
            }

            Assert.That(hurt, Is.True, "it never arrived: nothing was tested");
            Assert.That(host.Log.Shots + host.Log.ShotsThatHit, Is.Zero);
            Assert.That(host.Targets.HealthCentiHp(0), Is.EqualTo(Rules.MaxHealthCentiHp));
        }

        [Test]
        public void TwoShotsInOneTick_TheOneThatKilledIsTheLast()
        {
            var log = new FiringRangeLog();
            var weapon = Rifle();
            weapon.DamageCentiHp = 6000;
            weapon.Falloff = Array.Empty<FalloffKey>();
            log.Use(new RangeShooter { WeaponIndex = 0, Settings = weapon, Mode = FireMode.Auto });
            ShotHit At(uint input) => new ShotHit { VictimId = 9, Region = HitboxRegion.Torso, InputTick = input, DistanceCm = 1000 };
            log.Settle(9, new[] { At(100) }, 6000, false, 10000, 0);
            log.Settle(9, new[] { At(103), At(106) }, 4000, true, 10000, 0);
            Assert.That(log.LastKill.Shots, Is.EqualTo(2));
            Assert.That(log.LastKill.Ms, Is.EqualTo(100));
        }

        [Test]
        public void Remove_PutsEverythingBack_AndRealPlayersKeepTheirArmour()
        {
            var shots = new HitValidationService(HitboxHistory.DefaultCapacity, new NoWalls());
            var damage = new DamageService { Armor = new Vest() };
            var (sink, armor) = ((IShotResultSink)damage, damage.Armor);
            shots.ResultSink = sink;
            var targets = new FiringRangeTargets(shots, damage, new FiringRangeLog(), new[] { Vector3.forward }, 180f, () => null)
            {
                Armor = new RangeArmor("heavy", 550, 0),
            };
            targets.Install();
            targets.Tick(1);
            Assert.That(CrowdServices.Server, Is.SameAs(targets));
            Assert.That(damage.Armor.ArmorPermille(5, HitboxRegion.Torso), Is.EqualTo(123));
            Assert.That(damage.Armor.ArmorPermille(CrowdIds.First, HitboxRegion.Torso), Is.EqualTo(550));
            Assert.That(damage.Armor.ArmorPermille(CrowdIds.First, HitboxRegion.Legs), Is.Zero);
            damage.Armor.OnStopped(CrowdIds.First, HitboxRegion.Torso, 10);
            Assert.That(((Vest)armor).Stopped, Is.Zero, "a target's vest is nobody's item");
            targets.Remove();
            Assert.That(shots.ResultSink, Is.SameAs(sink));
            Assert.That(damage.Armor, Is.SameAs(armor));
            Assert.That(CrowdServices.Server, Is.Null);
            Assert.That(CrowdServices.View, Is.Null);
            Assert.That(damage.IsRegistered(CrowdIds.First), Is.False);
        }

        [Test]
        public void TheLane_HidesNoTargetBehindAnother()
        {
            var eye = FiringRangeLane.FiringLine + Vector3.up * 1.6f;
            for (var i = 0; i < FiringRangeLane.Count; i++)
            {
                var feet = FiringRangeLane.FeetOf(i);
                Assert.That(Vector3.Distance(FiringRangeLane.FiringLine, feet), Is.EqualTo(FiringRangeLane.MetresOf(i)).Within(0.01f));
                for (var j = 0; j < i; j++)
                {
                    if (i < 3)
                    {
                        Assert.That(Vector3.Angle(feet - FiringRangeLane.FiringLine, FiringRangeLane.FeetOf(j) - FiringRangeLane.FiringLine),
                            Is.GreaterThan(15f), "pellets that pass one target would meet the other");
                    }

                    foreach (var height in new[] { 0.2f, Chest, 1.7f })
                    {
                        var to = feet + Vector3.up * height - eye;
                        Assert.That(HitboxLayout.Raycast(new HitboxPose { Feet = FiringRangeLane.FeetOf(j) }, eye, to.normalized, to.magnitude, out HitboxHit _, 0.15f),
                            Is.False, $"{FiringRangeLane.MetresOf(j)} m stands before {FiringRangeLane.MetresOf(i)} m");
                    }
                }
            }
        }

        [Test]
        public void TheWords_ArePlain_AndSayWhatThePaperSays()
        {
            using var host = new Host(Rifle(), FireMode.Auto, Rules, new[] { new Vector3(0f, 0f, 25f) });
            Assert.That(RangeWords.Of(host.Log, Rules, 0, null).HasKill, Is.False);
            host.ShootUntilDead(new Vector3(0f, Chest, 25f));
            var words = RangeWords.Of(host.Log, Rules, 0, "Rifle");
            Assert.That(words.HasKill, Is.True);
            Assert.That(words.KillShots, Is.EqualTo(words.PaperShots));
            Assert.That(words.KillTime, Is.EqualTo(words.PaperTime));
            Assert.That(words.Title, Is.EqualTo("Rifle"));
            Assert.That(FiringRangeLog.ModelPerSecondCentiHp(Rifle(), FireMode.Auto, 2500, 1000, 0, Rules.MaxHealthCentiHp),
                Is.EqualTo(host.Log.DamagePerSecondCentiHp).Within(5).Percent, "a whole target shot down, with the last shot worth what was left");
            Assert.That(words.Shots, Does.Contain("100 %"));
            Assert.That(words.Pellets, Is.Empty);
        }

        [Test]
        public void NoBuildContainsTheRange_AndItFindsTheItemServer()
        {
            var built = CompilationPipeline.GetAssemblies(AssembliesType.PlayerWithoutTestAssemblies).Select(a => a.name).ToArray();
            Assert.That(built, Does.Contain("Game.DevTools").And.Not.Contain("Game.FiringRange"));
            Assert.That(CompilationPipeline.GetAssemblies(AssembliesType.Editor).Select(a => a.name), Does.Contain("Game.FiringRange"));
            Assert.That(TypeCache.GetTypesDerivedFrom<MonoBehaviour>().Any(t => t.Name == DevTools.FiringRange.ZombiesName), Is.True, "nobody would switch them off");
            Assert.That(FiringRangeAmmo.FindServer()?.PropertyType, Is.EqualTo(typeof(IInventoryServer)), "without it the rounds run out");
        }
    }
}
