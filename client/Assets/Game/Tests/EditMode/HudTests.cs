using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using Game.UI;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// ADR 005 round 2 step 6: the HUD's pure logic (kill feed ring, damage direction maths and the indicator pool, hit
    /// marker variants, the class reticle's gap from the spread cone, texts). The canvas itself needs play mode.
    /// </summary>
    public class HudTests
    {
        private static KillFeedLine Line(int killer, int victim) =>
            new KillFeedLine { KillerClientId = killer, VictimClientId = victim, WeaponIndex = 0, DistanceMetres = 10f };

        // ---- kill feed ring ----

        [Test]
        public void KillFeed_KeepsTheNewestFiveNewestFirst()
        {
            var feed = new KillFeedRing();
            Assert.That(feed.Capacity, Is.EqualTo(5));
            for (var i = 1; i <= 7; i++)
            {
                feed.Add(Line(i, 100 + i), i);
            }

            Assert.That(feed.Count, Is.EqualTo(5));
            for (var i = 0; i < 5; i++)
            {
                Assert.That(feed.Get(i).KillerClientId, Is.EqualTo(7 - i), $"line {i}");
                Assert.That(feed.AddedAt(i), Is.EqualTo(7f - i));
            }

            Assert.Throws<System.ArgumentOutOfRangeException>(() => feed.Get(5));
        }

        [Test]
        public void KillFeed_ExpiresOldestFirstAndBumpsTheVersion()
        {
            var feed = new KillFeedRing();
            feed.Add(Line(1, 2), 0f);
            feed.Add(Line(3, 4), 2f);
            feed.Add(Line(5, 6), 4f);
            var version = feed.Version;

            Assert.That(feed.Expire(5.9f, 6f), Is.False);
            Assert.That(feed.Version, Is.EqualTo(version));
            Assert.That(feed.Expire(6f, 6f), Is.True);
            Assert.That(feed.Count, Is.EqualTo(2));
            Assert.That(feed.Get(1).KillerClientId, Is.EqualTo(3), "the oldest left is the second line");
            Assert.That(feed.Version, Is.Not.EqualTo(version));

            feed.Expire(100f, 6f);
            Assert.That(feed.Count, Is.EqualTo(0));
            feed.Add(Line(7, 8), 101f);
            Assert.That(feed.Count, Is.EqualTo(1));
            Assert.That(feed.Get(0).KillerClientId, Is.EqualTo(7));
        }

        [Test]
        public void KillFeed_WrapsAfterManyLinesAndClears()
        {
            var feed = new KillFeedRing(3);
            for (var i = 0; i < 100; i++)
            {
                feed.Add(Line(i, i + 1), i);
            }

            Assert.That(feed.Get(0).KillerClientId, Is.EqualTo(99));
            Assert.That(feed.Get(2).KillerClientId, Is.EqualTo(97));
            feed.Clear();
            Assert.That(feed.Count, Is.EqualTo(0));
            feed.Add(Line(5, 6), 0f);
            Assert.That(feed.Get(0).KillerClientId, Is.EqualTo(5));
        }

        [Test]
        public void KillFeed_KeepsWhatALineSaid()
        {
            var feed = new KillFeedRing(2);
            feed.Add(Line(1, 2), 0f, "a");
            feed.Add(Line(3, 4), 1f, "b");
            feed.Add(Line(5, 6), 2f, "c");
            Assert.That(feed.TextOf(0), Is.EqualTo("c"));
            Assert.That(feed.TextOf(1), Is.EqualTo("b"));
            feed.Add(Line(7, 8), 3f);
            Assert.That(feed.TextOf(0), Is.Empty, "not the text of the line that was there before");
        }

        // ---- damage direction ----

        [TestCase(0f, 0f, 0f)] // from straight ahead: top of the screen
        [TestCase(90f, 0f, 90f)] // from the right
        [TestCase(-90f, 0f, -90f)] // from the left
        [TestCase(10f, 350f, 20f)] // across 0/360
        [TestCase(270f, 90f, 180f)] // from behind
        [TestCase(45f, 90f, -45f)] // camera turned right: the source moves left on screen
        public void DamageDirection_ScreenAngleIsRelativeToTheCamera(float fromYaw, float cameraYaw, float expected)
        {
            var angle = HudMath.ScreenAngle(fromYaw, cameraYaw);
            Assert.That(Mathf.Abs(Mathf.DeltaAngle(angle, expected)), Is.LessThan(1e-3f));
            Assert.That(angle, Is.InRange(-180f, 180f));
        }

        [Test]
        public void DamageDirection_PositionAndRotationPointTheSameWay()
        {
            var up = HudMath.IndicatorPosition(0f, 100f);
            Assert.That(up.x, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(up.y, Is.EqualTo(100f).Within(1e-4f));
            var right = HudMath.IndicatorPosition(90f, 100f);
            Assert.That(right.x, Is.EqualTo(100f).Within(1e-3f));
            Assert.That(right.y, Is.EqualTo(0f).Within(1e-3f));

            // An element drawn at the top, rotated by the UGUI z rotation, ends where IndicatorPosition puts it.
            foreach (var angle in new[] { -135f, -90f, -30f, 0f, 45f, 90f, 180f })
            {
                var rotated = Quaternion.Euler(0f, 0f, HudMath.IndicatorRotationZ(angle)) * new Vector3(0f, 100f, 0f);
                var expected = HudMath.IndicatorPosition(angle, 100f);
                Assert.That(rotated.x, Is.EqualTo(expected.x).Within(1e-3f), $"angle {angle}");
                Assert.That(rotated.y, Is.EqualTo(expected.y).Within(1e-3f), $"angle {angle}");
            }
        }

        [Test]
        public void DamageIndicators_MergeNearbyDirectionsReuseTheOldestAndExpire()
        {
            var set = new DamageIndicatorSet();
            Assert.That(set.Capacity, Is.EqualTo(4));
            var a = set.Add(10f, 0f);
            Assert.That(set.Add(350f, 0.1f), Is.EqualTo(a), "20 degrees apart across 0/360: the same indicator");
            Assert.That(set.Yaw(a), Is.EqualTo(350f));
            Assert.That(set.AddedAt(a), Is.EqualTo(0.1f));

            var b = set.Add(90f, 0.2f);
            var c = set.Add(180f, 0.3f);
            var d = set.Add(270f, 0.4f);
            Assert.That(new[] { a, b, c, d }, Is.Unique);
            var e = set.Add(135f, 0.5f);
            Assert.That(e, Is.EqualTo(a), "all busy: the oldest is reused");

            set.Expire(1.69f, 1.5f);
            Assert.That(set.IsActive(b), Is.True);
            set.Expire(1.75f, 1.5f);
            Assert.That(set.IsActive(b), Is.False);
            Assert.That(set.IsActive(e), Is.True);
            set.Clear();
            Assert.That(set.IsActive(e), Is.False);
        }

        [Test]
        public void FadeOut_HoldsThenFades()
        {
            Assert.That(HudMath.FadeOut(0f, 6f, 1f), Is.EqualTo(1f));
            Assert.That(HudMath.FadeOut(5f, 6f, 1f), Is.EqualTo(1f));
            Assert.That(HudMath.FadeOut(5.5f, 6f, 1f), Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(HudMath.FadeOut(6f, 6f, 1f), Is.EqualTo(0f));
            Assert.That(HudMath.FadeOut(-1f, 6f, 1f), Is.EqualTo(1f));
        }

        // ---- hit marker ----

        [Test]
        public void HitMarker_VariantsAndNoDowngradeWhileShowing()
        {
            var body = new HitConfirmInfo { Region = HitboxRegion.Torso };
            var head = new HitConfirmInfo { Region = HitboxRegion.Head };
            var kill = new HitConfirmInfo { Region = HitboxRegion.Legs, Killed = true };
            Assert.That(HitMarkerState.Classify(body), Is.EqualTo(HitMarkerKind.Body));
            Assert.That(HitMarkerState.Classify(head), Is.EqualTo(HitMarkerKind.Head));
            Assert.That(HitMarkerState.Classify(kill), Is.EqualTo(HitMarkerKind.Kill));

            var marker = default(HitMarkerState);
            Assert.That(marker.Alpha(0f), Is.EqualTo(0f));
            marker.Trigger(head, 1f);
            Assert.That(marker.Kind, Is.EqualTo(HitMarkerKind.Head));
            Assert.That(marker.Alpha(1f), Is.EqualTo(1f));
            marker.Trigger(body, 1.1f);
            Assert.That(marker.Kind, Is.EqualTo(HitMarkerKind.Head), "a body hit does not downgrade a showing head marker");
            Assert.That(marker.Alpha(1.1f), Is.EqualTo(1f), "but refreshes it");
            marker.Trigger(kill, 1.2f);
            Assert.That(marker.Kind, Is.EqualTo(HitMarkerKind.Kill));
            Assert.That(marker.Alpha(1.2f + HitMarkerState.KillSeconds * 0.5f), Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(marker.Alpha(1.2f + HitMarkerState.KillSeconds), Is.EqualTo(0f).Within(1e-4f));

            marker.Trigger(body, 5f);
            Assert.That(marker.Kind, Is.EqualTo(HitMarkerKind.Body), "after the kill marker faded a body hit is a body marker");
            Assert.That(marker.Alpha(5f + HitMarkerState.HitSeconds), Is.EqualTo(0f).Within(1e-4f));
        }

        [Test]
        public void HitMarker_OnlyABodyHitIsWhite()
        {
            Assert.That(HitMarkerState.ColourOf(HitMarkerKind.Body), Is.EqualTo(Color.white));
            Assert.That(HitMarkerState.ColourOf(HitMarkerKind.Head), Is.EqualTo(new Color(1f, 0.25f, 0.2f, 1f)));
            Assert.That(HitMarkerState.ColourOf(HitMarkerKind.Kill), Is.EqualTo(HitMarkerState.ColourOf(HitMarkerKind.Head)));
        }

        // ---- class reticle ----

        [Test]
        public void Reticle_GapIsTheConeProjectedThroughTheFieldOfView()
        {
            // A cone of half the vertical field of view reaches the top of the screen.
            Assert.That(ReticleMath.GapUnits(30000, 60f, 540f, 0f, 10000f), Is.EqualTo(540f).Within(0.01f));
            // 1 degree at 60 degrees FOV: tan(1)/tan(30) x 540.
            var expected = Mathf.Tan(Mathf.Deg2Rad) / Mathf.Tan(30f * Mathf.Deg2Rad) * 540f;
            Assert.That(ReticleMath.GapUnits(1000, 60f, 540f, 0f, 10000f), Is.EqualTo(expected).Within(0.01f));
            // Zooming in (ADS FOV) widens the same cone on screen.
            Assert.That(ReticleMath.GapUnits(1000, 40f, 540f, 0f, 10000f),
                Is.GreaterThan(ReticleMath.GapUnits(1000, 60f, 540f, 0f, 10000f)));
            // Clamped to the shape's range; no cone = the minimum.
            Assert.That(ReticleMath.GapUnits(0, 60f, 540f, 5f, 200f), Is.EqualTo(5f));
            Assert.That(ReticleMath.GapUnits(80000, 60f, 540f, 5f, 200f), Is.EqualTo(200f));
            Assert.That(ReticleMath.GapUnits(-5, 60f, 540f, 5f, 200f), Is.EqualTo(5f));
        }

        [Test]
        public void Reticle_WidensWithBloomAndShrinksWhenAimingOrCrouched()
        {
            var rifle = WeaponSettings.TestRifle;
            rifle.BloomPerShotMillideg = Mathf.Max(rifle.BloomPerShotMillideg, 200);
            rifle.BloomMaxMillideg = Mathf.Max(rifle.BloomMaxMillideg, 2000);
            var shape = ReticleMath.ShapeFor(true, rifle.Class);

            float Gap(int spray, bool aiming, bool crouched, int speed) => ReticleMath.GapUnits(
                SpreadModel.ConeMillideg(rifle, spray, aiming, crouched, speed), 60f, ReticleMath.HalfCanvasHeight,
                shape.MinGap, 10000f);

            Assert.That(Gap(5, false, false, 0), Is.GreaterThan(Gap(0, false, false, 0)), "bloom");
            Assert.That(Gap(0, false, false, 450), Is.GreaterThanOrEqualTo(Gap(0, false, false, 0)), "moving");
            if (rifle.SpreadAdsMillideg < rifle.SpreadHipMillideg)
            {
                Assert.That(Gap(0, true, false, 0), Is.LessThan(Gap(0, false, false, 0)), "aiming");
            }

            if (rifle.CrouchSpreadPermille < 1000 && rifle.SpreadHipMillideg > 0)
            {
                Assert.That(Gap(0, false, true, 0), Is.LessThan(Gap(0, false, false, 0)), "crouched");
            }
        }

        [Test]
        public void Reticle_ShapePerClass()
        {
            var rifle = ReticleMath.ShapeFor(true, WeaponClass.AssaultRifle);
            Assert.That(rifle.Up && rifle.Down && rifle.Left && rifle.Right, Is.True);
            Assert.That(rifle.RingDots, Is.EqualTo(0));

            var pistol = ReticleMath.ShapeFor(true, WeaponClass.Pistol);
            Assert.That(pistol.Up, Is.False);
            Assert.That(pistol.Down && pistol.Left && pistol.Right, Is.True);

            var shotgun = ReticleMath.ShapeFor(true, WeaponClass.Shotgun);
            Assert.That(shotgun.RingDots, Is.EqualTo(8));
            Assert.That(shotgun.Up || shotgun.Down || shotgun.Left || shotgun.Right, Is.False);

            var sniper = ReticleMath.ShapeFor(true, WeaponClass.Sniper);
            Assert.That(sniper.TickThickness, Is.LessThan(rifle.TickThickness));
            Assert.That(sniper.TickLength, Is.GreaterThan(rifle.TickLength));

            var melee = ReticleMath.ShapeFor(true, WeaponClass.Melee);
            Assert.That(melee.MaxGap, Is.EqualTo(melee.MinGap), "melee: a fixed mark, no spread");

            var unarmed = ReticleMath.ShapeFor(false, WeaponClass.AssaultRifle);
            Assert.That(unarmed.CentreDot, Is.True);
            Assert.That(unarmed.Up || unarmed.RingDots > 0, Is.False);

            foreach (WeaponClass c in System.Enum.GetValues(typeof(WeaponClass)))
            {
                var s = ReticleMath.ShapeFor(true, c);
                Assert.That(s.MaxGap, Is.GreaterThanOrEqualTo(s.MinGap), c.ToString());
                Assert.That(s.CentreDot, Is.True, c.ToString());
            }
        }

        [Test]
        public void Reticle_RingDotsSitOnTheGap()
        {
            for (var i = 0; i < 8; i++)
            {
                Assert.That(ReticleMath.RingDot(i, 8, 30f).magnitude, Is.EqualTo(30f).Within(1e-3f));
            }

            Assert.That(ReticleMath.RingDot(0, 8, 30f).y, Is.EqualTo(30f).Within(1e-4f), "the first dot at the top");
            Assert.That(ReticleMath.RingDot(2, 8, 30f).x, Is.EqualTo(30f).Within(1e-3f), "a quarter turn: right");
        }

        // ---- health and texts ----

        [Test]
        public void Health_FractionAndDisplay()
        {
            Assert.That(HudMath.HealthFraction(10000, 10000), Is.EqualTo(1f));
            Assert.That(HudMath.HealthFraction(2500, 10000), Is.EqualTo(0.25f));
            Assert.That(HudMath.HealthFraction(-1, 10000), Is.EqualTo(0f), "unknown");
            Assert.That(HudMath.HealthFraction(20000, 10000), Is.EqualTo(1f));
            Assert.That(HudMath.DisplayHp(10000), Is.EqualTo(100));
            Assert.That(HudMath.DisplayHp(40), Is.EqualTo(1), "alive with 0.4 HP never shows 0");
            Assert.That(HudMath.DisplayHp(0), Is.EqualTo(0));
            Assert.That(HudMath.RespawnLeft(5f, 10f, 12.5f), Is.EqualTo(2.5f));
            Assert.That(HudMath.RespawnLeft(5f, 10f, 20f), Is.EqualTo(0f));
        }

        [Test]
        public void Texts_KillFeedModeAndPhase()
        {
            var line = new KillFeedLine
            {
                KillerClientId = 3, VictimClientId = 5, WeaponIndex = 1, Region = HitboxRegion.Head, DistanceMetres = 23.4f,
            };
            Assert.That(HudText.KillFeedText(line, 5, "Carbine"), Is.EqualTo("Player 3  [Carbine]  You  HEAD  23 m"));
            line.Region = HitboxRegion.Torso;
            Assert.That(HudText.KillFeedText(line, -1, null), Is.EqualTo("Player 3  [?]  Player 5  23 m"));
            Assert.That(HudText.Player(0, 0), Is.EqualTo("You"));
            Assert.That(HudText.Player(0, -1), Is.EqualTo("Player 0"));

            var rifle = WeaponSettings.TestRifle;
            Assert.That(HudText.ModeLabel(rifle, FireMode.Auto), Is.EqualTo("AUTO"));
            Assert.That(HudText.ModeLabel(rifle, FireMode.Burst), Is.EqualTo("BURST"));
            Assert.That(HudText.ModeLabel(rifle, FireMode.Semi), Is.EqualTo("SEMI"));
            rifle.Class = WeaponClass.Melee;
            Assert.That(HudText.ModeLabel(rifle, FireMode.Semi), Is.EqualTo("MELEE"));
            Assert.That(HudText.PhaseLabel(WeaponPhase.Reloading), Is.EqualTo("RELOADING"));
            Assert.That(HudText.PhaseLabel(WeaponPhase.Switching), Is.EqualTo("SWITCHING"));
            Assert.That(HudText.PhaseLabel(WeaponPhase.Ready), Is.Empty);

            var death = new LocalDeathInfo
            {
                KillerClientId = 2, WeaponId = "weapon.ar_carbine", Region = HitboxRegion.Torso, DistanceMetres = 30f,
            };
            Assert.That(HudText.DeathLine(death, "Carbine"), Is.EqualTo("Killed by Player 2 with Carbine (Torso, 30.0 m)"));
            Assert.That(HudText.DeathLine(death), Is.EqualTo("Killed by Player 2 with weapon.ar_carbine (Torso, 30.0 m)"));
        }

        [Test]
        public void Texts_UseTheNamesTheServerSent()
        {
            ClientPlayers.Clear();
            try
            {
                ClientPlayers.Apply(new List<RosterEntry> { new RosterEntry { ClientId = 3, Name = "Asa" } });
                var line = new KillFeedLine { KillerClientId = 3, VictimClientId = 5, DistanceMetres = 23f };
                Assert.That(HudText.KillFeedText(line, -1, "Carbine"), Is.EqualTo("Asa  [Carbine]  Player 5  23 m"), "5 is not known");
                Assert.That(HudText.KillFeedText(line, 3, "Carbine"), Does.StartWith("You  "), "the own name is not news");
                line = new KillFeedLine { KillerClientId = KillFeed.ZombieClientId, VictimClientId = 3 };
                Assert.That(HudText.KillFeedText(line, -1, null), Is.EqualTo("Zombie killed Asa"));
                var death = new LocalDeathInfo { KillerClientId = 3, Region = HitboxRegion.Torso, DistanceMetres = 30f };
                Assert.That(HudText.DeathLine(death, "Carbine"), Is.EqualTo("Killed by Asa with Carbine (Torso, 30.0 m)"));
            }
            finally
            {
                ClientPlayers.Clear();
            }
        }

        [Test]
        public void AmmoTexts_AreCached_SoAShotAllocatesNothing()
        {
            // Review finding on round 2: the magazine changes on every shot, so its text must not be formatted per shot.
            HudText.WarmCounts();
            Assert.That(HudText.MagazineCount(30), Is.EqualTo("30"));
            Assert.That(HudText.MagazineCount(0), Is.EqualTo("0"));
            Assert.That(HudText.MagazineCount(29), Is.SameAs(HudText.MagazineCount(29)), "a cached string");
            Assert.That(HudText.ReserveCount(90), Is.EqualTo("/ 90"));
            Assert.That(HudText.ReserveCount(90), Is.SameAs(HudText.ReserveCount(90)));
            Assert.That(HudText.MagazineCount(1500), Is.EqualTo("1500"), "beyond the cache: formatted");
            Assert.That(HudText.ReserveCount(1500), Is.EqualTo("/ 1500"));

            var empty = HudText.MagazineColour(0, 30);
            var low = HudText.MagazineColour(7, 30);
            Assert.That(empty.r, Is.EqualTo(1f));
            Assert.That(empty.g, Is.LessThan(0.3f), "red when empty");
            Assert.That(low.g, Is.InRange(0.6f, 0.7f), "orange at a quarter or less");
            Assert.That(HudText.MagazineColour(8, 30), Is.EqualTo(Color.white));
            Assert.That(HudText.MagazineColour(5, 0), Is.EqualTo(Color.white), "no capacity: never low");

            // A 30-round spray with the reserve changing too: only cached references and colours, no GC allocation.
            Assert.That(() =>
                {
                    for (var magazine = 30; magazine >= 0; magazine--)
                    {
                        _ = HudText.MagazineCount(magazine);
                        _ = HudText.ReserveCount(120 - magazine);
                        _ = HudText.MagazineColour(magazine, 30);
                    }
                },
                UnityEngine.TestTools.Constraints.ConstraintExtensions.AllocatingGCMemory(Is.Not));

            // Control: the measurement sees what the old per-shot text did (a format with boxed ints).
            Assert.That(() => { _ = string.Format("{0} / {1}", 29, 90); },
                UnityEngine.TestTools.Constraints.Is.AllocatingGCMemory());
        }

        [Test]
        public void SkinIds_AreDistinctUiIds()
        {
            Assert.That(HudSkinIds.All, Is.Unique);
            foreach (var id in HudSkinIds.All)
            {
                Assert.That(id, Does.StartWith("ui.hud."));
                Assert.That(id, Is.EqualTo(id.ToLowerInvariant()));
            }
        }
    }
}
