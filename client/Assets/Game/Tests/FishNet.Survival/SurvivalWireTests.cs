using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using FishNet.Serializing;
using Game.Net.Combat;
using Game.Survival;
using Game.UI;
using NUnit.Framework;

namespace Game.Net.FishNet.Survival.Tests
{
    /// <summary>What leaves the server about survival: the status message, the kill feed and death words, the options, the stats.</summary>
    public sealed class SurvivalWireTests
    {
        private static void RunGeneratedInitializer(string typeName)
        {
            var type = typeof(SurvivalStatusBroadcast).Assembly.GetType("FishNet.Serializing.Generated." + typeName);
            Assert.That(type, Is.Not.Null, $"{typeName} was generated (FishNet codegen ran)");
            type.GetMethod("InitializeOnce", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).Invoke(null, Array.Empty<object>());
        }

        [Test]
        public void TheStatusMessage_IsTheCodecs14Bytes_AndCorruptDataIsNotValid()
        {
            RunGeneratedInitializer("GeneratedWriters___Internal");
            RunGeneratedInitializer("GeneratedReaders___Internal");
            var status = new SurvivalStatus
            {
                Food = 412, Water = 7, Flags = SurvivalFlags.Bleeding, UseItem = 3, UseStartTick = 123456, UseTicks = 90,
            };

            var writer = WriterPool.Retrieve();
            try
            {
                writer.Write(new SurvivalStatusBroadcast { Status = status, Valid = true });
                var bytes = writer.GetArraySegment();
                Assert.That(bytes.Count, Is.EqualTo(SurvivalStatusCodec.Size));
                var read = new Reader(bytes, null).Read<SurvivalStatusBroadcast>();
                Assert.That(read.Valid, Is.True);
                Assert.That(read.Status, Is.EqualTo(status));

                var cut = new ArraySegment<byte>(bytes.Array, bytes.Offset, bytes.Count - 1);
                Assert.That(new Reader(cut, null).Read<SurvivalStatusBroadcast>().Valid, Is.False);
                bytes.Array[bytes.Offset] = (byte)(SurvivalStatusCodec.Version + 1);
                Assert.That(new Reader(bytes, null).Read<SurvivalStatusBroadcast>().Valid, Is.False, "another version");
            }
            finally
            {
                writer.Store();
            }
        }

        [Test]
        public void TheKillFeed_CarriesStarvedAndBledOut()
        {
            var starved = KillFeed.FromWire(KillFeed.ToWire(new DeathEvent
            {
                KillerId = -1, KillerClientId = KillFeed.HungerClientId, VictimClientId = 3, WeaponIndex = -1,
            }));
            Assert.That((starved.KillerClientId, starved.VictimClientId, starved.WeaponIndex),
                Is.EqualTo((KillFeed.HungerClientId, 3, -1)));

            var bled = KillFeed.FromWire(KillFeed.ToWire(new DeathEvent
            {
                KillerId = 9, KillerClientId = 4, VictimClientId = 3, WeaponIndex = KillFeed.BledOutWeaponIndex,
            }));
            Assert.That((bled.KillerClientId, bled.WeaponIndex), Is.EqualTo((4, KillFeed.BledOutWeaponIndex)));
        }

        [Test]
        public void BleedingFromNobodyKnown_IsNotBlamedOnClient0()
        {
            // Bleeding from a save (D14) has no attacker: -1 must not come back as client 0.
            var wire = KillFeed.ToWire(new DeathEvent
            {
                KillerId = -1, KillerClientId = -1, VictimClientId = 3, WeaponIndex = KillFeed.BledOutWeaponIndex,
            });
            Assert.That(wire.KillerClientId, Is.Not.EqualTo(0));
            var line = KillFeed.FromWire(wire);
            Assert.That((line.KillerClientId, line.VictimClientId, line.WeaponIndex), Is.EqualTo((-1, 3, KillFeed.BledOutWeaponIndex)));

            ClientPlayers.Clear();
            Assert.That(HudText.KillFeedText(line, 0, null), Is.EqualTo("Player 3 bled out"), "client 0 reads no kill of its own");
            Assert.That(HudText.KillFeedText(line, 3, null), Is.EqualTo("You bled out"));
            Assert.That(KillFeed.Sends(KillFeedMode.InvolvedOnly, 0, line.KillerClientId, line.VictimClientId), Is.False);

            // An unknown killer of a weapon's kill is nobody's either.
            var shot = KillFeed.FromWire(KillFeed.ToWire(new DeathEvent { KillerClientId = -1, VictimClientId = 3, WeaponIndex = 2 }));
            Assert.That(HudText.KillFeedText(shot, 0, "Carbine"), Does.StartWith("Someone  [Carbine]  Player 3"));
        }

