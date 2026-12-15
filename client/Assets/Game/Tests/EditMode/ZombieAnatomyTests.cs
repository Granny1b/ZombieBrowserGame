using Game.Zombies;
using NUnit.Framework;

namespace Game.Tests.EditMode
{
    public sealed class ZombieAnatomyTests
    {
        [Test]
        public void EveryPerformanceUsesAvailableLimbs()
        {
            for (int bits = 0; bits < 16384; bits += 2)
            {
                var loss = (LimbLoss)bits;
                bool left = (bits & 28) == 0, right = (bits & 224) == 0;
                for (uint i = 0; i < 12; i++)
                {
                    string clip = ZombiePerformance.Attack(loss, i < 6, i % 6);
                    if ((bits & 2) != 0) { Assert.IsNull(clip); continue; }
                    Assert.AreEqual(left && (i < 6 || !right), clip.Contains("Left"));
                    Assert.AreEqual(right && (i >= 6 || !left), clip.Contains("Right"));
                    Assert.AreEqual(!left && !right, clip.Contains("Bite"));
                    Assert.AreEqual(ZombieAnatomy.Crawling(loss), clip.Contains("Crawl"));
                }
            }
        }

        [Test]
        public void CombosRequireBothHandsAndStandingSupport()
        {
            Assert.AreEqual("Zombie_Attack_Clutch", ZombiePerformance.Combo(0, ZombieCombo.Clutch, true));
            Assert.AreEqual("Zombie_Attack_Double_B", ZombiePerformance.Combo(0, ZombieCombo.Double, true));
            foreach (var loss in new[] { LimbLoss.ShinR, LimbLoss.HandL, LimbLoss.UpperArmR, LimbLoss.Head })
                Assert.IsNull(ZombiePerformance.Combo(loss, ZombieCombo.Frenzy, false));
        }

        [Test]
        public void PivotLimitsAndTimingFollowTheSupportPose()
        {
            Assert.AreEqual("Zombie_Pivot_Left180_B", ZombiePerformance.Pivot(0, true, 180, true));
            Assert.AreEqual("Zombie_Crawl_PivotRight", ZombiePerformance.Pivot(LimbLoss.ShinL, false, 45, false));
            Assert.IsNull(ZombiePerformance.Pivot(LimbLoss.FootL, true, 90, false));
            Assert.IsNull(ZombiePerformance.Pivot(0, true, 15, false));
            Assert.IsNull(ZombiePerformance.Pivot(ZombieAnatomy.All, false, 45, false));
            Assert.AreEqual(0, ZombiePerformance.TurnFraction(.12f));
            Assert.AreEqual(.5f, ZombiePerformance.TurnFraction(.5f), .00001f);
            Assert.AreEqual(1, ZombiePerformance.TurnFraction(.88f));
        }

        [Test]
        public void ChaseUsesTheMatchingProneLoop()
        {
            Assert.AreEqual("Zombie_Crawl_Surge", ZombiePerformance.Locomotion(LimbLoss.ThighR,true,true,false));
            Assert.AreEqual("Zombie_Crawl_LeftOnly_Burst", ZombiePerformance.Locomotion(LimbLoss.FootL | LimbLoss.HandR,true,true,false));
            Assert.AreEqual("Zombie_Crawl_Drag_Surge", ZombiePerformance.Locomotion(LimbLoss.ShinL | LimbLoss.HandL | LimbLoss.HandR,true,true,false));
            Assert.AreEqual("Zombie_Crawl_Idle_B", ZombiePerformance.Locomotion(ZombieAnatomy.All & ~LimbLoss.Head,true,true,true));
        }
        [Test]
        public void PreviewCodePreservesMixedOutfit()
        {
            Assert.IsTrue(ZombieAnatomy.TryParseOutfit("55555AD", out uint look));
            for (int i = 0; i < ZombieAnatomy.Count; i++)
                Assert.AreEqual(i == 1 ? ZombieStyle.Static : i == 2 || i == 3 ? ZombieStyle.Triage : ZombieStyle.Cinder,
                    ZombieAnatomy.Style(look, (ZombiePart)i));
            foreach (var invalid in new[] { null, "2", "12345678", "AABBCCX", " 000000" })
                Assert.IsFalse(ZombieAnatomy.TryParseOutfit(invalid, out _));
        }

