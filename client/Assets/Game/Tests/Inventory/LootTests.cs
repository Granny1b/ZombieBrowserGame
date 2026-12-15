using System;
using System.Collections.Generic;
using System.Linq;
using Game.Inventory.Server;
using NUnit.Framework;
using static Game.Inventory.Tests.Fixture;

namespace Game.Inventory.Tests
{
    /// <summary>Loot tables, the generator behind them and the content checks (ADR 007 I7, V4).</summary>
    public sealed class LootTests
    {
        private static LootRow Row(string item, params int[] weights) => new LootRow { ItemId = item, Weights = weights };

        private static LootRow Link(string table, params int[] weights) => new LootRow { TableId = table, Weights = weights };

        private static LootTableSettings[] Tables()
        {
            var rifle = Row("weapon.ar", 0, 5, 20, 40);
            rifle.MinFillPermille = 200;
            rifle.MaxFillPermille = 800;
            var vest = Row("armor.vest", 0, 5, 10, 10);
            vest.MinConditionPermille = 300;
            vest.MaxConditionPermille = 900;
            var rounds = Row("ammo.556", 10, 10, 10, 10);
            rounds.MinAmount = 10;
            rounds.MaxAmount = 90;
            var pistolRounds = Row("ammo.9mm", 30, 10, 10, 0);
            pistolRounds.MinAmount = 5;
            pistolRounds.MaxAmount = 15;
            return new[]
            {
                new LootTableSettings
                {
                    Id = "loot.house", MinRolls = 1, MaxRolls = 4, EmptyWeights = new[] { 40, 30, 20, 10 },
                    Rows = new[] { rifle, vest, Row("med.bandage", 20, 20, 20, 20), Link("loot.ammo", 40, 40, 40, 40) },
                },
                new LootTableSettings { Id = "loot.ammo", Rows = new[] { rounds, pistolRounds } },
            };
        }

        private static LootCatalog Loot() => new LootCatalog(Catalog, Tables());

        // ------------------------------------------------------------------ generator

        [Test]
        public void Generator_MatchesThePublishedSplitMix64Values()
        {
            var random = new LootRandom(1234567);
            Assert.That(new[] { random.Next(), random.Next(), random.Next() },
                Is.EqualTo(new[] { 6457827717110365317UL, 3203168211198807973UL, 9817491932198370423UL }));
        }

        [Test]
        public void Generator_IsUniform_AndStaysInRange()
        {
            var random = new LootRandom(99);
            var counts = new int[7];
            for (var i = 0; i < 70000; i++)
            {
                counts[random.Range(3, 9) - 3]++;
            }

            // Expected 10000 each; the standard deviation is about 93.
            Assert.That(counts, Is.All.InRange(9500, 10500));
            Assert.That(random.Range(5, 5), Is.EqualTo(5));
            Assert.That(random.Below(1), Is.Zero);
            Assert.That(random.Range(int.MinValue, int.MaxValue), Is.InRange(int.MinValue, int.MaxValue));
            Assert.Throws<ArgumentOutOfRangeException>(() => new LootRandom(1).Below(0));
        }

        [Test]
        public void Seeds_DifferPerSecretSpotAndRefill()
        {
            var seeds = new HashSet<ulong>();
            foreach (var secret in new[] { 0UL, 1UL, 2UL })
            {
                for (var spot = 0; spot < 50; spot++)
                {
                    for (var refill = 0; refill < 50; refill++)
                    {
                        seeds.Add(LootSeed.Of(secret, spot, refill));
                    }
                }
            }

            Assert.That(seeds, Has.Count.EqualTo(3 * 50 * 50));
        }

        // ------------------------------------------------------------------ rolls

        [Test]
        public void TheSameSeed_GivesTheSameLoot()
        {
            var a = Loot();
            var b = Loot();
            var different = 0;
            for (var seed = 0UL; seed < 500; seed++)
            {
                var loot = a.Roll("loot.house", 3, seed);
                Assert.That(b.Roll("loot.house", 3, seed), Is.EqualTo(loot));
                different += loot.SequenceEqual(a.Roll("loot.house", 3, seed + 1)) ? 0 : 1;
            }

            Assert.That(different, Is.GreaterThan(400));
        }

