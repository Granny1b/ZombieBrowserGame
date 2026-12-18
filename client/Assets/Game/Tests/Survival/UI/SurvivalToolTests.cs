using System.Linq;
using Game.Inventory;
using Game.Survival.Editor;
using NUnit.Framework;
using UnityEngine;

namespace Game.Survival.UI.Tests
{
    /// <summary>The Survival tool's rules without its window (ADR 023 S9): limits, copying the rules asset, the item uses.</summary>
    public sealed class SurvivalToolTests
    {
        private FakeSurvivalRules _rules;
        private ItemDefinition _item;

        [SetUp]
        public void SetUp()
        {
            _rules = ScriptableObject.CreateInstance<FakeSurvivalRules>();
            _item = ScriptableObject.CreateInstance<ItemDefinition>();
            _item.Id = "med.bandage";
            _item.DisplayName = "Bandage";
            _item.Category = ItemCategory.Medical;
            _item.Usable = true;
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_rules);
            Object.DestroyImmediate(_item);
        }

        [Test]
        public void EveryRule_HasARow_AndTheRowsStartAtTheDefaults()
        {
            Assert.That(SurvivalEdits.Rules.Length, Is.EqualTo(11), "one row per number of SurvivalNumbers");
            var numbers = SurvivalNumbers.Default;
            Assert.That(SurvivalEdits.Rules.Select(r => r.Get(numbers)),
                Is.EqualTo(new[] { 90f, 60f, 1f, 10f, 1f, 10f, 50f, 1f, 2f, 10f, 33f }));
            foreach (var row in SurvivalEdits.Rules)
            {
                Assert.That(row.Name, Is.Not.Empty);
                Assert.That(row.Unit, Is.Not.Empty, row.Name);
                Assert.That(row.Get(numbers), Is.InRange(row.Min, row.Max), row.Name);
            }
        }

        [Test]
        public void ARule_StaysInsideItsLimits()
        {
            var numbers = SurvivalNumbers.Default;
            var food = SurvivalEdits.Rules[0];
            Assert.That(food.Set(numbers, 0f), Is.EqualTo(1f));
            Assert.That(numbers.FoodLastsMinutes, Is.EqualTo(1f));
            Assert.That(food.Set(numbers, float.NaN), Is.EqualTo(1f), "not a number is the lowest");
            Assert.That(food.Set(numbers, 1e9f), Is.EqualTo(SurvivalNumbers.MaxMinutes));
            var percent = SurvivalEdits.Rules.Single(r => r.Get(SurvivalNumbers.Default) == 33f);
            Assert.That(percent.Set(numbers, 41.6f), Is.EqualTo(42f), "a whole percent");
            Assert.That(numbers.ZombieBleedPercent, Is.EqualTo(42));
            Assert.That(numbers.Validate(), Is.Empty, "whatever the tool keeps is valid");
        }

        [Test]
        public void TheRules_AreCopiedToAndFromTheAsset()
        {
            Assert.That(SurvivalEdits.Read(_rules).FoodLastsMinutes, Is.EqualTo(90f));
            var numbers = SurvivalNumbers.Default;
            numbers.WaterLastsMinutes = 45.5f;
            numbers.RegenAbovePercent = 70;
            SurvivalEdits.Write(numbers, _rules);
            Assert.That((_rules.WaterLastsMinutes, _rules.RegenAbovePercent, _rules.FoodLastsMinutes), Is.EqualTo((45.5f, 70, 90f)));
            var back = SurvivalEdits.Read(_rules);
            Assert.That((back.WaterLastsMinutes, back.RegenAbovePercent), Is.EqualTo((45.5f, 70)));
            Assert.That(SurvivalEdits.Read(null).FoodLastsMinutes, Is.EqualTo(90f), "no asset: the defaults");
        }

        [Test]
        public void TheRealRules_CanBeRead_WhenTheyExist()
        {
            var rules = SurvivalEdits.LoadRules();
            if (rules == null)
            {
                Assert.Ignore("No survival rules asset yet: Tools > Setup > Create Item Content makes it.");
            }

            var numbers = SurvivalEdits.Read(rules);
            Assert.That(numbers.Validate(), Is.Empty, "the owner's rules are valid");
            Assert.That(JsonUtility.ToJson(rules), Does.Contain("FoodLastsMinutes"), "the asset still has the fields the tool copies");
        }

        [Test]
        public void AnItemsUse_StaysInsideTheWiresLimits()
        {
            SurvivalEdits.SetUseSeconds(_item, 2.04f);
            Assert.That(_item.UseSeconds, Is.EqualTo(2f), "tenths of a second");
            SurvivalEdits.SetUseSeconds(_item, -3f);
            Assert.That(_item.UseSeconds, Is.EqualTo(0f));
            SurvivalEdits.SetUseSeconds(_item, 1000f);
            Assert.That(_item.UseSeconds, Is.EqualTo(60f));
            Assert.That(_item.UseTicks, Is.EqualTo(ItemCatalog.MaxUseTicks));
            SurvivalEdits.SetHealHp(_item, 100000);
            Assert.That(_item.HealHp, Is.EqualTo(655));
            SurvivalEdits.SetFoodPercent(_item, 150);
            SurvivalEdits.SetWaterPercent(_item, -5);
            Assert.That((_item.FoodPercent, _item.WaterPercent), Is.EqualTo((100, 0)));
        }

