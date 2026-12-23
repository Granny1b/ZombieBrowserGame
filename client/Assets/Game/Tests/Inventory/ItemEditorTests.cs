using System.Collections.Generic;
using System.Linq;
using Game.DevTools.WeaponCreator;
using Game.Inventory.Editor;
using Game.Weapons;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Inventory.Tests
{
    /// <summary>The Item Editor without its window (ADR 030): numbers in plain units, new items, problems in words.</summary>
    public sealed class ItemEditorTests
    {
        private readonly List<Object> _made = new List<Object>();
        private ItemCatalogDefinition _items;
        private WeaponCatalog _weapons;

        [SetUp]
        public void CopyTheCatalog()
        {
            var (items, weapons) = ItemContentGenerator.LoadItems();
            _weapons = weapons;
            _items = Made(Object.Instantiate(items));
            _items.Items = _items.Items.Select(i => Made(Object.Instantiate(i))).ToArray();
        }

        [TearDown]
        public void CleanUp()
        {
            foreach (var made in _made.Where(m => m != null))
            {
                Object.DestroyImmediate(made);
            }

            _made.Clear();
        }

        private T Made<T>(T thing) where T : Object
        {
            _made.Add(thing);
            return thing;
        }

        private ItemDefinition Item(string id) => _items.Items.First(i => i.Id == id);

        [Test]
        public void EveryNumber_ComesBackAsItWasTyped_AndStaysInsideWhatTheGameTakes()
        {
            foreach (var item in _items.Items.Where(i => ItemFields.Kinds.Contains(i.Category)))
            {
                foreach (var field in ItemFields.For(item))
                {
                    var was = field.Get(item);
                    field.Set(item, was);
                    Assert.That(field.Get(item), Is.EqualTo(was).Within(0.0001f), $"{item.Id} {field.Name}");
                    field.Set(item, float.NaN);
                    Assert.That(field.Get(item), Is.EqualTo(was).Within(0.0001f));
                    foreach (var far in new[] { float.MinValue, float.MaxValue })
                    {
                        field.Set(item, far);
                        Assert.That(_items.Validate(_weapons), Is.Empty, $"{item.Id} {field.Name} {far}");
                    }

                    field.Set(item, was);
                }
            }
        }

        [Test]
        public void AVest_HasNoUseTime_AndABandageNoPlaces()
        {
            var vest = ItemFields.For(Item("armor.vest_light")).Select(f => f.Name).ToList();
            var bandage = ItemFields.For(Item("med.bandage")).Select(f => f.Name).ToList();
            Assert.That(vest, Does.Contain("Stops").And.Not.Contain("Using it takes"));
            Assert.That(bandage, Does.Contain("Using it takes").And.Not.Contain("More places"));
        }

        [TestCase("med.medkit", "Big medkit", "med.big_medkit")]
        [TestCase("helmet.combat", "Old hat", "helmet.old_hat")]
        [TestCase("drink.water", " Cola ", "drink.cola")]
        public void ANewItem_IsACopyAtTheEndOfTheList(string sourceId, string name, string id)
        {
            var before = _items.Items.ToArray();
            var source = Item(sourceId);
            var paths = new List<string>();
            var item = ItemCreation.Make(_items, ItemCreation.TakenIds(_items), name, source, (asset, path) =>
            {
                Made(asset);
                paths.Add(path);
            });
            Assert.That((item.Id, item.DisplayName, item.Category), Is.EqualTo((id, name.Trim(), source.Category)));
            Assert.That(_items.Items, Is.EqualTo(before.Append(item)), "the place is a number on the wire");
            Assert.That(_items.Validate(_weapons), Is.Empty);
            Assert.That(paths, Is.EqualTo(new[] { $"{ItemContentGenerator.Folder}/{id}.asset" }));
            Assert.That(ItemFields.Summary(item), Is.EqualTo(ItemFields.Summary(source)));
        }

        [TestCase("", false)]
        [TestCase("?", false)]
        [TestCase("Medkit", false)]
        [TestCase("Pills", true)]
        public void ANameThatCannotBeUsed_IsExplained(string name, bool works) =>
            Assert.That(ItemCreation.NameProblem(name, ItemCategory.Medical, ItemCreation.TakenIds(_items)) == null, Is.EqualTo(works));

        [Test]
        public void AProblem_IsSaidOnItsItem_WithoutTheWordsOfTheCode()
        {
            Item("med.medkit").UseSeconds = 0f;
            var problems = ItemCreation.Problems(_items, _weapons, Item("med.medkit"));
            Assert.That(problems, Has.Count.EqualTo(1));
            Assert.That(problems[0], Does.Not.Contain("med.").And.Not.Contain("tick"));
            Assert.That(ItemCreation.Problems(_items, _weapons, Item("food.beans")), Is.Empty);
        }

        [Test]
        public void WhatCameWithTheGame_CannotBeDeleted()
        {
            foreach (var item in ItemContentGenerator.LoadItems().Items.Items.Where(i => i.Id == "food.beans" || i.Id == "helmet.combat"))
            {
                Assert.That(ItemCreation.WhyNotDelete(item), Does.Contain(ItemCreation.Name(item)));
            }
        }
    }
}