        [Test]
        public void AFixedSeed_GivesThisExactLoot()
        {
            // A change here means every logged seed now describes other loot: only on purpose.
            var loot = Loot().Roll("loot.house", 4, LootSeed.Of(123, 4, 5));
            Assert.That(string.Join("; ", loot.Select(s => $"{Catalog[s.Item].Id} x{s.Quantity} loaded {s.LoadedRounds} d{s.Durability}")),
                Is.EqualTo("ammo.556 x19 loaded 0 d0; med.bandage x1 loaded 0 d0; med.bandage x1 loaded 0 d0"));
        }

        [Test]
        public void Frequencies_MatchTheWeights_InEveryTier()
        {
            const int rolls = 40000;
            var settings = Tables();
            settings[0].MinRolls = settings[0].MaxRolls = 1;
            var loot = new LootCatalog(Catalog, settings);
            for (var tier = 1; tier <= LootCatalog.TierCount; tier++)
            {
                var counts = new int[Catalog.Count];
                var empty = 0;
                for (var i = 0; i < rolls; i++)
                {
                    var found = loot.Roll("loot.house", tier, LootSeed.Of(7, tier, i));
                    if (found.Count == 0)
                    {
                        empty++;
                    }
                    else
                    {
                        counts[found.Single().Item]++;
                    }
                }

                var house = settings[0];
                var ammo = settings[1];
                var total = (double)house.EmptyWeights[tier - 1] + house.Rows.Sum(r => r.Weights[tier - 1]);
                var ammoTotal = (double)ammo.Rows.Sum(r => r.Weights[tier - 1]);
                AssertShare(empty, house.EmptyWeights[tier - 1] / total, rolls, $"tier {tier} empty");
                foreach (var row in house.Rows.Where(r => r.ItemId != string.Empty))
                {
                    AssertShare(counts[Item(row.ItemId)], row.Weights[tier - 1] / total, rolls, $"tier {tier} {row.ItemId}");
                }

                foreach (var row in ammo.Rows)
                {
                    AssertShare(counts[Item(row.ItemId)], 40 / total * row.Weights[tier - 1] / ammoTotal, rolls,
                        $"tier {tier} {row.ItemId}");
                }
            }
        }

        /// <summary>Within five standard deviations, and exactly 0 for a weight of 0.</summary>
        private static void AssertShare(int count, double share, int rolls, string what)
        {
            var margin = 5 * Math.Sqrt(rolls * share * (1 - share));
            Assert.That(count, Is.EqualTo(rolls * share).Within(margin), what);
        }

        [Test]
        public void Amounts_FillAndCondition_CoverTheirRanges_AndCanAlwaysBeSpawned()
        {
            var world = World(out var journal);
            var loot = Loot();
            var all = new List<ItemSpec>();
            for (var i = 0; i < 3000; i++)
            {
                var found = loot.Roll("loot.house", 4, LootSeed.Of(1, 1, i));
                Assert.That(found.Count, Is.LessThanOrEqualTo(4));
                all.AddRange(found);
                if (i % 10 == 0)
                {
                    Assert.That(world.Spawn(world.Ground.Id, found).Error, Is.EqualTo(InventoryError.None));
                }
            }

            AssertSound(world, journal);
            var rounds = all.Where(s => s.Item == Item("ammo.556")).Select(s => s.Quantity).ToList();
            Assert.That((rounds.Min(), rounds.Max()), Is.EqualTo((10, 90)));
            var loaded = all.Where(s => s.Item == Item("weapon.ar")).Select(s => s.LoadedRounds).ToList();
            Assert.That((loaded.Min(), loaded.Max()), Is.EqualTo((6, 24)));
            var vests = all.Where(s => s.Item == Item("armor.vest")).Select(s => s.Durability).ToList();
            Assert.That(vests.Min(), Is.InRange(30, 35));
            Assert.That(vests.Max(), Is.InRange(85, 90));
            Assert.That(world.Ground.SlotCount, Is.GreaterThan(journal.All.Count / 2), "90 rounds became two stacks of at most 60");
        }