        [Test]
        public void EveryAppearanceSlotRoundTripsIndependently()
        {
            for (int i = 0; i < ZombieAnatomy.Count; i++)
            for (int style = 0; style < ZombieAnatomy.Styles; style++)
            {
                var old = ZombieAnatomy.Preset(ZombieStyle.Cinder);
                var code = ZombieAnatomy.WithStyle(old, (ZombiePart)i, (ZombieStyle)style);
                for (int j = 0; j < ZombieAnatomy.Count; j++)
                    Assert.AreEqual(j == i ? (ZombieStyle)style : ZombieStyle.Cinder, ZombieAnatomy.Style(code, (ZombiePart)j));
            }
        }

        [Test]
        public void EveryMaskIsStableAndRoutesOnlyToPresentHands()
        {
            for (int bits = 0; bits < 16384; bits += 2)
            {
                var loss = (LimbLoss)bits;
                var normalized = ZombieAnatomy.Normalize(loss);
                Assert.AreEqual(normalized, ZombieAnatomy.Normalize(normalized));
                Assert.AreEqual(loss, normalized & loss);
                bool left = (bits & 28) == 0, right = (bits & 224) == 0;
                foreach (bool preferLeft in new[]{true, false})
                {
                    string attack = ZombieAnatomy.Attack(loss, preferLeft);
                    if ((bits & 2) != 0)
                    {
                        Assert.IsNull(attack);
                        Assert.IsFalse(ZombieAnatomy.CanMove(loss));
                        continue;
                    }
                    Assert.AreEqual(!left && !right, attack.Contains("Bite"));
                    Assert.AreEqual(left && (preferLeft || !right), attack.Contains("Left"));
                    Assert.AreEqual(right && (!preferLeft || !left), attack.Contains("Right"));
                    Assert.AreEqual((bits & 0x3f00) != 0, attack.Contains("Crawl"));
                }
            }
        }

        [TestCase(ZombiePart.UpperArmL, LimbLoss.UpperArmL | LimbLoss.ForearmL | LimbLoss.HandL)]
        [TestCase(ZombiePart.ForearmR, LimbLoss.ForearmR | LimbLoss.HandR)]
        [TestCase(ZombiePart.HandL, LimbLoss.HandL)]
        [TestCase(ZombiePart.ShinL, LimbLoss.ShinL | LimbLoss.FootL)]
        [TestCase(ZombiePart.ThighR, LimbLoss.ThighR | LimbLoss.ShinR | LimbLoss.FootR)]
        [TestCase(ZombiePart.Torso, LimbLoss.None)]
        public void SeverIsLocalAndIdempotent(ZombiePart part, LimbLoss expected)
        {
            Assert.AreEqual(expected, ZombieAnatomy.Sever(LimbLoss.None, part));
            Assert.AreEqual(expected, ZombieAnatomy.Sever(expected, part));
        }

        [Test]
        public void MissingBothHandsAndBothLegsBlocksTravelButAllowsBite()
        {
            var loss = LimbLoss.HandL | LimbLoss.UpperArmR | LimbLoss.ShinR | LimbLoss.ThighL;
            Assert.IsFalse(ZombieAnatomy.CanMove(loss));
            Assert.AreEqual("Zombie_Crawl_Idle", ZombieAnatomy.Locomotion(loss, true, true));
            Assert.AreEqual("Zombie_Crawl_Bite", ZombieAnatomy.Attack(loss, true));
        }

        [TestCase(LimbLoss.ThighL, "Zombie_Crawl")]
        [TestCase(LimbLoss.FootR | LimbLoss.UpperArmL, "Zombie_Crawl_RightOnly")]
        [TestCase(LimbLoss.ShinL | LimbLoss.HandR, "Zombie_Crawl_LeftOnly")]
        [TestCase(LimbLoss.ThighR | LimbLoss.HandR | LimbLoss.ForearmL, "Zombie_Crawl_Drag")]
        public void InjuriesOverrideRunning(LimbLoss loss, string expected)
        {
            Assert.AreEqual(expected, ZombieAnatomy.Locomotion(loss, true, true));
        }
    }
}
