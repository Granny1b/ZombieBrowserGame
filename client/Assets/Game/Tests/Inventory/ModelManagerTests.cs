using System.Collections.Generic;
using System.Linq;
using Game.Core;
using Game.DevTools.Editor;
using Game.DevTools.ModelManager;
using Game.Inventory.Editor;
using Game.Weapons;
using Game.Zombies;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Inventory.Tests
{
    /// <summary>
    /// The Model Manager without its window (ADR 030): the list, what fits where, and choices that outlive the local setups.
    /// Everything is made in memory: the owner's own choices are never read or written.
    /// </summary>
    public sealed class ModelManagerTests
    {
        private readonly List<Object> _made = new List<Object>();

        [TearDown]
        public void CleanUp()
        {
            foreach (var made in _made.Where(m => m != null))
            {
                Object.DestroyImmediate(made);
            }

            _made.Clear();
            AssetRegistry.ResetLocalOverrideCache();
        }

        private T Made<T>(T thing) where T : Object
        {
            _made.Add(thing);
            return thing;
        }

        private GameObject Model(string name) => Made(new GameObject(name));

        private GameObject Shape(PrimitiveType type, Transform parent = null)
        {
            var shape = GameObject.CreatePrimitive(type);
            shape.transform.SetParent(parent, false);
            return parent == null ? Made(shape) : shape;
        }

        private static ModelChoices.Placement At(float up, float scale = 1f) => new ModelChoices.Placement { Offset = Vector3.up * up, Scale = scale };

        private static AssetRegistry.Entry Entry(string id, GameObject prefab, float scale = 1f) => new AssetRegistry.Entry { Id = id, Prefab = prefab, Scale = scale };

        // ------------------------------------------------------------------ choices that last

        [Test]
        public void AChoice_GoesIn_AndTheSetupsOwnIsTheWayBack()
        {
            var (registry, choices) = (Made(ScriptableObject.CreateInstance<AssetRegistry>()), Made(ScriptableObject.CreateInstance<ModelChoices>()));
            var (own, chosen) = (Model("own"), Model("chosen"));
            var controller = Made(new UnityEditor.Animations.AnimatorController());
            var entry = Entry("prop.stash", own, 2f);
            entry.Controller = controller;
            registry.Set(entry);
            choices.Choices.Add(new ModelChoices.Choice { Id = "prop.stash", Model = new ModelChoices.Source("chosen", "Pack"), Place = At(0.5f, 3f) });

            Assert.That(ModelSwitch.Apply(choices, registry, _ => new ModelSwitch.Look { Prefab = chosen }), Is.True);

            Assert.That(registry.TryGet("prop.stash", out var now), Is.True);
            Assert.That(now.Prefab, Is.SameAs(chosen));
            Assert.That((now.Offset, now.Scale), Is.EqualTo((Vector3.up * 0.5f, 3f)));
            Assert.That(now.Controller, Is.SameAs(controller), "only the look changes");
            Assert.That(choices.Choices[0].Own.Listed, Is.True);
            Assert.That(choices.Choices[0].Own.Place.Scale, Is.EqualTo(2f));
        }

        [Test]
        public void AChoice_HoldsAfterASetupRanAgain()
        {
            var (registry, choices) = (Made(ScriptableObject.CreateInstance<AssetRegistry>()), Made(ScriptableObject.CreateInstance<ModelChoices>()));
            var (own, newer, chosen) = (Model("own"), Model("newer"), Model("chosen"));
            registry.Set(Entry("prop.stash", own));
            choices.Choices.Add(new ModelChoices.Choice { Id = "prop.stash", Model = new ModelChoices.Source("chosen", "Pack") });
            ModelSwitch.Look Find(ModelChoices.Choice _) => new ModelSwitch.Look { Prefab = chosen };
            ModelSwitch.Apply(choices, registry, Find);

            Assert.That(ModelSwitch.Apply(choices, registry, Find), Is.False, "nothing to do the second time");
            Assert.That(choices.Choices[0].Own.Place.Scale, Is.EqualTo(1f));

            registry.Set(Entry("prop.stash", newer, 4f)); // what a setup does
            Assert.That(ModelSwitch.Apply(choices, registry, Find), Is.True);

            registry.TryGet("prop.stash", out var now);
            Assert.That(now.Prefab, Is.SameAs(chosen));
            Assert.That(choices.Choices[0].Own.Place.Scale, Is.EqualTo(4f), "the way back is the setup's newest");
        }

        [Test]
        public void ASecondChoice_KeepsTheSetupsOwnAsTheWayBack()
        {
            var (registry, choices) = (Made(ScriptableObject.CreateInstance<AssetRegistry>()), Made(ScriptableObject.CreateInstance<ModelChoices>()));
            var (own, first, second, newer) = (Model("own"), Model("first"), Model("second"), Model("newer"));
            registry.Set(Entry("prop.stash", own, 2f));
            choices.Choices.Add(new ModelChoices.Choice { Id = "prop.stash", Model = new ModelChoices.Source("first", "Pack") });
            var chosen = first;
            ModelSwitch.Look Find(ModelChoices.Choice _) => new ModelSwitch.Look { Prefab = chosen };
            ModelSwitch.Apply(choices, registry, Find);

            foreach (var next in new[] { second, first }) // another choice, then Undo
            {
                chosen = next;
                Assert.That(ModelSwitch.Apply(choices, registry, Find, isFromSetup: false), Is.True);
                Assert.That(ModelSwitch.Apply(choices, registry, Find), Is.False, "nothing left to do when the registry is saved");
                registry.TryGet("prop.stash", out var now);
                Assert.That(now.Prefab, Is.SameAs(next));
                Assert.That(choices.Choices[0].Own.Place.Scale, Is.EqualTo(2f), "still the setup's");
            }

            registry.Set(Entry("prop.stash", newer, 4f));
            ModelSwitch.Apply(choices, registry, Find);
            Assert.That(choices.Choices[0].Own.Place.Scale, Is.EqualTo(4f), "a setup that ran again");
        }

        [Test]
        public void AZombiesLighterMeshes_ChangeWithTheModel_AndOtherDataStays()
        {
            var (registry, choices) = (Made(ScriptableObject.CreateInstance<AssetRegistry>()), Made(ScriptableObject.CreateInstance<ModelChoices>()));
            var (chosen, ownData, itsData) = (Model("chosen"), Made(ScriptableObject.CreateInstance<ModelChoices>()), Made(ScriptableObject.CreateInstance<ModelChoices>()));
            var own = Entry("zombie.test", Model("own"));
            own.Data = ownData;
            registry.Set(own);
            choices.Choices.Add(new ModelChoices.Choice { Id = "zombie.test", Model = new ModelChoices.Source("chosen", "Pack") });

            ModelSwitch.Apply(choices, registry, _ => new ModelSwitch.Look { Prefab = chosen });
            Assert.That(Now().Data, Is.SameAs(ownData), "data that does not belong to the model");
            ModelSwitch.Apply(choices, registry, _ => new ModelSwitch.Look { Prefab = chosen, HasData = true, Data = itsData });
            Assert.That(Now().Data, Is.SameAs(itsData));
            ModelSwitch.Apply(choices, registry, _ => new ModelSwitch.Look { Prefab = chosen, HasData = true });
            Assert.That(Now().Data == null, "the meshes of another zombie would only be downloaded");

            AssetRegistry.Entry Now() => registry.TryGet("zombie.test", out var entry) ? entry : null;
        }

        [TestCase("Assets/Any/Pack/Test_Zombie_01.prefab", true)]
        [TestCase("Assets/Any/Pack/Test_Zombie_01_LOD2.prefab", false)]
        public void TheLighterVersionsOfAZombie_AreNotOffered(string path, bool offered) =>
            Assert.That(ModelSearch.Fits(ModelNeed.Zombie, path), Is.EqualTo(offered));

        [Test]
        public void AChoice_ThatIsNotOnThisPc_LeavesTheGamesOwn()
        {
            var (registry, choices) = (Made(ScriptableObject.CreateInstance<AssetRegistry>()), Made(ScriptableObject.CreateInstance<ModelChoices>()));
            var own = Model("own");
            registry.Set(Entry("prop.stash", own));
            choices.Choices.Add(new ModelChoices.Choice { Id = "prop.stash", Model = new ModelChoices.Source("gone", "Pack") });

            Assert.That(ModelSwitch.Apply(choices, registry, _ => default), Is.False);

            registry.TryGet("prop.stash", out var now);
            Assert.That(now.Prefab, Is.SameAs(own));
        }

        [Test]
        public void AChoice_ForAnIdTheSetupsNeverMade_IsAdded()
        {
            var (registry, choices) = (Made(ScriptableObject.CreateInstance<AssetRegistry>()), Made(ScriptableObject.CreateInstance<ModelChoices>()));
            var chosen = Model("chosen");
            choices.Choices.Add(new ModelChoices.Choice { Id = "prop.stash", Model = new ModelChoices.Source("chosen", "Pack") });

            Assert.That(ModelSwitch.Apply(choices, registry, _ => new ModelSwitch.Look { Prefab = chosen }), Is.True);

            Assert.That(registry.TryGet("prop.stash", out _), Is.True);
            Assert.That(choices.Choices[0].Own.Listed, Is.False);
        }

        [Test]
        public void Remove_TakesOnlyTheNamedOnes()
        {
            var registry = Made(ScriptableObject.CreateInstance<AssetRegistry>());
            foreach (var id in new[] { "a", "b", "c" })
            {
                registry.Set(Entry(id, null));
            }

            ModelSwitch.Remove(registry, "a", "c", "never there");

            Assert.That(registry.Entries.Select(e => e.Id), Is.EqualTo(new[] { "b" }));
        }

        // ------------------------------------------------------------------ the file

        [Test]
        public void TheFile_GivesBackWhatWasChosen()
        {
            var (from, to) = (Made(ScriptableObject.CreateInstance<ModelChoices>()), Made(ScriptableObject.CreateInstance<ModelChoices>()));
            var source = new ModelChoices.Source("SM_Prop_Example_01", "PolygonExample");
            from.Choices.Add(new ModelChoices.Choice { Id = "prop.stash", Model = source, Place = At(0.1f, 1.2f), Own = new ModelChoices.OwnLook { Listed = true, PrefabPath = "p" } });
            from.Remember("prop.stash", source, At(0.1f, 1.2f), null).Marked = true;

            to.Read(from.Write());

            Assert.That(to.Find("prop.stash").Model, Is.EqualTo(source));
            Assert.That(to.Find("prop.stash").Place, Is.EqualTo(At(0.1f, 1.2f)));
            Assert.That(to.Find("prop.stash").Own.PrefabPath, Is.EqualTo("p"));
            Assert.That(to.FavouritesOf("prop.stash").Single().Model, Is.EqualTo(source));
        }

        [TestCase("")]
        [TestCase("{ broken")]
        [TestCase("{\"Choices\":[{\"Id\":\"\"},{\"Id\":\"prop.stash\"}]}")]
        public void AFileThatMakesNoSense_CountsAsEmpty(string text)
        {
            var choices = Made(ScriptableObject.CreateInstance<ModelChoices>());

            choices.Read(text);

            Assert.That(choices.Choices, Is.Empty);
            Assert.That(choices.Favourites, Is.Empty);
        }

        [Test]
        public void Remembering_KeepsTheOwnersMark()
        {
            var choices = Made(ScriptableObject.CreateInstance<ModelChoices>());
            var source = new ModelChoices.Source("a", "Pack");
            choices.Remember("weapon.x", source, ModelChoices.Placement.None, null).Marked = true;

            choices.Remember("weapon.x", source, ModelChoices.Placement.None, "numbers");

            Assert.That(choices.Favourites, Has.Count.EqualTo(1));
            Assert.That((choices.Favourites[0].Marked, choices.Favourites[0].Hold), Is.EqualTo((true, "numbers")));
        }

        // ------------------------------------------------------------------ the list

        [Test]
        public void TheList_HasEveryWeaponZombieAndIconOnce_WithANameForPeople()
        {
            var (items, weapons) = ItemContentGenerator.LoadItems();
            var slots = ModelSlots.All();

            Assert.That(slots.Select(s => s.Id), Is.Unique);
            Assert.That(slots.Where(s => s.Need == ModelNeed.Weapon).Select(s => s.Weapon), Is.EquivalentTo(weapons.Weapons.Where(w => w != null)));
            Assert.That(items.Items.Where(i => i != null && !string.IsNullOrEmpty(i.IconId)).Select(i => i.IconId).Except(slots.Select(s => s.Id)), Is.Empty);
            foreach (var slot in slots)
            {
                Assert.That(ModelSlots.Groups, Does.Contain(slot.Group), slot.Id);
                Assert.That(slot.Name, Is.Not.Null.And.Not.Empty, slot.Id);
                if (slot.Group != ModelSlots.Other)
                {
                    Assert.That(slot.Name, Is.Not.EqualTo(slot.Id), "a name for people, not an id");
                }
            }
        }

        [Test]
        public void EveryWeaponPart_HasItsModelAndItsPicture_WithItsName()
        {
            var slots = ModelSlots.All();
            var parts = AttachmentCatalog.Load().Attachments;

            Assert.That(parts, Is.Not.Empty);
            foreach (var part in parts)
            {
                var model = slots.Single(s => s.Id == part.ModelId);
                Assert.That((model.Group, model.Name, model.Need), Is.EqualTo((ModelSlots.WeaponParts, part.DisplayName, ModelNeed.LookOnly)));
                var picture = slots.Single(s => s.Id == part.IconId);
                Assert.That((picture.Group, picture.Need), Is.EqualTo((ModelSlots.Icons, ModelNeed.Icon)), part.Id);
            }

            Assert.That(slots.Where(s => s.Group == ModelSlots.Other).Select(s => s.Id), Has.None.Contains("attachment."));
        }

        [Test]
        public void WhatTheToolDoesNotKnow_IsShown_ButCannotBeSwitched()
        {
            var registry = Made(ScriptableObject.CreateInstance<AssetRegistry>());
            registry.Set(Entry("new.feature", Model("thing")));
            registry.Set(Entry("sfx.only_data", null));

            var slots = ModelSlots.List(null, null, Enumerable.Empty<ZombieDefinition>(), null, registry);

            Assert.That(slots.Single(s => s.Id == "new.feature").Need, Is.EqualTo(ModelNeed.LookOnly));
            Assert.That(slots.Any(s => s.Id == "sfx.only_data"), Is.False);
        }

        // ------------------------------------------------------------------ what fits

        [Test]
        public void OnlyWhatWorks_CanBeChosen()
        {
            var cube = Shape(PrimitiveType.Cube);

            Assert.That(ModelRules.WhyNot(ModelNeed.Prop, cube), Is.Null);
            foreach (var need in new[] { ModelNeed.Player, ModelNeed.Person, ModelNeed.Zombie, ModelNeed.Soldier, ModelNeed.Glass, ModelNeed.Shatter, ModelNeed.Blood, ModelNeed.Stain, ModelNeed.Icon, ModelNeed.LookOnly })
            {
                Assert.That(ModelRules.WhyNot(need, cube), Is.Not.Null.And.Not.Empty, need.ToString());
            }

            Assert.That(ModelRules.WhyNot(ModelNeed.Prop, null), Is.Not.Null);
            Assert.That(ModelRules.WhyNot(ModelNeed.Prop, Model("empty")), Is.Not.Null);
        }

        [Test]
        public void AStain_MustBeFlat()
        {
            Assert.That(ModelRules.WhyNot(ModelNeed.Stain, Shape(PrimitiveType.Quad)), Is.Null);
            Assert.That(ModelRules.WhyNot(ModelNeed.Stain, Shape(PrimitiveType.Sphere)), Is.Not.Null);
        }

        [Test]
        public void ABloodEffect_MustEndByItself_AndStay()
        {
            var effect = Model("effect");
            var main = effect.AddComponent<ParticleSystem>().main;
            main.loop = false;
            Assert.That(ModelRules.WhyNot(ModelNeed.Blood, effect), Is.Null);

            main.stopAction = ParticleSystemStopAction.Destroy;
            Assert.That(ModelRules.WhyNot(ModelNeed.Blood, effect), Is.Not.Null);

            main.stopAction = ParticleSystemStopAction.None;
            main.loop = true;
            Assert.That(ModelRules.WhyNot(ModelNeed.Blood, effect), Is.Not.Null);
        }

        [Test]
        public void Facts_CountWhatIsShown()
        {
            var root = Model("root");
            Shape(PrimitiveType.Cube, root.transform).transform.localPosition = Vector3.up * 2f;
            Shape(PrimitiveType.Cube, root.transform);
            Shape(PrimitiveType.Sphere, root.transform).SetActive(false);

            var facts = ModelFacts.Of(root);

            Assert.That(facts.Triangles, Is.EqualTo(24));
            Assert.That(facts.Pieces, Is.EqualTo(2));
            Assert.That(facts.Materials, Is.EqualTo(1));
            Assert.That(facts.Size.y, Is.EqualTo(3f).Within(0.001f));
        }

        [Test]
        public void Facts_CountOnlyTheClosestLevelOfDetail()
        {
            var root = Model("root");
            var near = Shape(PrimitiveType.Sphere, root.transform).GetComponent<Renderer>();
            var far = Shape(PrimitiveType.Cube, root.transform).GetComponent<Renderer>();
            root.AddComponent<LODGroup>().SetLODs(new[] { new LOD(0.5f, new[] { near }), new LOD(0.1f, new[] { far }) });

            Assert.That(ModelFacts.Shown(root), Is.EqualTo(new[] { near }));
        }

        [Test]
        public void LookingAtAModel_ChangesNoMaterialOfTheGame()
        {
            var registry = AssetDatabase.LoadAssetAtPath<AssetRegistry>("Assets/Game/Content/AssetRegistry.asset");
            var stains = registry.Entries.Where(e => e.Id.StartsWith("decal.blood.") && e.Prefab != null).Select(e => e.Prefab).ToList();
            var materials = stains.SelectMany(p => p.GetComponentsInChildren<Renderer>(true)).SelectMany(r => r.sharedMaterials).Distinct().ToList();
            var clean = materials.Where(m => !EditorUtility.IsDirty(m)).ToList();
            Assert.That(materials, Is.Not.Empty);

            using (var stage = new ModelStage())
            {
                foreach (var stain in stains)
                {
                    ModelFacts.Of(stain).LargestPicture();
                    stage.Show(stain);
                    stage.Render(64, 64, 205f, 80f, 1f, Color.black);
                }
            }

            Assert.That(clean.Where(m => EditorUtility.IsDirty(m)).Select(m => m.name), Is.Empty);
        }

        [Test]
        public void Facts_ASkinMadeInCentimetres_IsMeasuredInMetres()
        {
            var root = Model("root");
            var bone = new GameObject("bone").transform;
            bone.SetParent(root.transform, false);
            bone.localScale = Vector3.one * 0.01f;
            var mesh = Made(new Mesh { vertices = new[] { Vector3.zero, new Vector3(0f, 180f, 0f), new Vector3(40f, 0f, 0f) }, triangles = new[] { 0, 1, 2 } });
            mesh.boneWeights = Enumerable.Repeat(new BoneWeight { weight0 = 1f }, 3).ToArray();
            mesh.bindposes = new[] { Matrix4x4.identity };
            var skin = root.AddComponent<SkinnedMeshRenderer>();
            (skin.sharedMesh, skin.bones, skin.rootBone) = (mesh, new[] { bone }, bone);

            Assert.That(ModelFacts.Of(root).Size.y, Is.EqualTo(1.8f).Within(0.01f));
        }

        [Test]
        public void Warnings_SayWhatIsTooHeavyOrTooTall()
        {
            var good = new ModelFacts { Triangles = 100, Pieces = 1, Size = new Vector3(0.6f, 1.8f, 0.4f) };
            Assert.That(ModelRules.Warnings(ModelNeed.Player, good), Is.Empty);
            Assert.That(ModelRules.Warnings(ModelNeed.Player, good, 2f), Has.Count.EqualTo(1), "3.6 m tall");

            var heavy = new ModelFacts { Triangles = 1000000, Pieces = 500, HasBrokenMaterial = true };
            var picture = Made(new Texture2D(ModelRules.LargePicture + 4, 4));
            heavy.Pictures.Add(picture);
            Assert.That(ModelRules.Warnings(ModelNeed.Prop, heavy), Has.Count.EqualTo(4));
            Assert.That(ModelRules.Warnings(ModelNeed.Prop, heavy, 1f, new[] { picture }), Has.Count.EqualTo(3), "the game loads it anyway");
        }

        [Test]
        public void Trim_KeepsBonesAndWhatIsShown()
        {
            var root = Model("root");
            var bone = new GameObject("bone").transform;
            bone.SetParent(root.transform, false);
            bone.gameObject.SetActive(false);
            var other = new GameObject("another character").transform;
            other.SetParent(root.transform, false);
            other.gameObject.SetActive(false);
            var body = Shape(PrimitiveType.Cube, root.transform);
            var mesh = body.GetComponent<MeshFilter>().sharedMesh;
            var skin = new GameObject("skin").AddComponent<SkinnedMeshRenderer>();
            skin.transform.SetParent(root.transform, false);
            (skin.sharedMesh, skin.bones, skin.rootBone) = (mesh, new[] { bone }, bone);

            ModelSwitch.Trim(root);

            Assert.That(other == null, Is.True);
            Assert.That(bone != null && body != null && skin != null, Is.True);
            Assert.That(root.GetComponentsInChildren<Collider>(true), Is.Empty);
        }

        // ------------------------------------------------------------------ searching

        [TestCase("SM_Wep_Rifle_01", "Rifle 01")]
        [TestCase("SM_Chr_Baker_01", "Baker 01")]
        [TestCase("SM_", "SM ")]
        [TestCase(null, "")]
        public void Names_AreForPeople(string name, string nice) => Assert.That(ModelSearch.Nice(name), Is.EqualTo(nice));

        [Test]
        public void PackNames_AreForPeople()
        {
            Assert.That(ModelSearch.NicePack("PolygonExample"), Is.EqualTo("Polygon Example"));
            Assert.That(ModelSearch.NicePack(string.Empty), Is.EqualTo("the game itself"));
        }

        [TestCase("rifle 02", true)]
        [TestCase("02 RIFLE", true)]
        [TestCase("rif", true)]
        [TestCase("", true)]
        [TestCase("rifle 03", false)]
        public void Search_FindsEveryWord(string search, bool found) => Assert.That(ModelSearch.Matches("SM_Wep_Rifle_02", search), Is.EqualTo(found));

        [TestCase(ModelNeed.Person, "Assets/x/Prefabs/Characters/SM_Chr_Farmer_01.prefab", true)]
        [TestCase(ModelNeed.Person, "Assets/x/Prefabs/Characters/SM_Chr_Attach_Hat_01.prefab", false)]
        [TestCase(ModelNeed.Prop, "Assets/x/Prefabs/Props/SM_Prop_Crate_01.prefab", true)]
        [TestCase(ModelNeed.Prop, "Assets/x/Prefabs/Buildings/SM_Bld_Wall_01.prefab", false)]
        [TestCase(ModelNeed.Blood, "Assets/x/Prefabs/FX/FX_Blood_01.prefab", true)]
        [TestCase(ModelNeed.Icon, "Assets/x/Sprites/ICON_Can.png", true)]
        public void EachPlace_IsOfferedItsOwnKind(ModelNeed need, string path, bool fits) => Assert.That(ModelSearch.Fits(need, path), Is.EqualTo(fits));
    }
}
