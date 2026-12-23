using System.Collections.Generic;
using System.Linq;
using Game.DevTools.WeaponCreator;
using Game.Inventory.Editor;
using Game.Net.Combat;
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
        public void WeaponParts_AreInTheEditor_ButNewOnesCannotBeMadeThere()
        {
            Assert.That(ItemFields.Kinds, Does.Contain(ItemCategory.Attachment));
            Assert.That(ItemFields.Kind(ItemCategory.Attachment), Is.EqualTo("Weapon parts"));
            Assert.That(_items.Items.Where(i => i.Category == ItemCategory.Attachment).Select(i => i.Id), Is.Not.Empty.And.All.StartsWith(ItemFields.Prefix(ItemCategory.Attachment)));
            Assert.That(ItemCreation.NameProblem("Other silencer", ItemCategory.Attachment, new string[0]), Is.EqualTo(ItemCreation.NoNewParts));
            foreach (var item in _items.Items.Where(i => i.Category == ItemCategory.Attachment))
            {
                Assert.That(ItemCreation.Problems(_items, _weapons, item), Is.Empty, item.Id);
            }
        }

        [Test]
        public void EveryNumberOfAPart_HasAFieldOfItsOwn()
        {
            var part = Made(ScriptableObject.CreateInstance<AttachmentDefinition>());
            var numbers = typeof(AttachmentEffects).GetFields().Where(f => f.FieldType == typeof(int)).ToList();
            Assert.That(PartField.All.Count, Is.EqualTo(numbers.Count));
            for (var i = 0; i < PartField.All.Count; i++)
            {
                PartField.All[i].Set(part, i + 1);
                Assert.That(PartField.All[i].Get(part), Is.EqualTo(i + 1).Within(0.0001f));
                PartField.All[i].Set(part, float.NaN);
            }

            var values = numbers.Select(f => (int)f.GetValue(part.Effects)).ToList();
            Assert.That(values, Is.Unique.And.None.EqualTo(0), "each field has a number of its own");
        }

        [Test]
        public void EveryPageOfTheCreatorAndTheItemEditor_CanBeDrawn()
        {
            var creator = ScriptableObject.CreateInstance<WeaponCreatorWindow>();
            var editor = ScriptableObject.CreateInstance<ItemEditorWindow>();
            try
            {
                const System.Reflection.BindingFlags own = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                typeof(WeaponCreatorWindow).GetMethod("CreateGUI", own).Invoke(creator, null);
                foreach (var weapon in _weapons.Weapons)
                {
                    creator.Select(weapon.Id);
                    foreach (WeaponCreatorWindow.Tab tab in System.Enum.GetValues(typeof(WeaponCreatorWindow.Tab)))
                    {
                        Assert.DoesNotThrow(() => creator.ShowTab(tab), $"{weapon.Id} {tab}");
                    }
                }

                typeof(ItemEditorWindow).GetMethod("CreateGUI", own).Invoke(editor, null);
                foreach (var item in _items.Items.Where(i => ItemFields.Kinds.Contains(i.Category)))
                {
                    Assert.DoesNotThrow(() => editor.Select(item.Id), item.Id);
                }
            }
            finally
            {
                Object.DestroyImmediate(creator);
                Object.DestroyImmediate(editor);
            }
        }

        [Test]
        public void APlaceOnAWeapon_ShowsWhatFits_AndGetsASpotOnce()
        {
            var parts = AttachmentCatalog.Load();
            var weapon = Made(Object.Instantiate(_weapons.Weapons.First(w => !w.IsMelee)));
            var visuals = Made(Object.Instantiate(parts.Visuals));
            weapon.ModelId = "weapon.with_a_new_model";
            var look = new WeaponVisualDefinition.Entry { MuzzlePosition = new Vector3(0f, 0.1f, 0.6f), SupportHandPosition = new Vector3(0f, 0.05f, 0.4f), HasSupportHand = true };
            foreach (var place in WeaponPlaces.All)
            {
                WeaponPlaces.Set(weapon, place, false);
                Assert.That(WeaponPlaces.Fitting(parts, weapon, place).All(p => p.Slot == place), Is.True);
                Assert.That(WeaponPlaces.Has(weapon, place), Is.False, "asking changes nothing");
                WeaponPlaces.Set(weapon, place, true);
                Assert.That(WeaponPlaces.Fitting(parts, weapon, place), Is.EquivalentTo(parts.Attachments.Where(p => p.Slot == place && p.Fits(weapon))));
                Assert.That(WeaponPlaces.AddSpot(visuals, weapon.ModelId, place, look), Is.True);
                Assert.That(WeaponPlaces.AddSpot(visuals, weapon.ModelId, place, look), Is.False);
                Assert.That(WeaponPlaces.Name(place), Is.Not.EqualTo(place.ToString()).Or.EqualTo("Magazine").Or.EqualTo("Stock"));
            }

            Assert.That(visuals.Validate(parts), Is.Empty);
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
