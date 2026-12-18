using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Game.Inventory.Tests
{
    /// <summary>ADR 023 S3: what using an item does, its checks, the bake and the hash.</summary>
    public sealed class ItemUseValidationTests
    {
        private static ItemSettings Medkit() => new ItemSettings
        {
            Id = "med.medkit", Category = ItemCategory.Medical, MaxStack = 3, WeightGrams = 400, Usable = true, UseTicks = 180,
            HealCentiHp = 4000, StopsBleeding = true,
        };

        private static ItemSettings Water() => new ItemSettings
        {
            Id = "drink.water", Category = ItemCategory.Drink, MaxStack = 4, WeightGrams = 550, Usable = true, UseTicks = 60,
            WaterPermille = 400,
        };

        private static string[] Problems(params ItemSettings[] items) =>
            ItemCatalog.Validate(Fixture.Items().Concat(items).ToArray()).ToArray();

        [Test]
        public void TheSurvivalItems_AreFine_AndAnOldUsableItemToo()
        {
            Assert.That(Problems(Medkit(), Water()), Is.Empty);
            var catalog = new ItemCatalog(Fixture.Items().Concat(new[] { Medkit(), Water() }).ToArray());
            var medkit = catalog[catalog.IndexOf("med.medkit")];
            Assert.That((medkit.UseTicks, medkit.HealCentiHp, medkit.StopsBleeding), Is.EqualTo((180, 4000, true)));
            Assert.That(catalog[catalog.IndexOf("drink.water")].Category, Is.EqualTo(ItemCategory.Drink));
            Assert.That(Fixture.Catalog[Fixture.Item("med.bandage")].HasUseEffect, Is.False, "instant, as before ADR 023");
        }

        [Test]
        public void AnEffect_NeedsAUsableItem()
        {
            var item = Medkit();
            item.Usable = false;
            Assert.That(Problems(item), Is.EqualTo(new[] { "med.medkit: only a usable item has a use time or does something when used." }));
        }

        [Test]
        public void AnEffect_NeedsAUseTime()
        {
            var item = Water();
            item.UseTicks = 0;
            Assert.That(Problems(item),
                Is.EqualTo(new[] { "drink.water: an item that heals, stops bleeding, feeds or quenches thirst needs a use time." }));
        }

        [Test]
        public void WornThings_WeaponsAndAmmo_HaveNoEffect()
        {
            var vest = new ItemSettings
            {
                Id = "armor.med_vest", Category = ItemCategory.Armor, EquipSlots = EquipSlotFlags.Armor, Usable = true, UseTicks = 30,
                HealCentiHp = 100,
            };
            Assert.That(Problems(vest), Is.EqualTo(new[] { "armor.med_vest: a worn item cannot have a use time or do something when used." }));

            var ammo = new ItemSettings { Id = "ammo.tasty", Category = ItemCategory.Ammo, MaxStack = 10, Usable = true, UseTicks = 30, FoodPermille = 10 };
            Assert.That(Problems(ammo), Is.EqualTo(new[] { "ammo.tasty: weapons and ammo have no use time and do nothing when used." }));
        }

        [Test]
        public void TheNumbers_StayInRange()
        {
            var item = Medkit();
            item.UseTicks = ItemCatalog.MaxUseTicks + 1;
            item.HealCentiHp = -1;
            Assert.That(Problems(item), Is.EquivalentTo(new[]
            {
                $"med.medkit: use time (ticks) {ItemCatalog.MaxUseTicks + 1} must be 0..{ItemCatalog.MaxUseTicks}.",
                $"med.medkit: heal (centi-HP) -1 must be 0..{ItemCatalog.MaxHealCentiHp}.",
            }));

            item = Water();
            item.WaterPermille = 1001;
            item.FoodPermille = -5;
            Assert.That(Problems(item), Is.EquivalentTo(new[]
            {
                "drink.water: food (per mille) -5 must be 0..1000.", "drink.water: water (per mille) 1001 must be 0..1000.",
            }));
        }

        [Test]
        public void TheDefinition_BakesSecondsHpAndPercent_AndHashesThem()
        {
            var item = ScriptableObject.CreateInstance<ItemDefinition>();
            try
            {
                item.Id = "med.medkit";
                item.Category = ItemCategory.Medical;
                item.MaxStack = 3;
                item.Usable = true;
                var plain = item.ComputeHash();
                item.UseSeconds = 6f;
                item.HealHp = 40;
                item.StopsBleeding = true;
                item.FoodPercent = 35;
                item.WaterPercent = 40;
                var baked = item.Bake(null);
                Assert.That((baked.UseTicks, baked.HealCentiHp, baked.StopsBleeding, baked.FoodPermille, baked.WaterPermille),
                    Is.EqualTo((180, 4000, true, 350, 400)));

                var hashes = new[] { plain, item.ComputeHash() }.ToList();
                item.UseSeconds = 6.02f; // 180.6 ticks: 181
                hashes.Add(item.ComputeHash());
                item.StopsBleeding = false;
                hashes.Add(item.ComputeHash());
                item.WaterPercent = 41;
                hashes.Add(item.ComputeHash());
                Assert.That(hashes.Distinct().Count(), Is.EqualTo(hashes.Count), "every effect is in the hash");

                item.UseSeconds = 0.01f;
                Assert.That(item.UseTicks, Is.Zero, "less than half a tick");
            }
            finally
            {
                Object.DestroyImmediate(item);
            }
        }
    }
}