        [TestCase(0, 1000, 0, 15)]
        [TestCase(900, 1000, 13, 15)]
        [TestCase(1000, 1000, 15, 15)]
        [TestCase(0, 0, 0, 0)]
        public void EveryFill_IsEquallyLikely_UpToAFullMagazine(int minFill, int maxFill, int min, int max)
        {
            const int rolls = 16000;
            var pistol = Row("weapon.pistol", 1, 1, 1, 1);
            pistol.MinFillPermille = minFill;
            pistol.MaxFillPermille = maxFill;
            var loot = new LootCatalog(Catalog, new[]
            {
                new LootTableSettings { Id = "loot.pistol", MinRolls = 1, MaxRolls = 1, Rows = new[] { pistol } },
            });
            var counts = new int[16];
            for (var i = 0; i < rolls; i++)
            {
                counts[loot.Roll("loot.pistol", 1, LootSeed.Of(3, 1, i)).Single().LoadedRounds]++;
            }

            for (var rounds = 0; rounds < counts.Length; rounds++)
            {
                var share = rounds < min || rounds > max ? 0.0 : 1.0 / (max - min + 1);
                AssertShare(counts[rounds], share, rolls, $"{rounds} rounds");
            }
        }

        /// <summary>The same table against a crate that is too small for its best rolls: never refused, never wasted.</summary>
        [Test]
        public void ARichRoll_FillsASmallCrate_WithoutChangingTheOdds()
        {
            var world = World(out var journal);
            var loot = Loot();
            var full = 0;
            for (var i = 0; i < 2000; i++)
            {
                var crate = world.AddCrate(2);
                var rolled = loot.Roll("loot.house", 4, LootSeed.Of(5, 1, i));
                var result = world.Refill(crate.Id, rolled);
                Assert.That(result.Error, Is.EqualTo(InventoryError.None));
                var units = rolled.Sum(s => s.Quantity);
                Assert.That(result.Amount, Is.LessThanOrEqualTo(units));
                var free = Enumerable.Range(0, 2).Any(s => crate[s].IsEmpty);
                if (result.Amount < units)
                {
                    full++;
                    Assert.That(free, Is.False, "left out although there was a free slot");
                }

                // The first roll always finds an empty crate, so nothing is rarer than its weight says.
                if (rolled.Count > 0)
                {
                    Assert.That(crate[0].Item, Is.EqualTo(rolled[0].Item));
                }
            }

            Assert.That(full, Is.GreaterThan(200), "the case this test is about");
            AssertSound(world, journal);
        }