        [Test]
        public void TheWords_SayStarvedAndBledOut()
        {
            ClientPlayers.Clear();
            var starved = new KillFeedLine { KillerClientId = KillFeed.HungerClientId, VictimClientId = 3, WeaponIndex = -1 };
            Assert.That(HudText.KillFeedText(starved, 5, null), Is.EqualTo("Player 3 starved"));
            Assert.That(HudText.KillFeedText(starved, 3, null), Is.EqualTo("You starved"));

            var bled = new KillFeedLine { KillerClientId = 4, VictimClientId = 3, WeaponIndex = KillFeed.BledOutWeaponIndex };
            Assert.That(HudText.KillFeedText(bled, 3, "never shown"), Is.EqualTo("Player 4  [bled out]  You"));
            bled.KillerClientId = KillFeed.ZombieClientId;
            Assert.That(HudText.KillFeedText(bled, -1, null), Is.EqualTo("Zombie  [bled out]  Player 3"));
            bled.KillerClientId = -1;
            Assert.That(HudText.KillFeedText(bled, -1, null), Is.EqualTo("Player 3 bled out"));

            Assert.That(HudText.DeathLine(new LocalDeathInfo { KillerClientId = KillFeed.HungerClientId, WeaponIndex = -1 }),
                Is.EqualTo("You starved"));
            Assert.That(HudText.DeathLine(new LocalDeathInfo { KillerClientId = 4, WeaponIndex = KillFeed.BledOutWeaponIndex }),
                Is.EqualTo("You bled out, wounded by Player 4"));
            Assert.That(HudText.DeathLine(new LocalDeathInfo
            {
                KillerClientId = KillFeed.ZombieClientId, WeaponIndex = KillFeed.BledOutWeaponIndex,
            }), Is.EqualTo("You bled out, bitten by a zombie"));
        }

        [Test]
        public void TheTimeScale_IsAWholeNumberInRange()
        {
            Assert.That(SurvivalLaunchOptions.Parse(new string[0]).TimeScale, Is.EqualTo(1));
            Assert.That(SurvivalLaunchOptions.Parse(new[] { "-port", "7770", "-SURVIVALTIMESCALE", "60" }).TimeScale, Is.EqualTo(60));

            foreach (var bad in new[] { "0", "-3", "1501", "2.5", "fast" })
            {
                var warnings = new List<string>();
                Assert.That(SurvivalLaunchOptions.Parse(new[] { "-survivalTimeScale", bad }, warnings).TimeScale, Is.EqualTo(1), bad);
                Assert.That(warnings.Count, Is.EqualTo(1), bad);
            }

            var last = new List<string>();
            Assert.That(SurvivalLaunchOptions.Parse(new[] { "-survivalTimeScale" }, last).TimeScale, Is.EqualTo(1));
            Assert.That(last.Count, Is.EqualTo(1), "a flag without a number");
        }

        [Test]
        public void TheTestKit_IsOffUnlessAsked_AndAWholeNumberInRange()
        {
            Assert.That(SurvivalLaunchOptions.Parse(new string[0]).KitEach, Is.Zero);
            var both = SurvivalLaunchOptions.Parse(new[] { "-survivalTimeScale", "60", "-SurvivalKit", "3" });
            Assert.That((both.TimeScale, both.KitEach), Is.EqualTo((60, 3)));
            Assert.That(SurvivalLaunchOptions.Parse(new[] { "-survivalKit", "2", "-survivalKit", "0" }).KitEach, Is.Zero, "the last one wins");

            foreach (var bad in new[] { "-1", "21", "1.5", "many", null })
            {
                var warnings = new List<string>();
                var args = bad != null ? new[] { "-survivalKit", bad } : new[] { "-survivalKit" };
                var options = SurvivalLaunchOptions.Parse(args, warnings);
                Assert.That((options.KitEach, options.TimeScale), Is.EqualTo((0, 1)), bad);
                Assert.That(warnings.Count, Is.EqualTo(1), bad);
            }
        }

        [Test]
        public void TheRulesAsset_IsReadByItsFieldNames_AndBakedWithTheTimeScale()
        {
            var warnings = new List<string>();
            var settings = SurvivalRulesAsset.FromJson("{\"FoodLastsMinutes\":30,\"BleedDamageHp\":2}", 10, warnings);
            var expected = SurvivalNumbers.Default;
            expected.FoodLastsMinutes = 30f;
            expected.BleedDamageHp = 2f;
            var baked = expected.Bake(10);
            Assert.That(settings.FoodLastsTicks, Is.EqualTo(baked.FoodLastsTicks));
            Assert.That(settings.WaterLastsTicks, Is.EqualTo(SurvivalNumbers.Default.Bake(10).WaterLastsTicks), "not in the file");
            Assert.That(settings.BleedCentiHp, Is.EqualTo(200));
            Assert.That(settings.TimeScale, Is.EqualTo(10));
            Assert.That(warnings, Is.Empty);

            SurvivalRulesAsset.FromJson("{\"BleedEverySeconds\":-1}", 1, warnings);
            Assert.That(warnings, Is.Not.Empty, "the definition's own checks");
        }

        [Test]
        public void TheServerStats_GetTheSurvivalSection_AndABrokenPartLeavesNoHalfJson()
        {
            try
            {
                FishNetServerStats.AddPart("survival", j => j.Append("{\"characters\":1}"));
                FishNetServerStats.AddPart("broken", j =>
                {
                    j.Append("{\"half");
                    throw new InvalidOperationException("test");
                });
                var line = new StringBuilder("{\"type\":\"server-stats\"");
                UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
                FishNetServerStats.AppendParts(line);
                line.Append('}');
                Assert.That(line.ToString(), Is.EqualTo("{\"type\":\"server-stats\",\"survival\":{\"characters\":1}}"));
            }
            finally
            {
                UnityEngine.TestTools.LogAssert.ignoreFailingMessages = false;
                FishNetServerStats.RemovePart("survival");
                FishNetServerStats.RemovePart("broken");
            }
        }
    }
}
