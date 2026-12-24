using System;
using Game.Net;
using Game.Net.Combat;
using NUnit.Framework;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// The pure weapon models besides the step (ADR 005 W4-W9, W16): fire credit, recoil pattern, spread cone and seeds,
    /// damage (falloff, regions, armor), projectile flight and the TTK maths. Everything is integer, so the numbers are
    /// exact on every platform; these tests pin them.
    /// </summary>
    public sealed class WeaponModelTests
    {
        // ------------------------------------------------------------------ units and credit

        [Test]
        public void Units_RoundMillisecondsToTicks_AndBack()
        {
            Assert.That(CombatUnits.MsToTicks(2200), Is.EqualTo(66));
            Assert.That(CombatUnits.MsToTicks(250), Is.EqualTo(8), "7.5 ticks round up");
            Assert.That(CombatUnits.MsToTicks(150), Is.EqualTo(5));
            Assert.That(CombatUnits.MsToTicks(16), Is.EqualTo(0));
            Assert.That(CombatUnits.MsToTicks(17), Is.EqualTo(1));
            Assert.That(CombatUnits.MsToTicks(CombatUnits.MaxPhaseMs), Is.EqualTo(255));
            Assert.That(CombatUnits.MsToTicks(CombatUnits.MaxPhaseMs + 1), Is.EqualTo(256), "the wire limit is exact");
            Assert.That(CombatUnits.TicksToMs(13), Is.EqualTo(433));
            Assert.That(CombatUnits.MulPermille(1900, 914), Is.EqualTo(1737));
            Assert.That(CombatUnits.MulPermille(-1001, 500), Is.EqualTo(-501), "half away from zero");
        }

        [Test]
        public void FireTiming_GrowsCredit_CappedByTriggerState()
        {
            Assert.That(FireTiming.Grow(1800, 700, held: false), Is.EqualTo(1800), "trigger up: never more than one shot banked");
            Assert.That(FireTiming.Grow(1800, 700, held: true), Is.EqualTo(2500));
            Assert.That(FireTiming.Grow(2500, 700, held: true), Is.EqualTo(2500));
            Assert.That(FireTiming.Grow(100, 700, held: false), Is.EqualTo(800));
            Assert.That(FireTiming.Grow(0, 5000, held: true), Is.EqualTo(1800), "rate capped at one shot per tick");
            Assert.That(FireTiming.Advance(2500, 700, held: true, spent: false), Is.EqualTo(1800), "blocked: back to rest");
            Assert.That(FireTiming.Advance(700, 700, held: true, spent: false), Is.EqualTo(1400));
            Assert.That(FireTiming.Advance(300, 700, held: true, spent: true), Is.EqualTo(1000));
            Assert.That(FireTiming.CanShoot(1799), Is.False);
            Assert.That(FireTiming.CanShoot(1800), Is.True);
            Assert.That(FireTiming.ShotTick(5, 700), Is.EqualTo(13));
            Assert.That(FireTiming.ShotTick(700, 700), Is.EqualTo(1800));
        }

        // ------------------------------------------------------------------ recoil

        [Test]
        public void Recoil_FollowsThePattern_AndLoopsFromTheLoopStart()
        {
            var rifle = WeaponSettings.TestRifle; // (450,0) (450,100) (300,-150), loop from 1
            var indices = new int[7];
            for (var i = 0; i < indices.Length; i++)
            {
                indices[i] = RecoilModel.KickIndex(rifle, i);
            }

            Assert.That(indices, Is.EqualTo(new[] { 0, 1, 2, 1, 2, 1, 2 }));

            RecoilModel.Offset(rifle, 0, false, out var p0, out var y0);
            Assert.That((p0, y0), Is.EqualTo((0, 0)), "the first shot goes where the crosshair is");
            RecoilModel.Offset(rifle, 1, false, out var p1, out var y1);
            Assert.That((p1, y1), Is.EqualTo((450, 0)));
            RecoilModel.Offset(rifle, 5, false, out var p5, out var y5);
            Assert.That((p5, y5), Is.EqualTo((1950, -100)));
            RecoilModel.Offset(rifle, 5, true, out var a5, out var ay5);
            Assert.That((a5, ay5), Is.EqualTo((1365, -70)), "ADS 700 permille");
        }

        [Test]
        public void Recoil_WithoutAPattern_IsZero_AndTurnsTheLookUp()
        {
            var settings = WeaponSettings.TestRifle;
            settings.RecoilPattern = Array.Empty<RecoilKick>();
            RecoilModel.Offset(settings, 10, false, out var p, out var y);
            Assert.That((p, y), Is.EqualTo((0, 0)));

            RecoilModel.ApplyToLook(10f, 5f, 2000, -500, out var yaw, out var pitch);
            Assert.That(yaw, Is.EqualTo(9.5f));
            Assert.That(pitch, Is.EqualTo(3f), "upward recoil lowers the pitch value (positive down)");
        }

        // ------------------------------------------------------------------ spread

        [Test]
        public void SpreadCone_AddsMovementAndBloom_AndScalesForCrouch()
        {
            var rifle = WeaponSettings.TestRifle;
            Assert.That(SpreadModel.ConeMillideg(rifle, 0, false, false, 0), Is.EqualTo(3000));
            Assert.That(SpreadModel.ConeMillideg(rifle, 0, true, false, 0), Is.EqualTo(250));
            Assert.That(SpreadModel.ConeMillideg(rifle, 0, false, false, 450), Is.EqualTo(3000 + 2502), "4.5 m/s");
            Assert.That(SpreadModel.ConeMillideg(rifle, 5, false, false, 0), Is.EqualTo(3750));
            Assert.That(SpreadModel.ConeMillideg(rifle, 20, false, false, 0), Is.EqualTo(4500), "bloom capped at 1500");
            Assert.That(SpreadModel.ConeMillideg(rifle, 0, false, true, 0), Is.EqualTo(2400), "crouch 800 permille");
        }

        [Test]
        public void SampleDisc_IsDeterministic_InsideTheDisc_AndRoughlyUniform()
        {
            var inner = 0;
            long sumX = 0, sumY = 0;
            const int n = 20000;
            for (var i = 0; i < n; i++)
            {
                SpreadModel.SampleDisc(12345u, i, out var x, out var y);
                SpreadModel.SampleDisc(12345u, i, out var x2, out var y2);
                Assert.That((x2, y2), Is.EqualTo((x, y)));
                Assert.That(x * x + y * y, Is.LessThanOrEqualTo(1000 * 1000));
                inner += x * x + y * y <= 500000 ? 1 : 0; // radius 707: half the area
                sumX += x;
                sumY += y;
            }

            Assert.That(inner, Is.InRange(n * 47 / 100, n * 53 / 100));
            Assert.That(Math.Abs(sumX / n), Is.LessThan(15));
            Assert.That(Math.Abs(sumY / n), Is.LessThan(15));

            SpreadModel.SampleDisc(1u, 0, out var ax, out var ay);
            SpreadModel.SampleDisc(2u, 0, out var bx, out var by);
            Assert.That((ax, ay), Is.Not.EqualTo((bx, by)), "the seed matters");
        }

        [Test]
        public void PelletOffsets_FollowTheAuthoredPattern_JitterFromTheSecretSeedInHybridMode()
        {
            var shotgun = WeaponSettings.TestRifle;
            shotgun.PelletCount = 3;
            shotgun.PelletPattern = new[] { new PelletOffset(0, 0), new PelletOffset(700, 0), new PelletOffset(0, -700) };
            shotgun.PelletJitterPermille = 0;
            var shared = SpreadModel.SharedSeed(7, 1000u);
            var secret = SpreadModel.SecretSeed(0xDEADBEEF, 7, 1000u);
            Assert.That(secret, Is.Not.EqualTo(shared));

            SpreadModel.PelletOffset(shotgun, 5000, 1, shared, secret, SpreadSeedMode.Hybrid, out var p1, out var y1);
            Assert.That((p1, y1), Is.EqualTo((0, 3500)), "no jitter: exactly the pattern x the cone");
            SpreadModel.PelletOffset(shotgun, 5000, 2, shared, secret, SpreadSeedMode.Hybrid, out var p2, out var y2);
            Assert.That((p2, y2), Is.EqualTo((-3500, 0)));

            shotgun.PelletJitterPermille = 250;
            SpreadModel.PelletOffset(shotgun, 5000, 1, shared, secret, SpreadSeedMode.Hybrid, out var hp, out var hy);
            SpreadModel.PelletOffset(shotgun, 5000, 1, shared, secret ^ 1u, SpreadSeedMode.Hybrid, out var hp2, out var hy2);
            Assert.That((hp, hy), Is.Not.EqualTo((hp2, hy2)), "hybrid: the jitter comes from the secret");
            Assert.That(Math.Abs(hy - 3500), Is.LessThanOrEqualTo(1250), "jitter within 250 permille of the cone");
            SpreadModel.PelletOffset(shotgun, 5000, 1, shared, secret, SpreadSeedMode.Shared, out var sp, out var sy);
            SpreadModel.PelletOffset(shotgun, 5000, 1, shared, secret ^ 1u, SpreadSeedMode.Shared, out var sp2, out var sy2);
            Assert.That((sp, sy), Is.EqualTo((sp2, sy2)), "shared: the client can predict every pellet");
        }

        [Test]
        public void BulletOffset_StaysInsideTheCone()
        {
            var rifle = WeaponSettings.TestRifle;
            for (uint tick = 0; tick < 2000; tick++)
            {
                var secret = SpreadModel.SecretSeed(99u, 3, tick);
                SpreadModel.PelletOffset(rifle, 3000, 0, 0u, secret, SpreadSeedMode.Hybrid, out var p, out var y);
                Assert.That((long)p * p + (long)y * y, Is.LessThanOrEqualTo(3001L * 3001L));
            }
        }

        // ------------------------------------------------------------------ damage

        [Test]
        public void Falloff_IsFlatOutside_AndLinearBetweenKeys()
        {
            var keys = WeaponSettings.TestRifle.Falloff; // (3000, 1000) (10000, 700)
            Assert.That(DamageModel.FalloffPermille(keys, 0), Is.EqualTo(1000));
            Assert.That(DamageModel.FalloffPermille(keys, 3000), Is.EqualTo(1000));
            Assert.That(DamageModel.FalloffPermille(keys, 5000), Is.EqualTo(914));
            Assert.That(DamageModel.FalloffPermille(keys, 6500), Is.EqualTo(850));
            Assert.That(DamageModel.FalloffPermille(keys, 10000), Is.EqualTo(700));
            Assert.That(DamageModel.FalloffPermille(keys, 50000), Is.EqualTo(700));
            Assert.That(DamageModel.FalloffPermille(null, 50000), Is.EqualTo(1000));
        }

        [Test]
        public void HitDamage_AppliesFalloffRegionAmmoAndArmor_InCentiHp()
        {
            var rifle = WeaponSettings.TestRifle;
            Assert.That(DamageModel.HitCentiHp(rifle, HitboxRegion.Torso, 1000), Is.EqualTo(1900));
            Assert.That(DamageModel.HitCentiHp(rifle, HitboxRegion.Head, 1000), Is.EqualTo(3800));
            Assert.That(DamageModel.HitCentiHp(rifle, HitboxRegion.Legs, 1000), Is.EqualTo(1330));
            Assert.That(DamageModel.HitCentiHp(rifle, HitboxRegion.None, 1000), Is.EqualTo(0));
            Assert.That(DamageModel.HitCentiHp(rifle, HitboxRegion.Torso, 5000), Is.EqualTo(1737));
            rifle.AmmoDamagePermille = 1100;
            Assert.That(DamageModel.HitCentiHp(rifle, HitboxRegion.Torso, 1000), Is.EqualTo(2090));
            rifle.AmmoDamagePermille = 1000;
            rifle.ArmorPenetrationPermille = 300;
            Assert.That(DamageModel.ArmorFactorPermille(400, 300), Is.EqualTo(720));
            Assert.That(DamageModel.HitCentiHp(rifle, HitboxRegion.Torso, 1000, armorPermille: 400), Is.EqualTo(1368));
            Assert.That(DamageModel.HitsToKill(10000, 1900), Is.EqualTo(6));
            Assert.That(DamageModel.HitsToKill(10000, 2500), Is.EqualTo(4), "exactly 100 HP in 4 hits");
            Assert.That(DamageModel.HitsToKill(10000, 0), Is.EqualTo(int.MaxValue));
        }

        // ------------------------------------------------------------------ projectile

        private static WeaponSettings Sniper()
        {
            var s = WeaponSettings.TestRifle;
            s.Class = WeaponClass.Sniper;
            s.Projectile = true;
            s.MuzzleVelocityCmPerS = 45000;
            s.GravityPermille = 1000;
            s.ZeroDistanceCm = 5000;
            s.MaxFlightTicks = 30;
            return s;
        }

        [Test]
        public void Projectile_RisesToTheZero_ThenDrops()
        {
            var sniper = Sniper();
            Assert.That(ProjectileModel.GravityCmPerS2(sniper), Is.EqualTo(981));
            Assert.That(ProjectileModel.ZeroRiseCmPerS(sniper), Is.EqualTo(55), "981 x 50 m / (2 x 450 m/s), rounded");
            Assert.That(ProjectileModel.RiseAtDistanceUm(sniper, 0), Is.EqualTo(0));
            Assert.That(Math.Abs(ProjectileModel.RiseAtDistanceUm(sniper, 5000)), Is.LessThan(1000), "zeroed within 1 mm at 50 m");
            Assert.That(ProjectileModel.RiseAtDistanceUm(sniper, 2500), Is.GreaterThan(0));
            Assert.That(ProjectileModel.RiseAtDistanceUm(sniper, 40000), Is.EqualTo(-3386666), "3.39 m drop at 400 m");
            Assert.That(ProjectileModel.TicksToReach(sniper, 40000), Is.EqualTo(27));
            Assert.That(ProjectileModel.TicksToReach(sniper, 45000), Is.EqualTo(30), "1 s of flight covers 450 m");
        }

        [Test]
        public void ProjectileTicks_MatchTheDropCurve()
        {
            var sniper = Sniper();
            for (var k = 0; k <= 30; k += 3)
            {
                ProjectileModel.PositionAtTick(sniper, k, out var forward, out var rise);
                Assert.That(forward, Is.EqualTo(45000L * k * ProjectileModel.MicrometresPerCm / 30));
                var curve = ProjectileModel.RiseAtDistanceUm(sniper, (int)(forward / ProjectileModel.MicrometresPerCm));
                Assert.That(Math.Abs(rise - curve), Is.LessThanOrEqualTo(1), $"tick {k}");
            }

            ProjectileModel.PositionAtTick(sniper, 30, out _, out var rise30);
            Assert.That(rise30, Is.EqualTo(-4355000), "w - g/2 after 1 s: -435.5 cm");
        }

        // ------------------------------------------------------------------ TTK

        [Test]
        public void Ttk_CountsShotsAndTicks_LikeTheGameFires()
        {
            var rifle = WeaponSettings.TestRifle;
            Assert.That(TtkModel.ShotsToKill(rifle, 10000, HitboxRegion.Torso, 1000), Is.EqualTo(6));
            Assert.That(TtkModel.ShotsToKill(rifle, 10000, HitboxRegion.Head, 1000), Is.EqualTo(3));
            Assert.That(TtkModel.ShotsToKill(rifle, 10000, HitboxRegion.Torso, 20000), Is.EqualTo(8));

            Assert.That(TtkModel.TicksForShots(rifle, FireMode.Auto, 6), Is.EqualTo(13));
            Assert.That(TtkModel.TtkMs(rifle, FireMode.Auto, 10000, HitboxRegion.Torso, 1000), Is.EqualTo(433));
            Assert.That(TtkModel.ContinuousMs(6, 700), Is.EqualTo(429), "the ADR table's formula");
            Assert.That(TtkModel.TtkMs(rifle, FireMode.Semi, 10000, HitboxRegion.Torso, 1000), Is.EqualTo(500), "semi at 600");
            Assert.That(TtkModel.TicksForShots(rifle, FireMode.Burst, 6), Is.EqualTo(16), "0 2 4 | 8 tick cooldown | 12 14 16");
            Assert.That(TtkModel.MinTtkMs(rifle, 10000, HitboxRegion.Torso, 1000), Is.EqualTo(433));
            Assert.That(TtkModel.TtkMs(rifle, FireMode.Auto, 10000, HitboxRegion.Head, 1000), Is.EqualTo(200));
            Assert.That(TtkModel.TicksForShots(rifle, FireMode.Auto, 1), Is.EqualTo(0));
            Assert.That(TtkModel.TicksForShots(rifle, FireMode.Auto, 31), Is.EqualTo(TtkModel.Unreachable), "more than a magazine");

            var semiOnly = rifle;
            semiOnly.FireModes = FireModeFlags.Semi;
            semiOnly.DefaultFireMode = FireMode.Semi;
            Assert.That(TtkModel.TicksForShots(semiOnly, FireMode.Auto, 2), Is.EqualTo(TtkModel.Unreachable));
        }

        [Test]
        public void Ttk_OfPelletWeapons_UsesTheHitFraction()
        {
            var shotgun = WeaponSettings.TestRifle;
            shotgun.PelletCount = 9;
            shotgun.DamageCentiHp = 1200;
            shotgun.FireModes = FireModeFlags.Semi;
            shotgun.DefaultFireMode = FireMode.Semi;
            shotgun.Rpm = 70;
            shotgun.SemiRpm = 70;
            shotgun.Falloff = new[] { new FalloffKey(800, 1000), new FalloffKey(3500, 200) };
            Assert.That(TtkModel.ShotCentiHp(shotgun, HitboxRegion.Torso, 500), Is.EqualTo(10800), "all 9 pellets");
            Assert.That(TtkModel.ShotsToKill(shotgun, 10000, HitboxRegion.Torso, 500), Is.EqualTo(1));
            Assert.That(TtkModel.ShotsToKill(shotgun, 10000, HitboxRegion.Torso, 1000, pelletHitPermille: 750), Is.EqualTo(2));
            Assert.That(TtkModel.TtkMs(shotgun, FireMode.Semi, 10000, HitboxRegion.Torso, 1000, 750), Is.EqualTo(867),
                "26 ticks at 70 RPM");
        }

        [Test]
        public void PelletShare_ComesFromTheSpread()
        {
            var shotgun = default(WeaponSettings);
            shotgun.PelletCount = 1;
            Assert.That(PelletModel.HitPermille(shotgun, 5000), Is.EqualTo(1000), "a single bullet");
            shotgun.PelletCount = 9;
            shotgun.PelletJitterPermille = 1000;
            shotgun.SpreadAdsMillideg = 3000;
            var before = 1000;
            foreach (var distance in new[] { 0, 300, 500, 1000, 1500, 2500, 5000 })
            {
                var share = PelletModel.HitPermille(shotgun, distance);
                Assert.That(share, Is.LessThanOrEqualTo(before), $"{distance} cm");
                Assert.That(PelletModel.HitPermille(shotgun, distance), Is.EqualTo(share), "the same answer every time");
                before = share;
            }

            Assert.That(before, Is.LessThan(100));
            var wide = shotgun;
            wide.SpreadAdsMillideg = 6000;
            Assert.That(PelletModel.HitPermille(wide, 1000), Is.LessThan(PelletModel.HitPermille(shotgun, 1000)));
            var narrow = shotgun;
            narrow.PelletPattern = new PelletOffset[9]; // every pellet in the middle
            narrow.PelletJitterPermille = 0;
            Assert.That(PelletModel.HitPermille(narrow, 5000), Is.EqualTo(1000), "what is remembered is told apart by the pattern");
            narrow.PelletJitterPermille = 1000;
            Assert.That(PelletModel.HitPermille(narrow, 5000), Is.LessThan(1000), "and by the jitter");
            wide.SpreadAdsMillideg = 0;
            Assert.That(PelletModel.HitPermille(wide, 5000), Is.EqualTo(1000), "no spread");
        }

        [Test]
        public void MeleeTtk_CountsSwingStarts()
        {
            var axe = WeaponSettings.TestRifle;
            axe.Class = WeaponClass.Melee;
            axe.FireModes = FireModeFlags.Semi;
            axe.DefaultFireMode = FireMode.Semi;
            axe.Rpm = 80;
            axe.SemiRpm = 80;
            axe.MagazineSize = 0;
            axe.DamageCentiHp = 4500;
            axe.WindupTicks = 8;
            axe.ActiveTicks = 5;
            axe.RecoveryTicks = 11;
            // 3 hits: swings at 0, then every 1800/80 = 22.5 ticks but never before the 24-tick swing is over.
            Assert.That(TtkModel.ShotsToKill(axe, 10000, HitboxRegion.Torso, 100), Is.EqualTo(3));
            Assert.That(TtkModel.TicksForShots(axe, FireMode.Semi, 3), Is.EqualTo(48));
        }
    }
}
