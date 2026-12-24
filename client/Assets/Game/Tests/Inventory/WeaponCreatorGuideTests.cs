using System;
using System.Collections.Generic;
using System.Linq;
using Game.DevTools.Editor;
using Game.DevTools.WeaponCreator;
using Game.Inventory.Editor;
using Game.Net;
using Game.Net.Combat;
using Game.Weapons;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;
using State = Game.DevTools.WeaponCreator.WeaponChecklist.State;

namespace Game.Inventory.Tests
{
    /// <summary>
    /// The second round of the Weapon Creator (ADR 030): starts for a new weapon, the list of what is missing, comparing, the
    /// weapon list and new ammo. On weapons with the numbers of the code, in memory: the owner's own numbers may be anything.
    /// </summary>
    public sealed class WeaponCreatorGuideTests
    {
        private readonly List<Object> _made = new List<Object>();

        private WeaponCatalog _weapons;
        private ItemCatalogDefinition _items;

        [SetUp]
        public void MakeTheCatalogs()
        {
            var (items, weapons) = ItemContentGenerator.LoadItems();
            _items = Made(Object.Instantiate(items));
            _weapons = Made(Object.Instantiate(weapons));
            _weapons.Weapons = StarterWeaponsGenerator.WeaponIds.Select(id =>
            {
                var weapon = Made(ScriptableObject.CreateInstance<WeaponDefinition>());
                StarterWeaponsGenerator.FillWeapon(weapon, id);
                return weapon;
            }).ToArray();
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

        private WeaponDefinition Weapon(string id) => _weapons.FindWeapon("weapon." + id);

        // ------------------------------------------------------------------ starts

        private static IEnumerable<string> StartNames() => WeaponStarts.All.Select(s => s.Name);

        [TestCaseSource(nameof(StartNames))]
        public void EveryStart_GivesAWeaponTheGameAccepts(string name)
        {
            var start = WeaponStarts.All.Single(s => s.Name == name);
            var source = WeaponStarts.Source(_weapons, start);
            Assert.That(source, Is.Not.Null, start.SourceId);
            var before = JsonUtility.ToJson(source);
            var copy = Made(Object.Instantiate(source));
            WeaponStarts.Apply(_weapons, start, copy);
            Assert.That(copy.Class, Is.EqualTo(start.Class), "the kind the owner clicked");
            Assert.That(copy.Validate(_weapons.BakeRules(), copy.IsMelee ? null : _weapons.FindAmmo(copy.AmmoId)).Select(WeaponWords.Plain), Is.Empty);
            Assert.That(copy.FireModes.Has(copy.DefaultFireMode) || copy.IsMelee);
            Assert.That(WeaponStarts.Summary(_weapons, start), Does.Contain("to kill"));
            Assert.That(JsonUtility.ToJson(source), Is.EqualTo(before), "the weapon it starts from stays as it is");
        }

        [Test]
        public void EveryKind_HasAStart()
        {
            foreach (var type in WeaponWords.Types)
            {
                Assert.That(WeaponStarts.For(type), Is.Not.Empty, WeaponWords.Type(type));
            }
        }

        [Test]
        public void AStart_WithAmmoTheGameLost_KeepsTheAmmoOfItsSource()
        {
            _weapons.Ammo = _weapons.Ammo.Where(a => a.Id != "ammo.9mm").ToArray();
            var start = WeaponStarts.All.Single(s => s.Name == "Submachine gun");
            var copy = Made(Object.Instantiate(WeaponStarts.Source(_weapons, start)));
            var ammo = copy.AmmoId;
            WeaponStarts.Apply(_weapons, start, copy);
            Assert.That(copy.AmmoId, Is.EqualTo(ammo));
        }

        [Test]
        public void StartingWithAWayOfFiring_AlsoGivesItToTheWeapon()
        {
            var pump = Weapon("shotgun_pump");
            WeaponEdits.StartWith(pump, FireMode.Auto);
            Assert.That(pump.FireModes.Has(FireMode.Auto));
            Assert.That(pump.DefaultFireMode, Is.EqualTo(FireMode.Auto));
        }

        // ------------------------------------------------------------------ what is missing

        private static WeaponChecklist.Facts Finished() => new WeaponChecklist.Facts
        {
            HasOwnModel = true, HasIcon = true, KnowsSounds = true, HasOwnSounds = true, MissingSounds = Array.Empty<string>(), LootLists = 2, WasTried = true,
        };

        private static State StateOf(WeaponChecklist.Facts facts, string step) => WeaponChecklist.Steps(facts).Single(s => s.Name == step).State;

        [Test]
        public void AFinishedWeapon_MissesNothing() => Assert.That(WeaponChecklist.Steps(Finished()).Select(s => s.State), Is.All.EqualTo(State.Done));

        [Test]
        public void EachThingThatIsMissing_IsNamed()
        {
            var facts = Finished();
            (facts.Problems, facts.HandsOf, facts.HasIcon, facts.LootLists, facts.AmmoNobodyFinds, facts.WasTried) = (2, "Carbine", false, 0, ".300", false);
            facts.MissingSounds = new[] { "shot" };
            var missing = WeaponChecklist.Steps(facts).Where(s => s.State == State.Missing).ToList();
            Assert.That(missing.Select(s => s.Name), Is.EqualTo(new[] { "Numbers", "Hands", "Picture", "Sounds", "Finding it", "Finding ammo", "Trying it" }));
            Assert.That(missing.Single(s => s.Page == null).Name, Is.EqualTo("Trying it"));
            Assert.That(missing.Single(s => s.Name == "Hands").Text, Does.Contain("Carbine"));
        }

        [Test]
        public void ALookOrSoundOfAnotherWeapon_CanStay()
        {
            var facts = Finished();
            (facts.HasOwnModel, facts.LooksLike, facts.HasOwnSounds) = (false, "Carbine", false);
            Assert.That(StateOf(facts, "Model"), Is.EqualTo(State.CanStay));
            Assert.That(StateOf(facts, "Sounds"), Is.EqualTo(State.CanStay));
            Assert.That(WeaponChecklist.Steps(facts).Any(s => s.Name == "Hands"), Is.False, "they are the other weapon's");
        }

        [Test]
        public void HandsAreCopied_UntilTheyAreMoved()
        {
            var visuals = Made(ScriptableObject.CreateInstance<WeaponVisualDefinition>());
            WeaponVisualsGenerator.Fill(visuals);
            var mine = visuals.Entries.First(e => e.ModelId == "weapon.ar_carbine" && !string.IsNullOrEmpty(e.PrefabName));
            (mine.ModelId, mine.PrefabName) = ("weapon.mine", "Mine");
            Assert.That(WeaponChecklist.HandsOf(_weapons, visuals, mine), Is.EqualTo(WeaponWords.Name(Weapon("ar_carbine"))));
            mine.GripPosition += new Vector3(0f, 0.001f, 0f);
            Assert.That(WeaponChecklist.HandsOf(_weapons, visuals, mine), Is.Null);
        }

        // ------------------------------------------------------------------ comparing

        private List<WeaponComparison.Row> Rows(HitTarget target, params string[] ids) =>
            WeaponComparison.Rows(_weapons, ids.Select(Weapon).ToList(), target, w => 1000);

        [Test]
        public void TheTable_HasAValueForEachWeapon_AndMarksTheBest()
        {
            var rows = Rows(HitTarget.Body, "pistol_light", "ar_battle", "sniper_bolt");
            Assert.That(rows.All(r => r.Values.Length == 3 && r.IsBest.Length == 3));
            Assert.That(rows.Single(r => r.Name == "Damage at 80 m").IsBest, Is.EqualTo(new[] { false, false, true }));
            Assert.That(rows.Single(r => r.Name == "Time to kill at 10 m").IsBest, Is.EqualTo(new[] { false, true, false }));
            Assert.That(rows.Single(r => r.Name == "Weight").IsBest, Has.None.True, "all the same: nobody is best");
            Assert.That(Rows(HitTarget.Body, "melee_fireaxe").Any(r => r.Name == "Reach"));
        }

        [Test]
        public void TheNumbers_AgainstAVest_AreTheOnesOfTheServer()
        {
            var vest = new HitTarget(HitboxRegion.Torso, 400, "vest");
            var weapon = Weapon("ar_carbine");
            var ammo = _weapons.FindAmmo(weapon.AmmoId);
            var settings = weapon.Bake(_weapons.BakeRules(), ammo);
            var expected = DamageModel.HitCentiHp(settings, HitboxRegion.Torso, 1000, 400) / 100f;
            Assert.That(new WeaponNumbers(_weapons, weapon, vest).Damage(1000), Is.EqualTo(expected).Within(0.001f));
            Assert.That(expected, Is.LessThan(new WeaponNumbers(_weapons, weapon).Damage(1000)));
        }

        [Test]
        public void TheTargets_AreTheVestsOfTheGame_AndAHelmetOnlyCountsWhenHeadshotsDoNotKill()
        {
            var vests = _items.Items.Count(i => i.Category == ItemCategory.Armor && i.ArmorPermille > 0);
            var helmets = _items.Items.Count(i => i.Category == ItemCategory.Helmet && i.ArmorPermille > 0);
            var kill = HitTargets.All(_items.Items, headshotsKill: true);
            var hurt = HitTargets.All(_items.Items, headshotsKill: false);
            Assert.That(kill.Count(t => t.Region == HitboxRegion.Torso), Is.EqualTo(vests + 1));
            Assert.That(kill.Count(t => t.Region == HitboxRegion.Head), Is.EqualTo(1));
            Assert.That(hurt.Count(t => t.Region == HitboxRegion.Head), Is.EqualTo(helmets + 1));
            Assert.That(hurt.Select(t => t.Name), Is.Unique);
        }

        // ------------------------------------------------------------------ the list

        [TestCase("", 7)]
        [TestCase("pistol", 2)]
        [TestCase("no such thing", 0)]
        public void TheSearch_LooksAtNameTypeAndAmmo(string search, int count) =>
            Assert.That(WeaponList.Show(_weapons, search, WeaponList.Order.Type), Has.Count.EqualTo(count));

        [Test]
        public void TheList_CanBeSorted()
        {
            Assert.That(First(WeaponList.Order.Strongest).Id, Is.EqualTo("weapon.shotgun_pump").Or.EqualTo("weapon.sniper_bolt"));
            Assert.That(First(WeaponList.Order.Newest), Is.SameAs(_weapons.Weapons.Last()));
            Assert.That(WeaponList.Show(_weapons, null, WeaponList.Order.Name).Select(WeaponWords.Name), Is.Ordered.Using((IComparer<string>)StringComparer.CurrentCultureIgnoreCase));
            Assert.That(WeaponList.Orders.Select(WeaponList.Say), Is.Unique);

            WeaponDefinition First(WeaponList.Order order) => WeaponList.Show(_weapons, string.Empty, order)[0];
        }

        // ------------------------------------------------------------------ ammo

        [Test]
        public void NewAmmo_GoesToTheEndOfBothLists_AndLeavesTheOthersAlone()
        {
            var (ammoBefore, itemsBefore) = (_weapons.Ammo.ToArray(), _items.Items.ToArray());
            var source = _weapons.FindAmmo("ammo.762");
            var was = JsonUtility.ToJson(source);
            var paths = new List<string>();
            var made = AmmoCreation.Make(_weapons, _items, AmmoCreation.TakenIds(_weapons, _items), " .300 Test ", source, (asset, path) =>
            {
                Made(asset);
                paths.Add(path);
            });
            Assert.That((made.Id, made.DisplayName), Is.EqualTo(("ammo.300_test", ".300 Test")));
            Assert.That(_weapons.Ammo, Is.EqualTo(ammoBefore.Append(made)), "the place is a number on the wire");
            Assert.That(_items.Items.Take(itemsBefore.Length), Is.EqualTo(itemsBefore));
            var item = _items.Items.Last();
            Assert.That((item.Id, item.Category, item.DisplayName), Is.EqualTo((made.Id, ItemCategory.Ammo, made.DisplayName)));
            Assert.That(item.MaxStack, Is.EqualTo(AmmoCreation.Item(_items, "ammo.762").MaxStack));
            Assert.That(paths, Is.Unique.And.Count.EqualTo(2));
            Assert.That(JsonUtility.ToJson(source), Is.EqualTo(was));

            var weapon = Weapon("ar_battle");
            weapon.AmmoId = made.Id;
            Assert.That(weapon.Validate(_weapons.BakeRules(), made), Is.Empty);
            Assert.That(AmmoCreation.WhyNotDelete(_weapons, made), Does.Contain(WeaponWords.Name(weapon)), "a weapon needs it");
        }

        [TestCase("...", false)]
        [TestCase("9mm", false)]
        [TestCase(".300 Test", true)]
        public void AnAmmoName_ThatCannotBeUsed_IsExplained(string name, bool works) =>
            Assert.That(AmmoCreation.NameProblem(name, AmmoCreation.TakenIds(_weapons, _items)) == null, Is.EqualTo(works));

        [Test]
        public void WhatIsInAMissionsCrate_IsNeeded()
        {
            Assert.That(ItemCreation.WhyAMissionNeedsIt("ammo.12g", "Shells"), Does.Contain("mission.").And.Contain("Shells"));
            Assert.That(ItemCreation.WhyAMissionNeedsIt("ammo.300_test", ".300"), Is.Null);
        }

        [Test]
        public void TheAmmoOfTheGame_CannotBeDeleted()
        {
            foreach (var ammo in _weapons.Ammo)
            {
                Assert.That(AmmoCreation.WhyNotDelete(_weapons, ammo), Is.Not.Null, ammo.Id);
            }
        }
    }
}
