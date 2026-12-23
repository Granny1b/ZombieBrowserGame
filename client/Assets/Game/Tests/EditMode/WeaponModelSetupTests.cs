using System.Collections.Generic;
using System.Linq;
using Game.Core;
using Game.DevTools.Editor;
using Game.Weapons;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Entry = Game.Weapons.WeaponVisualDefinition.Entry;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// A weapon's own model (ADR 012 E6): what is guessed from a model, and that weapons do not get in each other's way. On
    /// models of boxes; the last tests use the owner's packs and are skipped without them.
    /// </summary>
    public sealed class WeaponModelSetupTests
    {
        private const string Own = "weapon.own_gun";
        private readonly List<Object> _created = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _created)
            {
                Object.DestroyImmediate(o);
            }

            _created.Clear();
        }

        private T Track<T>(T o) where T : Object
        {
            _created.Add(o);
            return o;
        }

        private GameObject Model(string name) => Track(new GameObject(name));

        private static GameObject Box(GameObject model, string name, Vector3 centre, Vector3 size, Material material = null)
        {
            var box = GameObject.CreatePrimitive(PrimitiveType.Cube);
            box.name = name;
            box.transform.SetParent(model.transform, false);
            box.transform.localPosition = centre;
            box.transform.localScale = size;
            if (material != null)
            {
                box.GetComponent<MeshRenderer>().sharedMaterial = material;
            }

            return box;
        }

        private GameObject Gun()
        {
            var gun = Model("Gun");
            Box(gun, "Gun_Body", new Vector3(0f, 0.05f, 0.1f), new Vector3(0.05f, 0.1f, 0.6f));
            Box(gun, "Gun_Grip", new Vector3(0f, -0.05f, 0f), new Vector3(0.03f, 0.1f, 0.05f));
            Box(gun, "Gun_Barrel", new Vector3(0f, 0.09f, 0.55f), new Vector3(0.02f, 0.02f, 0.3f));
            Box(gun, "Gun_Slide_01", new Vector3(0.02f, 0.08f, 0.1f), new Vector3(0.02f, 0.02f, 0.1f));
            Box(gun, "Gun_Magazine_01", new Vector3(0f, -0.05f, 0.15f), new Vector3(0.03f, 0.2f, 0.06f));
            return gun;
        }

        private Entry Starter(string id)
        {
            var visuals = Track(ScriptableObject.CreateInstance<WeaponVisualDefinition>());
            WeaponVisualsGenerator.Fill(visuals);
            return visuals.Entries.First(e => e.ModelId == id && !string.IsNullOrEmpty(e.PrefabName));
        }

        private static void Near(Vector3 expected, Vector3 actual, string what) =>
            Assert.Less(Vector3.Distance(expected, actual), 0.002f, $"{what}: expected {expected:F3}, is {actual:F3}");

        // ------------------------------------------------------------------ guesses

        [TestCase("SM_Wep_AssaultRifle_02", "~_Trigger_01 ~_Slide_01 ~_Handle_01 ~_Magazine_01", "~_Slide_01", "", "~_Magazine_01")]
        [TestCase("SM_Wep_SniperRifle_01", "~_Bullets_01 ~_Magazine_01 ~_Magazine_01_Scope_01 ~_Bolt_01", "", "~_Bolt_01", "~_Magazine_01")]
        [TestCase("SM_Wep_Hybrid_02", "~_Slide_01_Magazine_01 ~_Slide_01", "~_Slide_01", "", "~_Slide_01_Magazine_01")]
        [TestCase("SM_Wep_Revolver_01", "~_Cylinder_01 ~_Hammer_01 ~_Cylinder_Spin_01", "", "", "~_Cylinder_Spin_01")]
        [TestCase("SM_Wep_Pistol_02", "SM_Wep_Pistol_Mag_02 SM_Wep_Pistol_Slide_02", "SM_Wep_Pistol_Slide_02", "", "SM_Wep_Pistol_Mag_02")]
        [TestCase("SM_Wep_Shotgun_01", "~_Trigger_01 ~_Handle_01", "", "~_Handle_01", "")]
        [TestCase("SM_Wep_Shotgun_Semi_01", "~_Trigger_01 ~_Trigger_Bolt_01", "", "", "")]
        [TestCase("SM_Wep_Shotgun_UnderOver_01", "~_Leaver_01 ~_Barrels_01", "", "~_Leaver_01", "")]
        [TestCase("SM_Wep_Preset_A_Rifle_03", "~_Slide ~_Mag ~_Trigger ~_Charge", "~_Slide", "", "~_Mag")]
        public void TheMovingParts_AreFoundByTheirNames(string name, string children, string slide, string bolt, string magazine)
        {
            var model = Model(name);
            foreach (var child in children.Split(' '))
            {
                Box(model, child.Replace("~", name), Vector3.zero, Vector3.one);
            }

            var parts = WeaponModelSetup.GuessParts(model);
            Assert.AreEqual(slide.Replace("~", name), parts.Slide, "slide");
            Assert.AreEqual(bolt.Replace("~", name), parts.Bolt, "bolt");
            Assert.AreEqual(magazine.Replace("~", name), parts.Magazine, "magazine");
        }

        [TestCase("SM_Wep_Pistol_Small_01", WeaponModelSetup.Kind.Pistol)]
        [TestCase("SM_Wep_Revolver_Snub_01", WeaponModelSetup.Kind.Pistol)]
        [TestCase("SM_Wep_Revolver_02", WeaponModelSetup.Kind.Rifle)]
        [TestCase("SM_Wep_SubMGun_01", WeaponModelSetup.Kind.Smg)]
        [TestCase("SM_Wep_Preset_A_SMG_01", WeaponModelSetup.Kind.Smg)]
        [TestCase("SM_Wep_MachineGun_01", WeaponModelSetup.Kind.Rifle)]
        [TestCase("SM_Wep_HuntingRifle_01", WeaponModelSetup.Kind.Sniper)]
        [TestCase("SM_Wep_SniperRifle_02", WeaponModelSetup.Kind.Sniper)]
        [TestCase("SM_Wep_Shotgun_Semi_01", WeaponModelSetup.Kind.Shotgun)]
        [TestCase("SM_Wep_Hunting_Knife_01", WeaponModelSetup.Kind.Melee)]
        [TestCase("SM_Wep_Bat_Wood_01", WeaponModelSetup.Kind.Melee)]
        [TestCase("SM_Wep_PipeBomb_01", WeaponModelSetup.Kind.Other)]
        [TestCase("SM_Wep_CrossBow_01", WeaponModelSetup.Kind.Other)]
        public void TheKind_IsGuessedFromTheName(string name, WeaponModelSetup.Kind kind) => Assert.AreEqual(kind, WeaponModelSetup.KindOf(name));

        [TestCase("Pack/Prefabs/Weapons/SM_Wep_Pistol_01.prefab", true)]
        [TestCase("Pack/Prefabs/Weapons/Guns/SM_Wep_Pistol_01.prefab", true)]
        [TestCase("Pack/Prefabs/Weapons/Modular_Presets/SM_Wep_Preset_A_Rifle_01.prefab", true)]
        [TestCase("Pack/Prefabs/Weapons/Modular/Scopes/SM_Wep_Mod_Scope_01.prefab", false)]
        [TestCase("Pack/Prefabs/Weapons/Weapons/SM_Wep_Veh_Turret_01.prefab", false)]
        [TestCase("Pack/Prefabs/Weapons/SM_Wep_Rifle_Scope_01.prefab", false)]
        [TestCase("Pack/Prefabs/Props/SM_Prop_Table_01.prefab", false)]
        public void OnlyCompleteWeapons_AreOffered(string path, bool offered) => Assert.AreEqual(offered, WeaponModelSetup.IsCandidate(path));

        [Test]
        public void TheMuzzle_IsAtTheEndOfTheBarrel() => Near(new Vector3(0f, 0.09f, 0.7f), WeaponModelSetup.GuessMuzzle(Gun()), "muzzle");

        [Test]
        public void ANewGun_GetsItsPartsAndPlaces_AndTheRestFromTheWeaponItWasMadeFrom()
        {
            var from = Starter("weapon.ar_carbine");
            var gun = Gun();
            var notes = new List<string>();
            var made = WeaponModelSetup.Adapt(from, Own, gun, "SomePack", WeaponModelSetup.GuessParts(gun), notes);
            Assert.AreEqual((Own, "Gun", "SomePack"), (made.ModelId, made.PrefabName, made.PackName));
            Assert.AreEqual(("Gun_Slide_01", "", "Gun_Magazine_01"), (made.SlideChild, made.BoltChild, made.MagazineChild));
            Assert.AreEqual((from.Hold, from.KickBack, from.GripPosition), (made.Hold, made.KickBack, made.GripPosition));
            Assert.AreEqual(Vector3.zero, made.ModelOffset);
            Assert.IsEmpty(notes);
            Near(new Vector3(0f, 0.09f, 0.7f), made.MuzzlePosition, "muzzle");
            Near(new Vector3(-0.014f, -0.125f, 0.15f), made.MagazinePosition, "magazine");
            Assert.AreEqual(0f, made.SupportHandPosition.y, 0.002f, "the left hand is right under the body");
            Assert.That(made.SupportHandPosition.z, Is.InRange(0.25f, 0.38f));
        }

        [Test]
        public void AGunWhoseZeroPointIsInItsMiddle_IsMovedToTheHand()
        {
            var gun = Gun();
            foreach (Transform child in gun.transform)
            {
                child.localPosition += new Vector3(0f, 0.5f, -1f);
            }

            var notes = new List<string>();
            var made = WeaponModelSetup.Adapt(Starter("weapon.ar_carbine"), Own, gun, "", WeaponModelSetup.GuessParts(gun), notes);
            Assert.AreEqual(1, notes.Count);
            Near(new Vector3(0f, 0.09f, 0.7f) + new Vector3(0f, 0.5f, -1f) + made.ModelOffset, made.MuzzlePosition, "the muzzle moves along");
            Assert.That(made.MuzzlePosition.z, Is.InRange(0.5f, 0.8f));
        }

        [Test]
        public void ABoltActionWithoutABolt_HasNothingToWork()
        {
            var gun = Model("Plain");
            Box(gun, "Plain_Body", new Vector3(0f, 0.05f, 0.2f), new Vector3(0.05f, 0.2f, 0.8f));
            var made = WeaponModelSetup.Adapt(Starter("weapon.sniper_bolt"), Own, gun, "", WeaponModelSetup.GuessParts(gun), new List<string>());
            Assert.AreEqual((WeaponCycle.None, "", ""), (made.Cycle, made.SlideChild, made.BoltChild));
        }

        // ------------------------------------------------------------------ parts the owner chooses

        private static string Choose(ref Entry entry, GameObject gun, string slide, string bolt, string magazine) =>
            WeaponModelSetup.SetParts(ref entry, gun, new WeaponModelSetup.Parts { Slide = slide, Bolt = bolt, Magazine = magazine });

        private Entry Adapted(string from, GameObject gun) =>
            WeaponModelSetup.Adapt(Starter(from), Own, gun, "", WeaponModelSetup.GuessParts(gun), new List<string>());

        [Test]
        public void AChosenBolt_IsWorkedByHand_AlsoAfterItWasTakenAway()
        {
            var gun = Gun();
            var entry = Adapted("weapon.ar_carbine", gun);
            Box(gun, "Gun_Bolt_01", new Vector3(0.04f, 0.06f, 0.05f), new Vector3(0.04f, 0.02f, 0.02f));
            Assert.IsNull(Choose(ref entry, gun, "Gun_Slide_01", "Gun_Bolt_01", "Gun_Magazine_01"));
            Assert.AreEqual((WeaponCycle.Bolt, "Gun_Bolt_01", "Gun_Slide_01"), (entry.Cycle, entry.BoltChild, entry.SlideChild));
            Assert.Greater(entry.ActionTravel, 0f);
            Near(new Vector3(0.075f, 0.06f, 0.06f), entry.ActionPosition, "the hand is at the bolt");

            entry.ActionTravel = 0.11f;
            var place = entry.ActionPosition;
            Assert.IsNull(Choose(ref entry, gun, "Gun_Slide_01", "", "Gun_Magazine_01"));
            Assert.AreEqual((WeaponCycle.None, ""), (entry.Cycle, entry.BoltChild));
            Near(new Vector3(0.02f, 0.1f, 0.1f), entry.ActionPosition, "the hand is at the slide");
            Assert.IsNull(Choose(ref entry, gun, "Gun_Slide_01", "Gun_Bolt_01", "Gun_Magazine_01"));
            Assert.AreEqual(WeaponCycle.Bolt, entry.Cycle);
            Near(place, entry.ActionPosition, "back at the bolt");
        }

        [Test]
        public void AChosenLever_Swings_AndAChosenSlideJumpsBack()
        {
            var gun = Gun();
            Box(gun, "Gun_Lever_01", new Vector3(0f, -0.04f, 0.03f), new Vector3(0.02f, 0.06f, 0.08f));
            var entry = Adapted("weapon.ar_carbine", gun);
            entry.SlideTravel = 0f; // made from a weapon without a slide
            Assert.IsNull(Choose(ref entry, gun, "Gun_Slide_01", "Gun_Lever_01", ""));
            Assert.AreEqual(WeaponCycle.Lever, entry.Cycle);
            Assert.Less(entry.ActionTravel, -10f, "degrees, down");
            Assert.Greater(entry.SlideTravel, 0f);
            Assert.AreEqual("", entry.MagazineChild);
        }

        [Test]
        public void WhatWasTuned_StaysWhileThePartDoes()
        {
            var gun = Gun();
            var entry = Adapted("weapon.ar_carbine", gun);
            (entry.SlideTravel, entry.ActionPosition, entry.MagazinePosition) = (0.03f, Vector3.one, Vector3.up);
            Assert.IsNull(Choose(ref entry, gun, "Gun_Slide_01", "", "Gun_Magazine_01"));
            Assert.AreEqual((0.03f, Vector3.one, Vector3.up), (entry.SlideTravel, entry.ActionPosition, entry.MagazinePosition));
            Assert.IsNull(Choose(ref entry, gun, "Gun_Slide_01", "", "Gun_Grip"));
            Assert.AreNotEqual(Vector3.up, entry.MagazinePosition, "another magazine is somewhere else");
        }

        [Test]
        public void OnePartForTwoThings_ChangesNothing()
        {
            var gun = Gun();
            var entry = Adapted("weapon.ar_carbine", gun);
            var before = LocalWeaponSetup.CopyNumbers(entry);
            Assert.IsNotEmpty(Choose(ref entry, gun, "Gun_Slide_01", "Gun_Slide_01", "Gun_Magazine_01"));
            Assert.IsNotEmpty(Choose(ref entry, null, "", "", ""), "the model is not on this computer");
            Assert.AreEqual((before, WeaponCycle.None), (LocalWeaponSetup.CopyNumbers(entry), entry.Cycle));
        }

        [Test]
        public void ACopyIsOld_WhenTheNumbersItWasMadeFromChange()
        {
            var entry = Adapted("weapon.ar_carbine", Gun());
            var before = LocalWeaponSetup.CopyNumbers(entry);
            entry.KickBack += 0.01f;
            Assert.AreEqual(before, LocalWeaponSetup.CopyNumbers(entry), "not in the copy");
            entry.ModelOffset.z += 0.01f;
            Assert.AreNotEqual(before, LocalWeaponSetup.CopyNumbers(entry));
            Assert.IsFalse(LocalWeaponSetup.IsOld("weapon.ar_carbine"), "the first weapons have their own tool");
            Assert.IsFalse(LocalWeaponSetup.IsOld(Own), "no such weapon");
        }

        [Test]
        public void AKnifeThatStandsUpright_IsLaidDown_AndHeldInOneHand()
        {
            var knife = Model("Knife");
            Box(knife, "Blade", new Vector3(0f, 0.12f, 0f), new Vector3(0.01f, 0.4f, 0.03f));
            var axe = Starter("weapon.melee_fireaxe");
            var made = WeaponModelSetup.Adapt(axe, Own, knife, "", WeaponModelSetup.GuessParts(knife), new List<string>());
            Assert.IsFalse(made.HasSupportHand);
            var tip = made.ModelOffset + Quaternion.Euler(made.ModelEuler) * new Vector3(0f, 0.32f, 0f);
            Near(new Vector3(0f, 0f, axe.GripPosition.z + 0.32f), tip, "the blade points forward from the hand");
        }

        [Test]
        public void ABatWhoseZeroPointIsItsEnd_IsHeldWithBothHandsOnIt()
        {
            var bat = Model("Bat");
            Box(bat, "Wood", new Vector3(0f, 0f, 0.5f), new Vector3(0.06f, 0.06f, 1f));
            var made = WeaponModelSetup.Adapt(Starter("weapon.melee_fireaxe"), Own, bat, "", WeaponModelSetup.GuessParts(bat), new List<string>());
            Assert.IsTrue(made.HasSupportHand);
            Assert.Less(made.ModelOffset.z, made.SupportHandPosition.z - 0.04f);
            Assert.Greater(made.ModelOffset.z + 1f, made.GripPosition.z);
        }

        [TestCase("Katana", 0.12f)]
        [TestCase("Sledgehammer", 0.5f)]
        public void ASword_IsHeldByItsHandle_AndALongHandleWithTheHandsApart(string name, float apart)
        {
            var model = Model(name);
            Box(model, "Whole", new Vector3(0f, 0f, 0.3f), new Vector3(0.03f, 0.03f, 1f));
            var made = WeaponModelSetup.Adapt(Starter("weapon.melee_fireaxe"), Own, model, "", WeaponModelSetup.GuessParts(model), new List<string>());
            Assert.IsTrue(made.HasSupportHand);
            Assert.Less(made.GripPosition.z - made.SupportHandPosition.z, apart);
            if (name == "Katana")
            {
                Assert.Less(made.GripPosition.z - (made.ModelOffset.z - 0.2f), 0.2f, "the upper hand from the lower end");
            }
            else
            {
                Assert.Greater(made.GripPosition.z - made.SupportHandPosition.z, 0.3f);
            }
        }

        [TestCase(1f)]
        [TestCase(-1f)]
        public void AnAxeThatStandsWithItsBladeToTheSide_GetsTheBladeDown(float side)
        {
            var axe = Model("Axe");
            Box(axe, "Handle", new Vector3(0f, 0.2f, 0f), new Vector3(0.03f, 1f, 0.03f));
            Box(axe, "Blade", new Vector3(side * 0.1f, 0.6f, 0f), new Vector3(0.2f, 0.1f, 0.02f));
            var made = WeaponModelSetup.Adapt(Starter("weapon.melee_fireaxe"), Own, axe, "", WeaponModelSetup.GuessParts(axe), new List<string>());
            var blade = Quaternion.Euler(made.ModelEuler) * new Vector3(side * 0.1f, 0.6f, 0f);
            Near(new Vector3(0f, -0.1f, 0.6f), blade, "in front and down");
        }

        [Test]
        public void AKnifeMadeFromAKnife_IsHeldTheSame()
        {
            var knife = Model("Knife");
            Box(knife, "Whole", new Vector3(0f, 0f, 0.12f), new Vector3(0.01f, 0.03f, 0.4f));
            var parts = WeaponModelSetup.GuessParts(knife);
            var first = WeaponModelSetup.Adapt(Starter("weapon.melee_fireaxe"), Own, knife, "", parts, new List<string>());
            var second = WeaponModelSetup.Adapt(first, Own + "2", knife, "", parts, new List<string>());
            Assert.IsFalse(second.HasSupportHand);
            Near(new Vector3(0f, 0f, first.GripPosition.z), first.ModelOffset, "the hand is at the zero point in the handle");
            Near(first.ModelOffset, second.ModelOffset, "the second knife");
        }

        [Test]
        public void AWrenchWhoseZeroPointIsItsMiddle_IsHeldAtItsEnd()
        {
            var wrench = Model("Wrench");
            Box(wrench, "Whole", Vector3.zero, new Vector3(0.03f, 0.1f, 0.6f));
            var made = WeaponModelSetup.Adapt(Starter("weapon.melee_fireaxe"), Own, wrench, "", WeaponModelSetup.GuessParts(wrench), new List<string>());
            Assert.Less(made.GripPosition.z - (made.ModelOffset.z - 0.3f), 0.1f);
        }

        [TestCase("WoodAxe")]
        [TestCase("Spear")]
        public void ALongHandleMadeFromASword_HasTheHandsWideApartAgain(string name)
        {
            GameObject Long(string called)
            {
                var model = Model(called);
                Box(model, "Whole", Vector3.zero, new Vector3(0.03f, 0.03f, 1f));
                return model;
            }

            var sword = Long("Katana");
            var other = Long(name);
            var first = WeaponModelSetup.Adapt(Starter("weapon.melee_fireaxe"), Own, sword, "", WeaponModelSetup.GuessParts(sword), new List<string>());
            var made = WeaponModelSetup.Adapt(first, Own + "2", other, "", WeaponModelSetup.GuessParts(other), new List<string>());
            Assert.AreEqual(0.34f, made.GripPosition.z - made.SupportHandPosition.z, 0.005f);
            Near(Vector3.zero, made.ModelOffset, "held around its zero point");
        }

        // ------------------------------------------------------------------ weapons beside each other

        [Test]
        public void Regenerating_KeepsTheWeaponsOfTheOwner()
        {
            var visuals = Track(ScriptableObject.CreateInstance<WeaponVisualDefinition>());
            WeaponVisualsGenerator.Fill(visuals);
            var starters = visuals.Entries.Length;
            var own = visuals.Entries[0];
            own.ModelId = Own;
            own.KickPitch = 7f;
            visuals.Entries = visuals.Entries.Append(own).ToArray();
            visuals.Entries[0].KickPitch = 44f;

            WeaponVisualsGenerator.Fill(visuals);
            Assert.AreEqual(starters + 1, visuals.Entries.Length);
            Assert.AreNotEqual(44f, visuals.Entries[0].KickPitch, "the starter weapons come from the generator");
            Assert.IsTrue(visuals.TryFind(Own, own.PrefabName, out var kept));
            Assert.AreEqual(7f, kept.KickPitch);
        }

        [Test]
        public void TwoWeaponsWithTheSamePrefabName_HaveTheirOwnCopies()
        {
            const string prefab = "SM_Wep_Pistol_01";
            var paths = new[] { "weapon.pistol_light", Own, "weapon.own_other" }.Select(id => LocalWeaponSetup.CopyPath(id, prefab)).ToArray();
            Assert.That(paths, Is.Unique);
            Assert.AreEqual(LocalWeaponSetup.WeaponFolder + "/SM_Wep_Pistol_01.prefab", paths[0], "a starter weapon keeps its place");
            Assert.IsTrue(paths.All(p => p.EndsWith("/SM_Wep_Pistol_01.prefab", System.StringComparison.Ordinal)), "the file name is the key in WeaponVisuals.asset");
        }

        [TestCase("Assets/Synty/PolygonMilitary/Prefabs/A.prefab", "PolygonMilitary")]
        [TestCase("Assets/PolygonOld/Prefabs/A.prefab", "PolygonOld")]
        [TestCase("Assets/Synty/A.prefab", null)]
        [TestCase("Assets/Game/Prefabs/A.prefab", null)]
        public void ThePack_IsTheFolderUnderThePaidRoot(string path, string pack) => Assert.AreEqual(pack, LocalAssetRegistrySetup.PackOf(path));

        [Test]
        public void APackName_MustNotBeAPath()
        {
            var visuals = Track(ScriptableObject.CreateInstance<WeaponVisualDefinition>());
            WeaponVisualsGenerator.Fill(visuals);
            visuals.Entries[0].PackName = "PolygonMilitary";
            Assert.IsEmpty(visuals.Validate());
            visuals.Entries[0].PackName = "Synty/PolygonMilitary";
            Assert.AreEqual(1, visuals.Validate().Count);
        }

        [Test]
        public void AFirstWeapon_CanGetAnotherModel_UnderAnIdOfItsOwn()
        {
            var starter = Track(ScriptableObject.CreateInstance<WeaponDefinition>());
            StarterWeaponsGenerator.FillWeapon(starter, "weapon.ar_carbine");
            Assert.IsFalse(WeaponModelSetup.HasOwnModel(starter), "it starts with the look the generator writes");
            var own = WeaponModelSetup.OwnModelId(starter);
            Assert.AreNotEqual(starter.Id, own, "the generator would write over the entries of its own id");
            Assert.IsFalse(WeaponVisualsGenerator.IsStarter(own));
            starter.ModelId = own;
            Assert.IsTrue(WeaponModelSetup.HasOwnModel(starter));
        }

        [Test]
        public void AModelThatIsRefused_ChangesNothing()
        {
            var starter = Track(ScriptableObject.CreateInstance<WeaponDefinition>());
            StarterWeaponsGenerator.FillWeapon(starter, "weapon.ar_carbine");
            var (model, icon) = (starter.ModelId, starter.IconId);
            var result = WeaponModelSetup.Choose(starter, starter, null);
            Assert.IsFalse(result.Done);
            Assert.IsNotEmpty(result.Problems);
            Assert.IsNotNull(WeaponModelSetup.UseLookOf(starter, null));
            Assert.AreEqual((model, icon), (starter.ModelId, starter.IconId));
        }

        // ------------------------------------------------------------------ joining

        [Test]
        public void PartsWithSeveralMaterials_BecomeOneMesh_WithAPieceForEach()
        {
            var shader = Shader.Find("Hidden/Internal-Colored");
            var steel = Track(new Material(shader));
            var glass = Track(new Material(shader));
            var model = Model("Sight");
            Box(model, "A", Vector3.zero, Vector3.one, steel);
            Box(model, "B", Vector3.right * 2f, Vector3.one, glass);
            Box(model, "C", Vector3.right * 4f, Vector3.one, steel);
            var moving = Box(model, "D", Vector3.right * 9f, Vector3.one, glass);
            var hidden = Box(model, "E", Vector3.right * 20f, Vector3.one);
            hidden.SetActive(false);

            var mesh = Track(new Mesh());
            var materials = LocalWeaponSetup.Join(mesh, model.transform, Matrix4x4.identity, new List<Transform> { moving.transform });
            Assert.That(materials, Is.EqualTo(new[] { steel, glass }));
            Assert.AreEqual(2, mesh.subMeshCount);
            Assert.AreEqual((72, 36), (mesh.GetTriangles(0).Length, mesh.GetTriangles(1).Length), "two boxes of steel, one of glass");
            Near(new Vector3(2f, 0f, 0f), mesh.bounds.center, "everything is where it was");
            Assert.AreEqual(5f, mesh.bounds.size.x, 0.01f);
        }

        [Test]
        public void PartsWithOneMaterial_StayOneDrawCall()
        {
            var gun = Gun();
            var mesh = Track(new Mesh());
            Assert.AreEqual(1, LocalWeaponSetup.Join(mesh, gun.transform, Matrix4x4.identity, new List<Transform>()).Count);
            Assert.AreEqual(1, mesh.subMeshCount);
        }

        [Test]
        public void WhatIsWrongWithAModel_IsSaidBeforeItIsUsed()
        {
            Assert.IsEmpty(LocalWeaponSetup.ShapeProblems(Gun(), "Gun_Slide_01", "", "Gun_Magazine_01"));
            Assert.AreEqual(1, LocalWeaponSetup.ShapeProblems(Gun(), "Gun_Bolt_01").Count, "no such part");
            Assert.AreEqual(1, LocalWeaponSetup.ShapeProblems(Gun(), "Gun_Slide_01", "Gun_Slide_01").Count, "one part for two things");
            Assert.AreEqual(1, LocalWeaponSetup.ShapeProblems(Model("Empty")).Count);
            Assert.IsNotEmpty(LocalWeaponSetup.Problems(Gun()), "not from a pack");
            Assert.IsNotEmpty(LocalWeaponSetup.Problems(null));
        }

        // ------------------------------------------------------------------ with the owner's packs

        private static IEnumerable<(Entry Entry, GameObject Copy)> LocalGuns()
        {
            foreach (var entry in WeaponVisualsGenerator.Ensure().Entries)
            {
                var asset = AssetRegistry.Resolve(entry.ModelId, null);
                if (!string.IsNullOrEmpty(entry.PrefabName) && entry.Hold != WeaponHold.TwoHandedMelee && asset != null && asset.Prefab != null &&
                    asset.Prefab.name == entry.PrefabName)
                {
                    yield return (entry, asset.Prefab);
                }
            }
        }

        [Test]
        public void TheGuessedMuzzle_IsWhereItWasPutByHand()
        {
            var guns = LocalGuns().Where(g => WeaponVisualsGenerator.IsStarter(g.Entry.ModelId)).ToList();
            if (guns.Count == 0)
            {
                Assert.Ignore("no local weapon models on this machine");
            }

            foreach (var (entry, copy) in guns)
            {
                Assert.Less(Vector3.Distance(entry.MuzzlePosition, WeaponModelSetup.GuessMuzzle(copy)), 0.02f, entry.ModelId);
            }
        }

        [Test]
        public void EveryModelOffered_CanBeUsed()
        {
            var candidates = WeaponModelSetup.Candidates();
            if (candidates.Count == 0)
            {
                Assert.Ignore("no packs on this machine");
            }

            Assert.That(candidates.Select(c => c.Path), Is.Unique);
            foreach (var candidate in candidates.Where(c => c.Kind != WeaponModelSetup.Kind.Other))
            {
                var prefab = candidate.Load();
                var parts = WeaponModelSetup.GuessParts(prefab);
                Assert.IsEmpty(LocalWeaponSetup.Problems(prefab, parts.Slide, parts.Bolt, parts.Magazine), candidate.Path);
            }
        }

        [Test]
        public void ASquareOrNothing_IsNoIcon()
        {
            var (full, none) = (Color.black, Color.clear);
            Assert.IsTrue(LocalHudSetup.IsPicture(new[] { none, none, none, none, full, none, none, none, none }));
            Assert.IsFalse(LocalHudSetup.IsPicture(Enumerable.Repeat(full, 9).ToArray()), "a black square");
            Assert.IsFalse(LocalHudSetup.IsPicture(new[] { none, none, none, none, full, none, none, none, full }), "a black piece behind it");
            Assert.IsFalse(LocalHudSetup.IsPicture(Enumerable.Repeat(none, 9).ToArray()));
        }

        [Test]
        public void AnIcon_ShowsTheWeapon_AndNothingAroundIt()
        {
            var gun = LocalGuns().Select(g => g.Copy).FirstOrDefault();
            if (gun == null || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                Assert.Ignore("needs a local weapon model and graphics");
            }

            var picture = Track(new Texture2D(2, 2));
            Assert.IsTrue(picture.LoadImage(LocalHudSetup.RenderIcon(gun)));
            var pixels = picture.GetPixels32();
            Assert.AreEqual(0, pixels[0].a, "the corner is empty");
            var share = pixels.Count(p => p.a > 200) / (float)pixels.Length;
            Assert.That(share, Is.InRange(0.04f, 0.7f), "the weapon fills part of the picture");
        }
    }
}