        [Test]
        public void Roll_RefusesUnknownTablesAndTiers()
        {
            var loot = Loot();
            Assert.Throws<ArgumentException>(() => loot.Roll("loot.nowhere", 1, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => loot.Roll("loot.house", 0, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => loot.Roll("loot.house", 5, 1));
        }

        // ------------------------------------------------------------------ validation

        private static void AssertProblem(string expected, Action<LootTableSettings[]> change)
        {
            var tables = Tables();
            change(tables);
            var problems = LootCatalog.Validate(Catalog, tables);
            Assert.That(problems, Has.Some.Contains(expected), string.Join("\n", problems));
            Assert.Throws<ArgumentException>(() => _ = new LootCatalog(Catalog, tables));
        }

        [Test]
        public void Validation_FindsBadTables()
        {
            Assert.That(LootCatalog.Validate(Catalog, Tables()), Is.Empty);
            AssertProblem("no item 'weapon.laser'", t => t[0].Rows[0].ItemId = "weapon.laser");
            AssertProblem("no table 'loot.x'", t => t[0].Rows[3].TableId = "loot.x");
            AssertProblem("either an item or a table", t => t[0].Rows[0].TableId = "loot.ammo");
            AssertProblem("either an item or a table", t => t[0].Rows[0].ItemId = string.Empty);
            AssertProblem("4 weights", t => t[0].Rows[0].Weights = new[] { 1, 2, 3 });
            AssertProblem("4 weights", t => t[0].Rows[0].Weights[0] = -1);
            AssertProblem("4 empty weights", t => t[0].EmptyWeights = null);
            AssertProblem("rolls 3..2", t => { t[0].MinRolls = 3; t[0].MaxRolls = 2; });
            AssertProblem("amount 0..1", t => t[0].Rows[0].MinAmount = 0);
            AssertProblem("fill and condition", t => t[0].Rows[0].MaxFillPermille = 1001);
            AssertProblem("holds no rounds", t => t[0].Rows[1].MaxFillPermille = 500);
            AssertProblem("listed twice", t => t[1].Id = "loot.house");
            AssertProblem("has no id", t => t[1].Id = null);
            AssertProblem("has no rows", t => t[1].Rows = null);
            AssertProblem("is missing", t => t[1].Rows[0] = null);
            AssertProblem("tier 4, but loot.ammo has nothing", t => t[1].Rows[0].Weights[3] = 0);
            AssertProblem("in a circle", t => t[1].Rows[0] = Link("loot.house", 1, 1, 1, 1));
            AssertProblem("in a circle", t => t[1].Rows[0] = Link("loot.ammo", 1, 1, 1, 1));
        }

        [Test]
        public void Tables_CanPointFourDeep_ButNotFive()
        {
            LootTableSettings[] Chain(int length) => Enumerable.Range(0, length).Select(i => new LootTableSettings
            {
                Id = $"loot.{i}",
                Rows = new[] { i == length - 1 ? Row("weapon.axe", 1, 1, 1, 1) : Link($"loot.{i + 1}", 1, 1, 1, 1) },
            }).ToArray();

            var loot = new LootCatalog(Catalog, Chain(4));
            Assert.That(loot.Roll("loot.0", 1, 5).Single().Item, Is.EqualTo(Item("weapon.axe")));
            Assert.That(LootCatalog.Validate(Catalog, Chain(5)), Has.Some.Contains("more than 4 deep"));
        }
    }

    /// <summary>The item catalog's checks (ADR 007 I1).</summary>
    public sealed class ItemCatalogTests
    {
        private static void AssertProblem(string expected, string id, Action<ItemSettings> change)
        {
            var items = Items();
            change(items.Single(i => i.Id == id));
            var problems = ItemCatalog.Validate(items);
            Assert.That(problems, Has.Some.Contains(expected), string.Join("\n", problems));
            Assert.Throws<ArgumentException>(() => _ = new ItemCatalog(items));
        }

        [Test]
        public void Validation_FindsBadItems()
        {
            Assert.That(ItemCatalog.Validate(Items()), Is.Empty);
            foreach (var bad in new[] { "", null, "axe", "Weapon.axe", "weapon.", ".axe", "weapon..axe", "weapon.a xe" })
            {
                AssertProblem("must look like", "weapon.axe", i => i.Id = bad);
            }

            AssertProblem("listed twice", "weapon.axe", i => i.Id = "weapon.ar");
            AssertProblem("stack size 0", "ammo.556", i => i.MaxStack = 0);
            AssertProblem("cannot stack", "weapon.axe", i => i.MaxStack = 2);
            AssertProblem("weight -1", "weapon.axe", i => i.WeightGrams = -1);
            AssertProblem("magazine size 256", "weapon.ar", i => i.MagazineSize = 256);
            AssertProblem("both a magazine and ammo", "weapon.ar", i => i.AmmoIds = null);
            AssertProblem("both a magazine and ammo", "weapon.ar", i => i.MagazineSize = 0);
            AssertProblem("is not an ammo item", "weapon.ar", i => i.AmmoIds = new[] { "med.bandage" });
            AssertProblem("is not an ammo item", "weapon.ar", i => i.AmmoIds = new[] { "ammo.none" });
            AssertProblem("only a weapon holds rounds", "misc.anvil", i => i.MagazineSize = 5);
            AssertProblem("only a backpack adds", "misc.anvil", i => i.ExtraSlots = 5);
            AssertProblem("only backpacks", "misc.anvil", i => i.EquipSlots = EquipSlotFlags.Backpack);
            AssertProblem("only backpacks", "backpack.small", i => i.EquipSlots = EquipSlotFlags.None);
        }

        [Test]
        public void TheCatalog_CopiesItsInput()
        {
            var items = Items();
            var catalog = new ItemCatalog(items);
            items[0].WeightGrams = 999;
            items[3].AmmoIds[0] = "ammo.9mm";
            Assert.That(catalog[0].WeightGrams, Is.EqualTo(12));
            Assert.That(catalog[3].AmmoIds[0], Is.EqualTo("ammo.556"));
        }
    }
}
