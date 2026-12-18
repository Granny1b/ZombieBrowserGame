using System.Collections.Generic;
using System.Linq;
using Game.UI;
using NUnit.Framework;
using Object = UnityEngine.Object;

namespace Game.Inventory.Tests
{
    /// <summary>
    /// ADR 023 D13 and S7 in the inventory screen: a right-click on something to use asks the server to use one, and the
    /// tooltip says what a use does. The use values are set here: the committed assets are the owner's.
    /// </summary>
    public sealed class InventoryUseTests
    {
        private readonly List<Object> _made = new List<Object>();
        private ItemContent _content;
        private ClientInventory _inventory;

        private int Item(string id) => _content.Catalog.IndexOf(id);

        [SetUp]
        public void SetUp()
        {
            var committed = TestMatch.Content;
            var catalog = Object.Instantiate(ItemCatalogDefinition.Load());
            _made.Add(catalog);
            catalog.Items = catalog.Items.Select(item =>
            {
                if (item == null || item.Id != "med.bandage" && item.Id != "food.beans")
                {
                    return item;
                }

                var copy = Object.Instantiate(item);
                _made.Add(copy);
                var bandage = item.Id == "med.bandage";
                copy.Usable = true;
                copy.UseSeconds = bandage ? 3f : 2.5f;
                copy.HealHp = bandage ? 5 : 0;
                copy.StopsBleeding = bandage;
                copy.FoodPercent = bandage ? 0 : 35;
                copy.WaterPercent = 0;
                return copy;
            }).ToArray();
            _content = new ItemContent(catalog, committed.Weapons);
            _inventory = new ClientInventory();
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _made)
            {
                if (o != null)
                {
                    Object.DestroyImmediate(o);
                }
            }

            _made.Clear();
        }

        private static ItemView View(int item, uint handle = 7u, int quantity = 2) =>
            new ItemView { Handle = handle, Item = item, Quantity = quantity };

        [Test]
        public void ARightClick_InTheBackpack_UsesOne()
        {
            var plan = InventoryActions.Transfer(_inventory, _content, new ItemSpot(ItemArea.Backpack, 3), View(Item("med.bandage")), false);

            Assert.That((plan.Valid, plan.Kind, plan.Handle, plan.Amount), Is.EqualTo((true, InventoryRequestKind.Use, 7u, 1)));
        }

        [Test]
        public void ARightClick_WithACrateOpen_StillPutsItIn()
        {
            var plan = InventoryActions.Transfer(_inventory, _content, new ItemSpot(ItemArea.Backpack, 3), View(Item("food.beans")), true);

            Assert.That(plan.Kind, Is.Not.EqualTo(InventoryRequestKind.Use));
        }

        [Test]
        public void OnlyWhatAUseDoesSomethingWith_IsUsed()
        {
            Assert.That(InventoryActions.CanUse(_content.Catalog[Item("med.bandage")]));
            Assert.That(InventoryActions.CanUse(_content.Catalog[Item("food.beans")]));
            Assert.That(InventoryActions.CanUse(_content.Catalog[Item("ammo.9mm")]), Is.False);
            Assert.That(InventoryActions.CanUse(_content.Catalog[Item("armor.vest_light")]), Is.False);
            Assert.That(InventoryActions.CanUse(new ItemSettings { Id = "misc.old", Usable = true }), Is.False, "no effect: it would only be thrown away");
            Assert.That(InventoryActions.CanUse(null), Is.False);
            Assert.That(InventoryActions.Use(default).Valid, Is.False);
        }

        [Test]
        public void TheTooltip_SaysWhatAUseDoes()
        {
            Assert.That(InventoryActions.Describe(_content, View(Item("med.bandage"))),
                Is.EqualTo("Stops bleeding, +5 HP\nTakes 3 s, you can walk"));
            Assert.That(InventoryActions.Describe(_content, View(Item("food.beans"))),
                Is.EqualTo("+35 % food\nTakes 2.5 s, you can walk"));
            Assert.That(InventoryActions.UseEffect(new ItemSettings { Usable = true, WaterPermille = 405 }), Is.EqualTo("+40.5 % water"));
            Assert.That(InventoryActions.Seconds(45), Is.EqualTo("1.5"));
        }
    }
}