        [Test]
        public void AnItemsUse_IsSaidInPlainWords()
        {
            _item.UseSeconds = 3f;
            _item.HealHp = 5;
            _item.StopsBleeding = true;
            Assert.That(SurvivalEdits.Describe(_item), Is.EqualTo("Takes 3 s: stops bleeding, +5 HP"));
            Assert.That(SurvivalEdits.Problems(_item), Is.Empty);

            _item.UseSeconds = 0f;
            _item.HealHp = 0;
            _item.StopsBleeding = false;
            Assert.That(SurvivalEdits.Describe(_item), Is.EqualTo("No use time: does nothing"));
            Assert.That(SurvivalEdits.Problems(_item).Single(), Does.Contain("does nothing"));

            _item.Usable = false;
            _item.WaterPercent = 40;
            var problems = SurvivalEdits.Problems(_item);
            Assert.That(problems, Has.Count.EqualTo(2), "the catalog finds two as well");
            Assert.That(problems, Has.Some.Contains("cannot be used"));
            Assert.That(problems, Has.Some.Contains("needs a use time"));
        }

        [Test]
        public void AnEffectWithoutAUseTime_IsAProblem_AsTheCatalogSays()
        {
            _item.HealHp = 5;
            _item.StopsBleeding = true;
            foreach (var seconds in new[] { 0f, 0.01f, -1f })
            {
                _item.UseSeconds = seconds;
                Assert.That(Catalog(_item), Is.Not.Empty, "the catalog refuses " + seconds);
                Assert.That(SurvivalEdits.Problems(_item).Single(), Does.Contain("needs a use time"), seconds.ToString());
                Assert.That(SurvivalEdits.Describe(_item), Does.StartWith("No use time:"), "never \"at once\" with an effect");
            }
        }

        [Test]
        public void TheToolsEdits_KeepAUseTime_WhileTheItemDoesSomething()
        {
            SurvivalEdits.SetHealHp(_item, 5);
            Assert.That(_item.UseSeconds, Is.EqualTo(SurvivalEdits.MinUseSeconds), "an effect gets the shortest use time");
            SurvivalEdits.SetUseSeconds(_item, 0f);
            Assert.That(_item.UseSeconds, Is.EqualTo(SurvivalEdits.MinUseSeconds), "0 is not kept while it heals");
            SurvivalEdits.SetUseSeconds(_item, 0.01f);
            Assert.That(_item.UseTicks, Is.GreaterThan(0));
            Assert.That(Catalog(_item), Is.Empty);

            SurvivalEdits.SetHealHp(_item, 0);
            SurvivalEdits.SetUseSeconds(_item, 0f);
            Assert.That(_item.UseSeconds, Is.EqualTo(0f), "nothing to do: no use time is allowed");
            foreach (var give in new System.Action[]
                     {
                         () => SurvivalEdits.SetStopsBleeding(_item, true),
                         () => SurvivalEdits.SetFoodPercent(_item, 10),
                         () => SurvivalEdits.SetWaterPercent(_item, 10),
                     })
            {
                _item.StopsBleeding = false;
                _item.FoodPercent = _item.WaterPercent = 0;
                _item.UseSeconds = 0f;
                give();
                Assert.That(_item.UseTicks, Is.GreaterThan(0));
                Assert.That(Catalog(_item), Is.Empty);
            }
        }

        [Test]
        public void EveryItemTheToolCallsFine_PassesTheItemCatalog()
        {
            var checkedFine = 0;
            foreach (var category in new[] { ItemCategory.Medical, ItemCategory.Weapon, ItemCategory.Ammo })
            foreach (var worn in new[] { EquipSlotFlags.None, EquipSlotFlags.Helmet })
            foreach (var usable in new[] { true, false })
            foreach (var seconds in new[] { -1f, 0f, 0.01f, 0.1f, 3f, 60f, 60.01f, 61f })
            foreach (var hp in new[] { 0, 5, SurvivalEdits.MaxHealHp, SurvivalEdits.MaxHealHp + 1, -1 })
            foreach (var bleeding in new[] { false, true })
            foreach (var food in new[] { 0, 35, 100, 101, -1 })
            foreach (var water in new[] { 0, 40, 101 })
            {
                _item.Category = category;
                _item.EquipSlots = worn;
                _item.Usable = usable;
                _item.UseSeconds = seconds;
                _item.HealHp = hp;
                _item.StopsBleeding = bleeding;
                _item.FoodPercent = food;
                _item.WaterPercent = water;
                var tool = SurvivalEdits.Problems(_item);
                var catalog = Catalog(_item);
                if (tool.Count == 0)
                {
                    checkedFine++;
                    Assert.That(catalog, Is.Empty, "the tool said fine: " + SurvivalEdits.Describe(_item));
                }
                else if (catalog.Count == 0)
                {
                    // The tool's own warning, which the catalog allows: a usable item that does nothing.
                    Assert.That(_item.Usable && !SurvivalEdits.HasEffect(_item), Is.True, string.Join("; ", tool));
                }
            }

            Assert.That(checkedFine, Is.GreaterThan(0), "some states are fine");
        }

        private static System.Collections.Generic.List<string> Catalog(ItemDefinition item) =>
            ItemCatalog.Validate(new[] { item.Bake(null) });

        [Test]
        public void TheList_HasWhatCanBeUsed_AndEffectsThatCannot()
        {
            var catalog = ScriptableObject.CreateInstance<ItemCatalogDefinition>();
            var rag = ScriptableObject.CreateInstance<ItemDefinition>();
            var stray = ScriptableObject.CreateInstance<ItemDefinition>();
            stray.FoodPercent = 10;
            catalog.Items = new[] { _item, null, rag, stray };
            try
            {
                Assert.That(SurvivalEdits.Consumables(catalog), Is.EqualTo(new[] { _item, stray }));
                Assert.That(SurvivalEdits.Consumables(null), Is.Empty);
            }
            finally
            {
                Object.DestroyImmediate(catalog);
                Object.DestroyImmediate(rag);
                Object.DestroyImmediate(stray);
            }
        }
    }
}
