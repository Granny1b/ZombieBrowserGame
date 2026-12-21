using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using Game.Net.Server;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// ADR 005 round 2 on the server, as pure code with fake geometry: the cheat harness (recoil-aware direction bound,
    /// weapon range, dead shooters), hybrid seeded spread with every pellet in one rewind, lag-compensated projectiles
    /// (one chord per tick at a constant rewind age, catch-up, gravity, level, max flight and range), melee sweeps (one
    /// target per swing), the result sink also for buffered shots, the view-time cross-check, and the damage batch
    /// (region multipliers, falloff, pellet merging, same-tick trades, overkill, hits on the dead).
    /// </summary>
    public sealed partial class CombatServerTests
    {
        private const int Shooter = 3;
        private const int Target = 7;
        private const int Other = 9;
        private const double RoundTrip = 8d;

        private static readonly Vector3 StandEye = new Vector3(0f, 1.6f, 0f);

        private sealed class RecordingSink : IShotResultSink
        {
            public readonly List<FireResult> Resolved = new List<FireResult>();
            public readonly List<ShotHit> Hits = new List<ShotHit>();
            public IDamageService Damage;

            public void OnShotResolved(in FireSubmission submission, in FireResult result)
            {
                Resolved.Add(result);
                Damage?.OnShotResolved(submission, result);
            }

            public void OnHit(in ShotHit hit, in WeaponSettings weapon)
            {
                Hits.Add(hit);
                Damage?.OnHit(hit, weapon);
            }
        }

        private sealed class RecordingOutput : IDamageOutput
        {
            public readonly List<DamageEvent> Damaged = new List<DamageEvent>();
            public readonly List<DeathEvent> Deaths = new List<DeathEvent>();

            public void OnDamaged(in DamageEvent damage) => Damaged.Add(damage);

            public void OnDeath(in DeathEvent death) => Deaths.Add(death);
        }

        [TearDown]
        public void RestoreLayout() => HitboxLayout.SetActive(null);

        private sealed class Vest : IArmorSource
        {
            public int Permille = 200;
            public int Stopped;

            public int ArmorPermille(int entityId, HitboxRegion region) => entityId == Target && region == HitboxRegion.Torso ? Permille : 0;

            public void OnStopped(int entityId, HitboxRegion region, int centiHp)
            {
                Assert.That(region, Is.EqualTo(HitboxRegion.Torso));
                Stopped += centiHp;
            }
        }

        [Test]
        public void AVest_StopsItsShareOfAHitOnTheBody_AndWears()
        {
            var vest = new Vest();
            var damage = new DamageService { Armor = vest };
            damage.Configure(CombatRulesSettings.Default);
            damage.Register(Target, 2);
            var output = new RecordingOutput();
            var weapon = new WeaponSettings
            {
                DamageCentiHp = 2000, HeadPermille = 1000, TorsoPermille = 1000, LegsPermille = 1000, AmmoDamagePermille = 1000,
                PelletCount = 1,
            };
            var hit = new ShotHit { AttackerId = Other, VictimId = Target, Region = HitboxRegion.Torso, Kind = ShotKind.Melee };
            damage.OnHit(hit, weapon);
            hit.Region = HitboxRegion.Legs;
            damage.OnHit(hit, weapon);
            damage.Flush(1, output);
            Assert.That(output.Damaged[0].FinalCentiHp, Is.EqualTo(1600));
            Assert.That(output.Damaged[1].FinalCentiHp, Is.EqualTo(2000), "the vest does not cover the legs");
            Assert.That(vest.Stopped, Is.EqualTo(400));

            // Half goes through the vest's share, all of it with full penetration (water).
            hit.Region = HitboxRegion.Torso;
            weapon.ArmorPenetrationPermille = 500;
            damage.OnHit(hit, weapon);
            damage.Flush(2, output);
            Assert.That(output.Damaged[2].FinalCentiHp, Is.EqualTo(1800));
            weapon.ArmorPenetrationPermille = 1000;
            damage.OnHit(hit, weapon);
            damage.Flush(3, output);
            Assert.That(output.Damaged[3].FinalCentiHp, Is.EqualTo(2000));
            Assert.That(vest.Stopped, Is.EqualTo(600));

            // Pellets of one shot on head and body become one entry: the vest still pays for its own.
            weapon.ArmorPenetrationPermille = 0;
            weapon.DamageCentiHp = 100;
            hit.Kind = ShotKind.Pellets;
            hit.InputTick = 9;
            damage.OnHit(hit, weapon);
            hit.Region = HitboxRegion.Head;
            damage.OnHit(hit, weapon);
            damage.Flush(4, output);
            Assert.That(output.Damaged[4].Region, Is.EqualTo(HitboxRegion.Head));
            Assert.That(output.Damaged[4].FinalCentiHp, Is.EqualTo(180));
            Assert.That(vest.Stopped, Is.EqualTo(620));
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>Poses for ticks 1..40: the shooter at the origin, the target at <paramref name="target"/>.</summary>
        private static HitValidationService NewService(Vector3 target, out RecordingSink sink, FakeLevel level = null,
            Vector3? other = null)
        {
            var service = new HitValidationService(HitboxHistory.DefaultCapacity, level ?? FakeLevel.Empty)
            {
                LogShots = false,
                MatchSecret = 12345u,
            };
            for (uint tick = 1; tick <= 40; tick++)
            {
                service.RecordPose(new NetTick(tick), Target, target, 180f);
                service.RecordPose(new NetTick(tick), Shooter, Vector3.zero, 0f);
                if (other.HasValue)
                {
                    service.RecordPose(new NetTick(tick), Other, other.Value, 180f);
                }
            }

            sink = new RecordingSink();
            service.ResultSink = sink;
            return service;
        }

        private static ShooterSnapshot Armed(in WeaponSettings weapon, Vector3 direction, uint inputTick = 1,
            uint serverTick = 20)
        {
            var snapshot = ShotValidationTests.Aimed(StandEye, direction, inputTick, Posture.Stand, serverTick);
            snapshot.Weapon = weapon;
            snapshot.Kind = weapon.ShotKind;
            snapshot.Pellets = (byte)Mathf.Max(1, weapon.PelletCount);
            snapshot.WeaponIndex = 2;
            snapshot.AmmoKey = 1;
            return snapshot;
        }

        private static FireRequest Request(Vector3 direction, uint inputTick = 1, uint view = 18) => new FireRequest
        {
            Direction = direction, InputTick = inputTick, Tick = view, Alpha = 0f,
        };

        private static FireResult Validate(HitValidationService service, in ShooterSnapshot shooter, in FireRequest request,
            uint arrival = 20, double roundTrip = RoundTrip) =>
            service.ValidateFire(Shooter, 1, shooter, new NetTick(arrival), roundTrip, request, FireClaim.Miss);

        private static Vector3 Yawed(float degrees) => Quaternion.Euler(0f, degrees, 0f) * Vector3.forward;

        /// <summary>A rifle without spread, recoil or falloff (direction and range cases).</summary>
        private static WeaponSettings Rifle()
        {
            var rifle = WeaponSettings.TestRifle;
            rifle.SpreadHipMillideg = 0;
            rifle.SpreadAdsMillideg = 0;
            rifle.SpreadMovingMillidegPerMps = 0;
            rifle.BloomPerShotMillideg = 0;
            return rifle;
        }

        private static WeaponSettings Shotgun(int jitterPermille = 0)
        {
            var shotgun = Rifle();
            shotgun.Class = WeaponClass.Shotgun;
            shotgun.DamageCentiHp = 1000;
            shotgun.PelletCount = 8;
            shotgun.SpreadHipMillideg = 500; // 0.5 degrees: about 0.17 m at 20 m
            shotgun.PelletJitterPermille = jitterPermille;
            shotgun.PelletPattern = new[]
            {
                new PelletOffset(0, 0), new PelletOffset(500, 0), new PelletOffset(-500, 0), new PelletOffset(0, 500),
                new PelletOffset(0, -500), new PelletOffset(350, 350), new PelletOffset(-350, -350), new PelletOffset(350, -350),
            };
            return shotgun;
        }

        private static WeaponSettings Projectile(int velocityCmPerS, int gravityPermille = 0, int maxFlightTicks = 30)
        {
            var gun = Rifle();
            gun.Class = WeaponClass.Sniper;
            gun.Projectile = true;
            gun.MuzzleVelocityCmPerS = velocityCmPerS;
            gun.GravityPermille = gravityPermille;
            gun.ZeroDistanceCm = 0;
            gun.MaxFlightTicks = maxFlightTicks;
            return gun;
        }

        private static WeaponSettings Axe() => new WeaponSettings
        {
            Class = WeaponClass.Melee,
            Slot = WeaponSlot.Melee,
            DamageCentiHp = 3500,
            HeadPermille = 1000,
            TorsoPermille = 1000,
            LegsPermille = 1000,
            AmmoDamagePermille = 1000,
            WindupTicks = 1,
            ActiveTicks = 2,
            RecoveryTicks = 10,
            ReachCm = 200,
            SweepRadiusCm = 30,
        };

        // ------------------------------------------------------------------ direction (W5) and range

        [Test]
        public void Direction_IsCheckedAgainstTheLookPlusTheEnforcedRecoil()
        {
            var service = NewService(new Vector3(0f, 0f, 20f), out var sink);
            service.ZeroSpread = true;
            var rifle = Rifle();

            // The input looks 6 degrees left; the server's own weapon step kicked the shot 6 degrees right: the shot
            // leaves straight at the target (the client's tracer = the server's ray). Within the bound around the
            // recoil-turned look, so it hits; against the bare look (5.3 degrees at 20 m) it would be rejected.
            var honest = Armed(rifle, Yawed(-6f));
            honest.RecoilYawMillideg = 6000;
            var result = Validate(service, honest, Request(Vector3.forward));
            Assert.That(result.Verdict, Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(result.Hit.EntityId, Is.EqualTo(Target));
            Assert.That(result.DirectionErrorDegrees, Is.LessThan(0.05f));
            Assert.That(sink.Hits, Has.Count.EqualTo(1));

            // The same input without that kick (the server's step says the spray index was 0): the shot cannot have
            // gone there. A no-recoil cheat: the input looks at the target, the server's step kicked 6 degrees right, the
            // client sends the un-kicked direction. Both are rejected hits.
            var noKick = Armed(rifle, Yawed(-6f), inputTick: 2);
            Assert.That(Validate(service, noKick, Request(Vector3.forward, 2)).Verdict, Is.EqualTo(FireVerdict.RejectedDirection));
            var noRecoilCheat = Armed(rifle, Vector3.forward, inputTick: 3);
            noRecoilCheat.RecoilYawMillideg = 6000;
            Assert.That(Validate(service, noRecoilCheat, Request(Vector3.forward, 3)).Verdict,
                Is.EqualTo(FireVerdict.RejectedDirection));

            // Following the kick (the honest shot of that input) misses the target 2 m to the right: no hit, no reject.
            var followed = Validate(service, noRecoilCheat, Request(noRecoilCheat.ShotLook, 4));
            Assert.That(followed.Verdict, Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(followed.Hit.IsHit, Is.False);
            Assert.That(sink.Hits, Has.Count.EqualTo(1), "rejected shots never reach the damage");
            Assert.That(service.Stats.DirectionRejected, Is.EqualTo(2));
        }

        [Test]
        public void Range_AHitBeyondTheWeaponsMaxRange_IsAMiss()
        {
            var service = NewService(new Vector3(0f, 0f, 20f), out var sink);
            var shortGun = Rifle();
            shortGun.MaxRangeCm = 1500;
            var result = Validate(service, Armed(shortGun, Vector3.forward), Request(Vector3.forward));
            Assert.That(result.Verdict, Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(result.Hit.IsHit, Is.False);
            Assert.That(result.OutOfRange, Is.True);
            Assert.That(sink.Hits, Is.Empty);
            Assert.That(service.Stats.OutOfRange, Is.EqualTo(1));

            var longGun = Rifle();
            longGun.MaxRangeCm = 2500;
            Assert.That(Validate(service, Armed(longGun, Vector3.forward, 2), Request(Vector3.forward, 2)).Hit.IsHit, Is.True);
            Assert.That(HitValidationService.WeaponRange(default, 300f), Is.EqualTo(300f), "no weapon range: the rules' range");
            Assert.That(HitValidationService.WeaponRange(longGun, 300f), Is.EqualTo(25f));
        }

        // ------------------------------------------------------------------ spread (W6)

        [Test]
        public void Pellets_AreAllTestedInOneRewind_AndMergeIntoOneDamageEvent()
        {
            var service = NewService(new Vector3(0f, 0f, 20f), out var sink);
            var damage = new DamageService();
            damage.Register(Target, 70);
            sink.Damage = damage;
            var shotgun = Shotgun();

            // Aimed at the torso centre (1.21 m) 20 m away.
            var direction = (new Vector3(0f, 1.21f, 20f) - StandEye).normalized;
            var result = Validate(service, Armed(shotgun, direction), Request(direction));
            Assert.That(result.Verdict, Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(result.Kind, Is.EqualTo(ShotKind.Pellets));
            Assert.That(result.Pellets, Is.EqualTo(8));
            Assert.That(result.PelletHits, Is.EqualTo(8), "a 0.5 degree pattern stays inside a torso at 20 m");
            Assert.That(sink.Hits, Has.Count.EqualTo(8));
            Assert.That(service.Stats.Pellets, Is.EqualTo(8));

            var output = new RecordingOutput();
            damage.Flush(21, output);
            Assert.That(output.Damaged, Has.Count.EqualTo(1), "one shot, one victim: one damage event");
            Assert.That(output.Damaged[0].Hits, Is.EqualTo(8));
            var expected = 0;
            foreach (var hit in sink.Hits)
            {
                expected += DamageModel.HitCentiHp(shotgun, hit.Region, hit.DistanceCm);
            }

            Assert.That(output.Damaged[0].FinalCentiHp, Is.EqualTo(expected));
            Assert.That(damage.HealthCentiHp(Target), Is.EqualTo(damage.MaxHealthCentiHp - expected));
        }

        [Test]
        public void Spread_HybridSeed_SharesTheAuthoredPattern_AndHidesTheJitter()
        {
            var a = NewService(new Vector3(0f, 0f, 20f), out _);
            var b = NewService(new Vector3(0f, 0f, 20f), out _);
            b.MatchSecret = 999u;
            var forward = Vector3.forward;

            // Without jitter every pellet is the authored pattern: the same for any secret (the client can draw it).
            var plain = Armed(Shotgun(), forward, 5);
            var cone = a.ConeMillideg(plain);
            Assert.That(cone, Is.EqualTo(500));
            for (var p = 0; p < 8; p++)
            {
                Assert.That(Vector3.Angle(a.PelletDirection(Shooter, plain, forward, cone, p),
                    b.PelletDirection(Shooter, plain, forward, cone, p)), Is.LessThan(1e-4f));
            }

            Assert.That(Vector3.Angle(forward, a.PelletDirection(Shooter, plain, forward, cone, 1)), Is.EqualTo(0.25f).Within(0.01f));

            // With jitter the secret decides it; the same secret and seed always give the same direction.
            var jittered = Armed(Shotgun(200), forward, 5);
            var differs = false;
            for (var p = 0; p < 8; p++)
            {
                var da = a.PelletDirection(Shooter, jittered, forward, cone, p);
                Assert.That(Vector3.Angle(da, a.PelletDirection(Shooter, jittered, forward, cone, p)), Is.EqualTo(0f));
                differs |= Vector3.Angle(da, b.PelletDirection(Shooter, jittered, forward, cone, p)) > 1e-3f;
                Assert.That(Vector3.Angle(forward, da), Is.LessThanOrEqualTo(0.5f * 1.2f + 0.01f), "pattern + jitter stays near the cone");
            }

            Assert.That(differs, Is.True);

            // Shared mode: the jitter comes from the shared seed (identical for every secret).
            a.SpreadSeedMode = SpreadSeedMode.Shared;
            b.SpreadSeedMode = SpreadSeedMode.Shared;
            Assert.That(Vector3.Angle(a.PelletDirection(Shooter, jittered, forward, cone, 3),
                b.PelletDirection(Shooter, jittered, forward, cone, 3)), Is.LessThan(1e-4f));

            // A bullet's cone sample turns the client's direction by at most the cone; zero spread leaves it alone.
            var rifle = Armed(WeaponSettings.TestRifle, forward, 6);
            var rifleCone = a.ConeMillideg(rifle);
            Assert.That(rifleCone, Is.EqualTo(3000));
            Assert.That(Vector3.Angle(forward, a.PelletDirection(Shooter, rifle, forward, rifleCone, 0)),
                Is.LessThanOrEqualTo(3.01f));
            a.ZeroSpread = true;
            Assert.That(a.ConeMillideg(rifle), Is.EqualTo(0));
        }

        // ------------------------------------------------------------------ result sink, dead shooters, view time

        [Test]
        public void BufferedShots_ReachTheResultSink_WhenTheirInputRuns()
        {
            var service = NewService(new Vector3(0f, 0f, 20f), out var sink);
            var status = service.SubmitFire(new FireSubmission
            {
                ShooterId = Shooter, ShooterClientId = 1, ArrivalTick = 20, SenderTick = 22, RoundTripTicks = RoundTrip,
                Request = Request(Vector3.forward, 22, 18), Claim = FireClaim.Miss,
            }, out _);
            Assert.That(status, Is.EqualTo(FireSubmitStatus.Buffered));
            Assert.That(sink.Resolved, Is.Empty);

            service.RecordShooterInput(Shooter, Armed(Rifle(), Vector3.forward, 22, 22));
            Assert.That(sink.Resolved, Has.Count.EqualTo(1));
            Assert.That(sink.Resolved[0].Verdict, Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(sink.Resolved[0].BufferedTicks, Is.EqualTo(2));
            Assert.That(sink.Hits, Has.Count.EqualTo(1));
            Assert.That(sink.Hits[0].VictimId, Is.EqualTo(Target));
            Assert.That(sink.Hits[0].InputTick, Is.EqualTo(22u));
            Assert.That(sink.Hits[0].VictimFeet.z, Is.EqualTo(20f).Within(1e-4f));
        }

        private static FireSubmission Submit(uint inputTick, uint senderTick, uint arrival, uint view) => new FireSubmission
        {
            ShooterId = Shooter, ShooterClientId = 1, ArrivalTick = arrival, SenderTick = senderTick,
            RoundTripTicks = RoundTrip, Request = Request(Vector3.forward, inputTick, view), Claim = FireClaim.Miss,
        };

        [Test]
        public void DeadShooter_InputsThatRanAfterTheDeath_AreRejected_TradesCount()
        {
            var service = NewService(new Vector3(0f, 0f, 20f), out var sink);
            for (uint tick = 10; tick <= 16; tick++)
            {
                service.RecordShooterInput(Shooter, Armed(Rifle(), Vector3.forward, tick, tick));
            }

            service.MarkDead(Shooter, 15);

            // Its input ran in the tick it died in (before the damage flush): a same-tick trade, it counts.
            service.SubmitFire(Submit(15, 20, 20, 13), out var trade);
            Assert.That(trade.Verdict, Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(trade.Hit.EntityId, Is.EqualTo(Target));

            // Ran after the death, or not yet simulated while dead: rejected at once, never buffered.
            service.SubmitFire(Submit(16, 20, 20, 14), out var after);
            Assert.That(after.Verdict, Is.EqualTo(FireVerdict.RejectedDead));
            Assert.That(service.SubmitFire(Submit(25, 25, 20, 18), out var future), Is.EqualTo(FireSubmitStatus.Rejected));
            Assert.That(future.Verdict, Is.EqualTo(FireVerdict.RejectedDead));
            Assert.That(service.Stats.Verdicts.Get(FireVerdict.RejectedDead), Is.EqualTo(2));
            Assert.That(FireVerdictCounts.Key(FireVerdict.RejectedDead), Is.EqualTo("dead"));
            Assert.That(sink.Hits, Has.Count.EqualTo(1));

            // A request that was waiting when the shooter died: its input runs after the death.
            var buffered = NewService(new Vector3(0f, 0f, 20f), out var bufferedSink);
            Assert.That(buffered.SubmitFire(Submit(22, 22, 20, 18), out _), Is.EqualTo(FireSubmitStatus.Buffered));
            Assert.That(buffered.SubmitFire(Submit(23, 23, 20, 18), out _), Is.EqualTo(FireSubmitStatus.Buffered));
            buffered.MarkDead(Shooter, 22);
            buffered.RecordShooterInput(Shooter, Armed(Rifle(), Vector3.forward, 22, 22)); // the death tick: counts
            buffered.RecordShooterInput(Shooter, Armed(Rifle(), Vector3.forward, 23, 23));
            Assert.That(bufferedSink.Resolved, Has.Count.EqualTo(2));
            Assert.That(bufferedSink.Resolved[0].Verdict, Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(bufferedSink.Resolved[1].Verdict, Is.EqualTo(FireVerdict.RejectedDead));
            Assert.That(bufferedSink.Hits, Has.Count.EqualTo(1));

            // Alive again (a respawn under the same id): its new inputs count.
            buffered.MarkAlive(Shooter);
            buffered.RecordShooterInput(Shooter, Armed(Rifle(), Vector3.forward, 30, 30));
            buffered.SubmitFire(Submit(30, 30, 31, 28), out var revived);
            Assert.That(revived.Verdict, Is.EqualTo(FireVerdict.Evaluated));
        }

        [Test]
        public void ViewTime_FarBehindTheLatencyEstimate_IsCountedAsSuspect()
        {
            var service = NewService(new Vector3(0f, 0f, 20f), out _);
            // Arrival 20, round trip 8: expected view about 20 - 4 - 3 = 13; suspect below 13 - 6 = 7.
            var old = Validate(service, Armed(Rifle(), Vector3.forward, 1), Request(Vector3.forward, 1, 6));
            Assert.That(old.Verdict, Is.EqualTo(FireVerdict.Evaluated), "suspect, not rejected");
            Assert.That(old.ViewTimeSuspect, Is.True);
            var normal = Validate(service, Armed(Rifle(), Vector3.forward, 2), Request(Vector3.forward, 2, 12));
            Assert.That(normal.ViewTimeSuspect, Is.False);
            var unmeasured = Validate(service, Armed(Rifle(), Vector3.forward, 3), Request(Vector3.forward, 3, 6),
                roundTrip: RoundTripEstimate.NotMeasured);
            Assert.That(unmeasured.ViewTimeSuspect, Is.False, "no estimate, no suspicion");
            Assert.That(service.Stats.ViewTimeSuspect, Is.EqualTo(1));
        }

        // ------------------------------------------------------------------ projectiles (W7, W8)

        [Test]
        public void Projectile_FliesOneChordPerTick_AtAConstantRewindAge()
        {
            // The target stands in the line of fire only at tick 20 (view 18 + chord 2); at every other tick it is 5 m to
            // the side. A bullet at 10 m per tick reaches it with its second chord, tested against tick 20's poses.
            var service = new HitValidationService(HitboxHistory.DefaultCapacity, FakeLevel.Empty) { LogShots = false };
            for (uint tick = 1; tick <= 40; tick++)
            {
                service.RecordPose(new NetTick(tick), Target, new Vector3(tick == 20 ? 0f : 5f, 0f, 20f), 180f);
                service.RecordPose(new NetTick(tick), Shooter, Vector3.zero, 0f);
            }

            var sink = new RecordingSink();
            service.ResultSink = sink;
            var gun = Projectile(30000);
            var result = Validate(service, Armed(gun, Vector3.forward, 1, 20), Request(Vector3.forward, 1, 18));
            Assert.That(result.Verdict, Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(result.ProjectileLaunched, Is.True);
            Assert.That(result.Hit.IsHit, Is.False, "a projectile never hits at validation");
            Assert.That(service.ProjectilesInFlight, Is.EqualTo(1));

            service.Tick(21); // chord 1 (0-10 m) against view 19
            Assert.That(sink.Hits, Is.Empty);
            service.Tick(22); // chord 2 (10-20 m) against view 20
            Assert.That(sink.Hits, Has.Count.EqualTo(1));
            Assert.That(sink.Hits[0].Kind, Is.EqualTo(ShotKind.Projectile));
            Assert.That(sink.Hits[0].VictimId, Is.EqualTo(Target));
            Assert.That(sink.Hits[0].Region, Is.EqualTo(HitboxRegion.Head));
            Assert.That(sink.Hits[0].DistanceCm, Is.InRange(1980, 1995), "the travelled path is the falloff distance");
            Assert.That(service.ProjectilesInFlight, Is.EqualTo(0));
            Assert.That(service.Stats.ProjectileHits, Is.EqualTo(1));
            Assert.That(service.Stats.SinkHits, Is.EqualTo(1), "a projectile hit is a sink hit too");
            Assert.That(service.Stats.ProjectileChords, Is.EqualTo(2));
            Assert.That(service.Stats.RewindSamples, Is.EqualTo(1), "the launch's direction check rewinds");

            // The same shot arriving three ticks later: its chords of ticks 21 and 22 are flown at once (catch-up).
            sink.Hits.Clear();
            Validate(service, Armed(gun, Vector3.forward, 2, 20), Request(Vector3.forward, 2, 18), arrival: 23);
            Assert.That(sink.Hits, Has.Count.EqualTo(1));
            Assert.That(service.ProjectilesInFlight, Is.EqualTo(0));
        }

        private sealed class Everyone : IHitTargetFilter
        {
            public bool CanHit(int entityId, ViewTime view) => true;
        }

        [Test]
        public void BufferedProjectile_NeverEndsOnAPlayerThatDied_BeforeTheViewItBlendsInto()
        {
            // Review finding on round 2: a buffered request keeps the pooled arrival filter for its whole flight. Target
            // (20 m) dies in tick 21 (no pose from then on), Other stands 5 m behind it on the line. Chord 2 is tested at
            // view 20 + 0.5, a blend into the death tick, which would keep Target's tick-20 pose.
            var service = new HitValidationService(HitboxHistory.DefaultCapacity, FakeLevel.Empty) { LogShots = false };
            for (uint tick = 1; tick <= 40; tick++)
            {
                service.RecordPose(new NetTick(tick), Shooter, Vector3.zero, 0f);
                service.RecordPose(new NetTick(tick), Other, new Vector3(0f, 0f, 25f), 180f);
                if (tick < 21)
                {
                    service.RecordPose(new NetTick(tick), Target, new Vector3(0f, 0f, 20f), 180f);
                }
            }

            var sink = new RecordingSink();
            service.ResultSink = sink;
            var request = Request(Vector3.forward, 22, 18);
            request.Alpha = 0.5f;
            var status = service.SubmitFire(new FireSubmission
            {
                ShooterId = Shooter, ShooterClientId = 1, ArrivalTick = 20, SenderTick = 22, RoundTripTicks = RoundTrip,
                Request = request, Claim = FireClaim.Miss, Targets = new Everyone(),
            }, out _);
            Assert.That(status, Is.EqualTo(FireSubmitStatus.Buffered), "the pooled arrival filter is used");
            service.RecordShooterInput(Shooter, Armed(Projectile(30000), Vector3.forward, 22, 22));
            Assert.That(service.ProjectilesInFlight, Is.EqualTo(1));

            service.MarkDead(Target, 21);
            Fly(service, 23, 26);
            Assert.That(sink.Hits, Has.Count.EqualTo(1));
            Assert.That(sink.Hits[0].VictimId, Is.EqualTo(Other), "the dead player is out of lag compensation");
        }

        [Test]
        public void TwoInputsForOneTick_GiveNoExtraShot()
        {
            // Cheat harness (ADR 005 round 2): a second input under the same tick replaces the first (one snapshot per
            // input tick), and a second request for that tick is a duplicate: one shot, one hit.
            var service = NewService(new Vector3(0f, 0f, 20f), out var sink);
            service.RecordShooterInput(Shooter, Armed(Rifle(), Vector3.forward, 21, 21));
            service.RecordShooterInput(Shooter, Armed(Rifle(), Vector3.forward, 21, 21));
            Assert.That(service.SubmitFire(Submit(21, 21, 22, 18), out var first), Is.EqualTo(FireSubmitStatus.Validated));
            Assert.That(first.Verdict, Is.EqualTo(FireVerdict.Evaluated));
            service.SubmitFire(Submit(21, 21, 22, 18), out var second);
            Assert.That(second.Verdict, Is.EqualTo(FireVerdict.RejectedDuplicate));
            Assert.That(sink.Hits, Has.Count.EqualTo(1));

            // The replacing input did not fire (the server's step produced no shot on it): no shot at all.
            var replaced = NewService(new Vector3(0f, 0f, 20f), out var replacedSink);
            replaced.RecordShooterInput(Shooter, Armed(Rifle(), Vector3.forward, 21, 21));
            var idle = Armed(Rifle(), Vector3.forward, 21, 21);
            idle.Fire = false;
            replaced.RecordShooterInput(Shooter, idle);
            replaced.SubmitFire(Submit(21, 21, 22, 18), out var notFired);
            Assert.That(notFired.Verdict, Is.EqualTo(FireVerdict.RejectedNotFired));
            Assert.That(replacedSink.Hits, Is.Empty);
        }

        [Test]
        public void TwoInputsCaughtUpInOneServerTick_AreTwoShots_EachUnderItsOwnInputTick()
        {
            // ADR 005 W22 catch-up: the server ran inputs 21 and 22 in server tick 22, both fired (each its own motor and
            // weapon step, so each its own snapshot). Both requests are evaluated against the same server tick's view rule,
            // two hits; a third request for either tick is a duplicate.
            var service = NewService(new Vector3(0f, 0f, 20f), out var sink);
            service.RecordShooterInput(Shooter, Armed(Rifle(), Vector3.forward, 21, 22));
            service.RecordShooterInput(Shooter, Armed(Rifle(), Vector3.forward, 22, 22));
            Assert.That(service.SubmitFire(Submit(21, 21, 23, 18), out var first), Is.EqualTo(FireSubmitStatus.Validated));
            Assert.That(first.Verdict, Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(service.SubmitFire(Submit(22, 22, 23, 19), out var second), Is.EqualTo(FireSubmitStatus.Validated));
            Assert.That(second.Verdict, Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(sink.Hits, Has.Count.EqualTo(2));
            service.SubmitFire(Submit(22, 22, 24, 19), out var again);
            Assert.That(again.Verdict, Is.EqualTo(FireVerdict.RejectedDuplicate));

            // A request that waited for its input resolves when the caught-up input is recorded, like any other.
            var buffered = NewService(new Vector3(0f, 0f, 20f), out var bufferedSink);
            Assert.That(buffered.SubmitFire(Submit(21, 21, 20, 18), out _), Is.EqualTo(FireSubmitStatus.Buffered));
            Assert.That(buffered.SubmitFire(Submit(22, 22, 20, 18), out _), Is.EqualTo(FireSubmitStatus.Buffered));
            buffered.RecordShooterInput(Shooter, Armed(Rifle(), Vector3.forward, 21, 22));
            buffered.RecordShooterInput(Shooter, Armed(Rifle(), Vector3.forward, 22, 22));
            Assert.That(bufferedSink.Hits, Has.Count.EqualTo(2));
        }

        private static void Fly(HitValidationService service, uint from, uint to)
        {
            for (var tick = from; tick <= to; tick++)
            {
                service.Tick(tick);
            }
        }

        [Test]
        public void Projectile_Gravity_DropsTheShot()
        {
            // 50 m/s, 10 m: 0.2 s, a drop of 0.196 m. Aimed level at the head, it lands in the torso.
            var straight = NewService(new Vector3(0f, 0f, 10f), out var straightSink);
            Validate(straight, Armed(Projectile(5000), Vector3.forward), Request(Vector3.forward));
            Fly(straight, 21, 40);
            Assert.That(straightSink.Hits, Has.Count.EqualTo(1));
            Assert.That(straightSink.Hits[0].Region, Is.EqualTo(HitboxRegion.Head));

            var dropping = NewService(new Vector3(0f, 0f, 10f), out var droppingSink);
            var gun = Projectile(5000, 1000);
            Validate(dropping, Armed(gun, Vector3.forward), Request(Vector3.forward));
            Fly(dropping, 21, 40);
            Assert.That(droppingSink.Hits, Has.Count.EqualTo(1));
            Assert.That(droppingSink.Hits[0].Region, Is.EqualTo(HitboxRegion.Torso));

            // The path is the model's: 6 ticks for 10 m, 19.6 cm below the line of sight.
            var launch = new ProjectileLaunch { Origin = StandEye, Direction = Vector3.forward, Weapon = gun };
            var at6 = ServerProjectiles.PositionAt(launch, 6);
            Assert.That(at6.z, Is.EqualTo(10f).Within(1e-3f));
            Assert.That(StandEye.y - at6.y, Is.EqualTo(0.1962f).Within(1e-3f));
        }

        [Test]
        public void Projectile_StopsAtTheLevel_AfterItsMaxFlight_AndAtItsMaxRange()
        {
            var wall = FakeLevel.Box(new Vector3(-2f, 0f, 5f), new Vector3(2f, 3f, 5.5f));
            var walled = NewService(new Vector3(0f, 0f, 10f), out var walledSink, new FakeLevel(wall));
            Validate(walled, Armed(Projectile(30000), Vector3.forward), Request(Vector3.forward));
            Fly(walled, 21, 30);
            Assert.That(walledSink.Hits, Is.Empty);
            Assert.That(walled.Stats.ProjectileLevelHits, Is.EqualTo(1));
            Assert.That(walled.ProjectilesInFlight, Is.EqualTo(0));

            // 3 ticks at 10 m per tick never reach a target 40 m away.
            var brief = NewService(new Vector3(0f, 0f, 40f), out var briefSink);
            Validate(brief, Armed(Projectile(30000, 0, 3), Vector3.forward), Request(Vector3.forward));
            Fly(brief, 21, 23);
            Assert.That(brief.ProjectilesInFlight, Is.EqualTo(1));
            brief.Tick(24);
            Assert.That(brief.ProjectilesInFlight, Is.EqualTo(0));
            Assert.That(brief.Stats.ProjectilesExpired, Is.EqualTo(1));
            Assert.That(briefSink.Hits, Is.Empty);

            // A 15 m weapon range ends the flight before a target at 20 m.
            var ranged = NewService(new Vector3(0f, 0f, 20f), out var rangedSink);
            var shortGun = Projectile(30000);
            shortGun.MaxRangeCm = 1500;
            Validate(ranged, Armed(shortGun, Vector3.forward), Request(Vector3.forward));
            Fly(ranged, 21, 40);
            Assert.That(rangedSink.Hits, Is.Empty);
            Assert.That(ranged.ProjectilesInFlight, Is.EqualTo(0));

            // The flight is capped at 1 s.
            Assert.That(ServerProjectiles.FlightTicks(Projectile(30000, 0, 0)), Is.EqualTo(30));
            Assert.That(ServerProjectiles.FlightTicks(Projectile(30000, 0, 90)), Is.EqualTo(30));
        }

        [Test]
        public void Projectile_OutsideTheDirectionBound_IsNeverLaunched()
        {
            var service = NewService(new Vector3(0f, 0f, 20f), out _);
            var result = Validate(service, Armed(Projectile(30000), Yawed(-20f)), Request(Vector3.forward));
            Assert.That(result.Verdict, Is.EqualTo(FireVerdict.RejectedDirection));
            Assert.That(result.ProjectileLaunched, Is.False);
            Assert.That(service.ProjectilesInFlight, Is.EqualTo(0));
        }

        // ------------------------------------------------------------------ melee (W7)

        private static ShooterSnapshot Swing(uint inputTick, bool start, bool active)
        {
            var snapshot = Armed(Axe(), Vector3.forward, inputTick, inputTick);
            snapshot.Fire = start;
            snapshot.SwingActive = active;
            return snapshot;
        }

        [Test]
        public void Melee_SweepsItsActiveTicks_AndHitsOneTargetPerSwing()
        {
            // Two players in reach: the nearer one is hit, once, and the swing is over.
            var service = NewService(new Vector3(0f, 0f, 1.5f), out var sink, other: new Vector3(0.3f, 0f, 1.7f));
            service.RecordShooterInput(Shooter, Swing(21, true, false));
            service.SubmitFire(Submit(21, 22, 22, 19), out var started);
            Assert.That(started.Verdict, Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(started.SwingRegistered, Is.True);
            Assert.That(service.SwingsActive, Is.EqualTo(1));

            service.RecordShooterInput(Shooter, Swing(22, false, false)); // windup
            Assert.That(sink.Hits, Is.Empty);
            service.RecordShooterInput(Shooter, Swing(23, false, true));
            service.RecordShooterInput(Shooter, Swing(24, false, true));
            Assert.That(sink.Hits, Has.Count.EqualTo(1));
            Assert.That(sink.Hits[0].VictimId, Is.EqualTo(Target));
            Assert.That(sink.Hits[0].Kind, Is.EqualTo(ShotKind.Melee));
            Assert.That(sink.Hits[0].InputTick, Is.EqualTo(21u));
            Assert.That(service.Stats.MeleeSweeps, Is.EqualTo(1));
            Assert.That(service.Stats.MeleeHits, Is.EqualTo(1));
            Assert.That(service.SwingsActive, Is.EqualTo(0));

            // Stats (review findings on round 2): the melee hit is a sink hit; the swing start runs no rewind, so it stays
            // out of the rewind mean; the sweep is timed on its own.
            Assert.That(service.Stats.SinkHits, Is.EqualTo(1));
            Assert.That(service.Stats.RewindSamples, Is.Zero);
            Assert.That(service.Stats.RewindMicrosecondsMean, Is.Zero);
            Assert.That(service.Stats.MeleeMicrosecondsTotal, Is.GreaterThanOrEqualTo(0d));
            Assert.That(service.Stats.MeleeMicrosecondsMean, Is.EqualTo(service.Stats.MeleeMicrosecondsTotal));
        }

        [Test]
        public void MeleeSweep_PointBlank_OnlyInFrontOfTheLook_RegionFollowsThePitch()
        {
            // Players do not collide, so they can overlap: the eye inside an inflated capsule (review findings on round 2).
            var layout = HitboxLayoutSettings.Default;
            var down = new Vector3(0f, -1f, 1f).normalized;

            // 0.3 m in front: a level look is a head hit, the same swing pitched 45 degrees down a torso hit.
            Assert.That(layout.Sweep(Posture.Stand, new Vector3(0f, 0f, 0.3f), StandEye, Vector3.forward, 2f, 0.3f,
                out var region, out var distance, out _), Is.True);
            Assert.That(region, Is.EqualTo(HitboxRegion.Head));
            Assert.That(distance, Is.EqualTo(0f));
            Assert.That(layout.Sweep(Posture.Stand, new Vector3(0f, 0f, 0.3f), StandEye, down, 2f, 0.3f,
                out region, out distance, out _), Is.True);
            Assert.That(region, Is.EqualTo(HitboxRegion.Torso), "not head first whatever the pitch");
            Assert.That(distance, Is.EqualTo(0f));

            // 0.35 m behind (or beside and behind): never hit, level or pitched; facing it, it is.
            var behind = new Vector3(0f, 0f, -0.35f);
            Assert.That(layout.Sweep(Posture.Stand, behind, StandEye, Vector3.forward, 2f, 0.3f, out _, out _, out _), Is.False);
            Assert.That(layout.Sweep(Posture.Stand, behind, StandEye, down, 2f, 0.3f, out _, out _, out _), Is.False);
            Assert.That(layout.Sweep(Posture.Stand, new Vector3(0.25f, 0f, -0.25f), StandEye, Vector3.forward, 2f, 0.3f,
                out _, out _, out _), Is.False);
            Assert.That(layout.Sweep(Posture.Stand, behind, StandEye, Vector3.back, 2f, 0.3f, out region, out _, out _),
                Is.True);
            Assert.That(region, Is.EqualTo(HitboxRegion.Head));
        }

        [Test]
        public void Melee_APlayerBehindTheAttacker_NeverTakesTheSwing_TheOneInFrontDoes()
        {
            // Before the fix the overlapping player behind passed the "inside" test at distance 0 and ended the swing.
            var service = NewService(new Vector3(0f, 0f, 1.5f), out var sink, other: new Vector3(0f, 0f, -0.35f));
            service.RecordShooterInput(Shooter, Swing(21, true, false));
            service.SubmitFire(Submit(21, 22, 22, 19), out _);
            service.RecordShooterInput(Shooter, Swing(22, false, true));
            Assert.That(sink.Hits, Has.Count.EqualTo(1));
            Assert.That(sink.Hits[0].VictimId, Is.EqualTo(Target));
        }

        [Test]
        public void Melee_ThroughAThinWall_DoesNotHit()
        {
            // A 5 cm panel 0.30 m in front of the eye, the defender right behind it (feet 0.6 m away): the swing stops at
            // the panel, but the inflated torso (0.55 m) reaches through it. The level between the eye and the body wins.
            var open = NewService(new Vector3(0f, 0f, 0.6f), out var openSink);
            open.RecordShooterInput(Shooter, Swing(21, true, false));
            open.SubmitFire(Submit(21, 22, 22, 19), out _);
            open.RecordShooterInput(Shooter, Swing(22, false, true));
            Assert.That(openSink.Hits, Has.Count.EqualTo(1), "without the panel it is a hit");

            var panel = FakeLevel.Box(new Vector3(-2f, 0f, 0.30f), new Vector3(2f, 3f, 0.35f));
            var walled = NewService(new Vector3(0f, 0f, 0.6f), out var walledSink, new FakeLevel(panel));
            walled.RecordShooterInput(Shooter, Swing(21, true, false));
            walled.SubmitFire(Submit(21, 22, 22, 19), out _);
            walled.RecordShooterInput(Shooter, Swing(22, false, true));
            walled.RecordShooterInput(Shooter, Swing(23, false, true));
            Assert.That(walledSink.Hits, Is.Empty);
            Assert.That(walled.Stats.MeleeSweeps, Is.EqualTo(2));
        }

        [Test]
        public void Melee_OutOfReach_Misses_AndTheSwingEnds()
        {
            var service = NewService(new Vector3(0f, 0f, 5f), out var sink);
            service.RecordShooterInput(Shooter, Swing(21, true, false));
            service.SubmitFire(Submit(21, 22, 22, 19), out _);
            service.RecordShooterInput(Shooter, Swing(22, false, true));
            service.RecordShooterInput(Shooter, Swing(23, false, true));
            Assert.That(service.SwingsActive, Is.EqualTo(1));
            service.RecordShooterInput(Shooter, Swing(24, false, false));
            Assert.That(service.SwingsActive, Is.EqualTo(0));
            Assert.That(sink.Hits, Is.Empty);
            Assert.That(service.Stats.MeleeSweeps, Is.EqualTo(2));
        }

        [Test]
        public void Melee_ActiveTicksBeforeTheRequest_AreSweptWhenItArrives()
        {
            var service = NewService(new Vector3(0f, 0f, 1.5f), out var sink);
            service.RecordShooterInput(Shooter, Swing(21, true, false));
            service.RecordShooterInput(Shooter, Swing(22, false, true));
            service.RecordShooterInput(Shooter, Swing(23, false, true));
            service.SubmitFire(Submit(21, 23, 24, 19), out var result);
            Assert.That(result.SwingRegistered, Is.True);
            Assert.That(sink.Hits, Has.Count.EqualTo(1));
            Assert.That(service.SwingsActive, Is.EqualTo(0));

            // A wall between: the sweep stops at it.
            var wall = FakeLevel.Box(new Vector3(-2f, 0f, 0.6f), new Vector3(2f, 3f, 0.8f));
            var walled = NewService(new Vector3(0f, 0f, 1.5f), out var walledSink, new FakeLevel(wall));
            walled.RecordShooterInput(Shooter, Swing(21, true, false));
            walled.SubmitFire(Submit(21, 22, 22, 19), out _);
            walled.RecordShooterInput(Shooter, Swing(22, false, true));
            Assert.That(walledSink.Hits, Is.Empty);
        }

        // ------------------------------------------------------------------ damage (W9, W10)

        private static ShotHit Hit(int attacker, int victim, HitboxRegion region, int distanceCm = 1000, uint inputTick = 5,
            ShotKind kind = ShotKind.Bullet) => new ShotHit
        {
            AttackerId = attacker, AttackerClientId = attacker * 10, VictimId = victim, Region = region,
            DistanceCm = distanceCm, Kind = kind, InputTick = inputTick, WeaponIndex = 2,
        };

        private static DamageService NewDamage()
        {
            var damage = new DamageService();
            damage.Register(Shooter, 30);
            damage.Register(Target, 70);
            damage.Register(Other, 90);
            return damage;
        }

        [Test]
        public void Damage_RegionMultipliersAndFalloff()
        {
            var rifle = WeaponSettings.TestRifle; // 19 HP, head x2, legs x0.7, falloff 100% to 30 m, 70% at 100 m
            Assert.That(DamageModel.HitCentiHp(rifle, HitboxRegion.Torso, 1000), Is.EqualTo(1900));
            Assert.That(DamageModel.HitCentiHp(rifle, HitboxRegion.Head, 1000), Is.EqualTo(3800));
            Assert.That(DamageModel.HitCentiHp(rifle, HitboxRegion.Legs, 1000), Is.EqualTo(1330));
            Assert.That(DamageModel.FalloffPermille(rifle.Falloff, 6500), Is.EqualTo(850));
            Assert.That(DamageModel.HitCentiHp(rifle, HitboxRegion.Torso, 6500), Is.EqualTo(1615));

            var damage = NewDamage();
            var output = new RecordingOutput();
            damage.OnHit(Hit(Shooter, Target, HitboxRegion.Head), rifle);
            damage.OnHit(Hit(Shooter, Target, HitboxRegion.Torso, 6500, 6), rifle);
            Assert.That(damage.Pending, Is.EqualTo(2));
            damage.Flush(30, output);
            Assert.That(damage.Pending, Is.EqualTo(0));
            Assert.That(output.Damaged, Has.Count.EqualTo(2));
            Assert.That(output.Damaged[0].FinalCentiHp, Is.EqualTo(3800));
            Assert.That(output.Damaged[1].FinalCentiHp, Is.EqualTo(1615));
            Assert.That(output.Damaged[1].HealthAfterCentiHp, Is.EqualTo(10000 - 3800 - 1615));
            Assert.That(output.Damaged[0].VictimClientId, Is.EqualTo(70));
            Assert.That(damage.HealthCentiHp(Target), Is.EqualTo(10000 - 3800 - 1615));
            Assert.That(output.Deaths, Is.Empty);
        }

        [Test]
        public void Damage_SameTickTrade_BothDie()
        {
            var lethal = WeaponSettings.TestRifle;
            lethal.DamageCentiHp = 20000;
            var damage = NewDamage();
            var output = new RecordingOutput();
            damage.OnHit(Hit(Target, Shooter, HitboxRegion.Torso), lethal);
            damage.OnHit(Hit(Shooter, Target, HitboxRegion.Torso), lethal);
            damage.Flush(40, output);
            Assert.That(output.Deaths, Has.Count.EqualTo(2));
            Assert.That(output.Deaths[0].Trade && output.Deaths[1].Trade, Is.True);
            Assert.That(damage.Stats.TradeDeaths, Is.EqualTo(2));
            Assert.That(damage.IsAlive(Shooter) || damage.IsAlive(Target), Is.False);
            Assert.That(output.Deaths[0].ServerTick, Is.EqualTo(40u));
        }

        [Test]
        public void Damage_Overkill_IsDropped_InADeterministicOrder()
        {
            var lethal = WeaponSettings.TestRifle;
            lethal.DamageCentiHp = 20000;
            var damage = NewDamage();
            var output = new RecordingOutput();

            // Two attackers kill the same player in one tick, the higher id's hit arriving first: the lower attacker id
            // goes first (attacker, input tick, victim), whatever order the packets came in.
            damage.OnHit(Hit(Other, Target, HitboxRegion.Torso), lethal);
            damage.OnHit(Hit(Shooter, Target, HitboxRegion.Torso), lethal);
            damage.Flush(50, output);
            Assert.That(output.Deaths, Has.Count.EqualTo(1));
            Assert.That(output.Deaths[0].KillerId, Is.EqualTo(Shooter));
            Assert.That(output.Deaths[0].KillerClientId, Is.EqualTo(30));
            Assert.That(output.Deaths[0].Trade, Is.False);
            Assert.That(damage.Stats.HitsOnDead, Is.EqualTo(1));

            // A later hit on the dead player (a waiting request, a projectile) does nothing.
            damage.OnHit(Hit(Other, Target, HitboxRegion.Head, 1000, 9), lethal);
            damage.Flush(51, output);
            Assert.That(output.Damaged, Has.Count.EqualTo(1));
            Assert.That(damage.Stats.HitsOnDead, Is.EqualTo(2));

            // Unknown victims (load dummies) are counted and ignored.
            damage.OnHit(Hit(Shooter, 1234, HitboxRegion.Torso), lethal);
            damage.Flush(52, output);
            Assert.That(damage.Stats.HitsOnUnknown, Is.EqualTo(1));

            // Removed and registered again: full health.
            damage.Remove(Target);
            Assert.That(damage.IsRegistered(Target), Is.False);
            damage.Register(Target, 70);
            Assert.That(damage.HealthCentiHp(Target), Is.EqualTo(damage.MaxHealthCentiHp));
        }

        [Test]
        public void DeathEvent_CarriesTheLethalEntrysFields_AlsoForMergedPellets()
        {
            var lethal = WeaponSettings.TestRifle;
            lethal.DamageCentiHp = 20000;
            var feet = new Vector3(3f, 0f, 11f);

            // Pellets of one shot merge: the death names the best region and the nearest distance of that shot.
            var damage = NewDamage();
            var output = new RecordingOutput();
            var pellet = new ShotHit
            {
                AttackerId = Shooter, AttackerClientId = 30, VictimId = Target, Region = HitboxRegion.Torso,
                DistanceCm = 1200, Kind = ShotKind.Pellets, InputTick = 8, WeaponIndex = 4, AmmoKey = 1, VictimFeet = feet,
            };
            damage.OnHit(pellet, lethal);
            pellet.Region = HitboxRegion.Head;
            pellet.DistanceCm = 1100;
            damage.OnHit(pellet, lethal);
            damage.Flush(60, output);
            Assert.That(output.Deaths, Has.Count.EqualTo(1));
            var death = output.Deaths[0];
            Assert.That(death.VictimId, Is.EqualTo(Target));
            Assert.That(death.VictimClientId, Is.EqualTo(70));
            Assert.That(death.KillerId, Is.EqualTo(Shooter));
            Assert.That(death.KillerClientId, Is.EqualTo(30));
            Assert.That(death.WeaponIndex, Is.EqualTo(4));
            Assert.That(death.Region, Is.EqualTo(HitboxRegion.Head));
            Assert.That(death.DistanceCm, Is.EqualTo(1100));
            Assert.That(death.Position, Is.EqualTo(feet));
            Assert.That(death.ServerTick, Is.EqualTo(60u));
            Assert.That(death.Trade, Is.False);

            // Two attackers in one flush: the death carries the lethal hit's attacker, weapon, region, distance and pose,
            // not the first applied one's.
            damage = NewDamage();
            output = new RecordingOutput();
            damage.OnHit(new ShotHit
            {
                AttackerId = Shooter, AttackerClientId = 30, VictimId = Target, Region = HitboxRegion.Legs,
                DistanceCm = 3000, Kind = ShotKind.Bullet, InputTick = 5, WeaponIndex = 1, VictimFeet = Vector3.zero,
            }, WeaponSettings.TestRifle);
            damage.OnHit(new ShotHit
            {
                AttackerId = Other, AttackerClientId = 90, VictimId = Target, Region = HitboxRegion.Torso,
                DistanceCm = 750, Kind = ShotKind.Projectile, InputTick = 4, WeaponIndex = 6, VictimFeet = feet,
            }, lethal);
            damage.Flush(61, output);
            Assert.That(output.Damaged, Has.Count.EqualTo(2));
            Assert.That(output.Deaths, Has.Count.EqualTo(1));
            death = output.Deaths[0];
            Assert.That(death.KillerId, Is.EqualTo(Other));
            Assert.That(death.KillerClientId, Is.EqualTo(90));
            Assert.That(death.WeaponIndex, Is.EqualTo(6));
            Assert.That(death.Region, Is.EqualTo(HitboxRegion.Torso));
            Assert.That(death.DistanceCm, Is.EqualTo(750));
            Assert.That(death.Position, Is.EqualTo(feet));
            Assert.That(death.ServerTick, Is.EqualTo(61u));

            // ...and the kill feed line on the wire and back (KillEvent: ids u16, weapon u8, region u8, dm u16).
            var wire = KillFeed.ToWire(death);
            Assert.That(wire.KillerClientId, Is.EqualTo(90));
            Assert.That(wire.VictimClientId, Is.EqualTo(70));
            Assert.That(wire.WeaponIndex, Is.EqualTo(6));
            Assert.That(wire.Region, Is.EqualTo((byte)HitboxRegion.Torso));
            Assert.That(wire.DistanceDm, Is.EqualTo(75));
            var line = KillFeed.FromWire(wire);
            Assert.That(line.KillerClientId, Is.EqualTo(90));
            Assert.That(line.VictimClientId, Is.EqualTo(70));
            Assert.That(line.WeaponIndex, Is.EqualTo(6));
            Assert.That(line.Region, Is.EqualTo(HitboxRegion.Torso));
            Assert.That(line.DistanceMetres, Is.EqualTo(7.5f));

            // Unknown weapon and out-of-range ids.
            var unknown = KillFeed.ToWire(new DeathEvent { KillerClientId = -1, VictimClientId = 70000, WeaponIndex = -1 });
            Assert.That(unknown.KillerClientId, Is.Not.EqualTo(0), "an unknown killer is never client 0");
            Assert.That(unknown.VictimClientId, Is.EqualTo(ushort.MaxValue));
            Assert.That(unknown.WeaponIndex, Is.EqualTo(255));
            Assert.That(KillFeed.FromWire(unknown).WeaponIndex, Is.EqualTo(-1));
            Assert.That(KillFeed.FromWire(unknown).KillerClientId, Is.EqualTo(-1), "it stays unknown on the client");

            // Client ids never reach the reserved ids at the top (zombie, water, hunger, unknown).
            var huge = KillFeed.FromWire(KillFeed.ToWire(new DeathEvent { KillerClientId = 70000, VictimClientId = 1 }));
            Assert.That(huge.KillerClientId, Is.GreaterThanOrEqualTo(0));
        }

        [Test]
        public void KillFeed_RecipientsPerMode()
        {
            Assert.That(KillFeed.Sends(KillFeedMode.Global, 5, 1, 2), Is.True);
            Assert.That(KillFeed.Sends(KillFeedMode.InvolvedOnly, 5, 1, 2), Is.False);
            Assert.That(KillFeed.Sends(KillFeedMode.InvolvedOnly, 1, 1, 2), Is.True);
            Assert.That(KillFeed.Sends(KillFeedMode.InvolvedOnly, 2, 1, 2), Is.True);
            Assert.That(KillFeed.Sends(KillFeedMode.Off, 1, 1, 2), Is.False);
            Assert.That(KillFeed.DistanceDm(1234), Is.EqualTo(123));
            Assert.That(CombatRulesSettings.Default.KillFeedMode, Is.EqualTo(KillFeedMode.Global));
        }

        [Test]
        public void NetServices_CreatesTheDamageService_AndWiresItAsTheResultSink()
        {
            Assert.That(NetServices.Damage, Is.InstanceOf<DamageService>());
            Assert.That(NetServices.HitValidation.ResultSink, Is.SameAs(NetServices.Damage));
        }
    }
}
