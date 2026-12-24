using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core;
using Game.DevTools.Editor;
using Game.Inventory.Editor;
using Game.Weapons;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.DevTools.ModelManager
{
    /// <summary>
    /// Switches the model behind an id and back (ADR 030 M2). Weapons go the way of the Weapon Creator, whose numbers are
    /// committed. Everything else is a choice in <see cref="ModelChoices"/>, put into the local registry every time that
    /// registry is saved: so it also holds after Apply All Local Looks and after every single setup, and none of them has to
    /// know about it.
    /// </summary>
    public static class ModelSwitch
    {
        public const string CopyFolder = LocalAssetRegistrySetup.LocalFolder + "/Models";
        private const string Tag = "[Model Manager]";

        /// <summary>What a choice puts in the registry. The controller stays what the setup made it, and so does the data without <see cref="HasData"/>.</summary>
        public struct Look
        {
            public GameObject Prefab;
            public Avatar Avatar;

            /// <summary>The data belongs to the model: <see cref="Data"/> replaces the setup's, also with nothing.</summary>
            public bool HasData;

            public ScriptableObject Data;
        }

        // ------------------------------------------------------------------ keeping the choices

        /// <summary>
        /// Puts every choice into <paramref name="registry"/>. What a setup had put there is remembered as the way back. Returns
        /// true when something changed. <paramref name="find"/> gives the ready model of a choice, without a prefab when it is
        /// not on this PC: then the setup's own stays.
        /// </summary>
        /// <param name="isFromSetup">False when what is in the registry now may be an earlier choice: that is no way back.</param>
        public static bool Apply(ModelChoices choices, AssetRegistry registry, Func<ModelChoices.Choice, Look> find, bool isFromSetup = true)
        {
            var changed = false;
            foreach (var choice in choices.Choices)
            {
                var look = find(choice);
                if (look.Prefab == null)
                {
                    continue;
                }

                var isListed = registry.TryGet(choice.Id, out var entry);
                var data = look.HasData ? look.Data : isListed ? entry.Data : null;
                if (isListed && entry.Prefab == look.Prefab && entry.Avatar == look.Avatar && entry.Data == data && PlaceOf(entry).Equals(choice.Place))
                {
                    continue;
                }

                if (isFromSetup && (!isListed || entry.Prefab != look.Prefab))
                {
                    choice.Own = OwnOf(isListed ? entry : null);
                }

                registry.Set(new AssetRegistry.Entry
                {
                    Id = choice.Id, Prefab = look.Prefab, Avatar = look.Avatar, Offset = choice.Place.Offset, Rotation = choice.Place.Rotation,
                    Scale = choice.Place.Scale, Controller = isListed ? entry.Controller : null, Data = data,
                });
                changed = true;
            }

            return changed;
        }

        private static ModelChoices.Placement PlaceOf(AssetRegistry.Entry entry) =>
            new ModelChoices.Placement { Offset = entry.Offset, Rotation = entry.Rotation, Scale = entry.Scale };

        private static ModelChoices.OwnLook OwnOf(AssetRegistry.Entry entry) => entry == null
            ? default
            : new ModelChoices.OwnLook
            {
                Listed = true, PrefabPath = AssetDatabase.GetAssetPath(entry.Prefab), AvatarPath = AssetDatabase.GetAssetPath(entry.Avatar),
                DataPath = AssetDatabase.GetAssetPath(entry.Data), Place = PlaceOf(entry),
            };

        /// <summary>Before the local registry is written, whoever changed it.</summary>
        internal static void BeforeRegistryIsSaved()
        {
            var registry = ModelSlots.Local;
            var choices = ModelChoices.Shared;
            if (registry == null || choices.Choices.Count == 0)
            {
                return;
            }

            if (Apply(choices, registry, FindWarned))
            {
                EditorUtility.SetDirty(registry);
                choices.Save();
                Debug.Log($"{Tag} your {choices.Choices.Count} own choice(s) of models are in the registry again.");
            }
        }

        private static Look FindWarned(ModelChoices.Choice choice)
        {
            var look = Find(choice);
            if (look.Prefab == null)
            {
                Debug.LogWarning($"{Tag} {choice.Id}: {choice.Model.Name} ({choice.Model.Pack}) is not on this computer. The game's own model is used.");
            }

            return look;
        }

        /// <summary>The ready model of a choice as it lies on this PC; nothing is made here, because Unity may be saving.</summary>
        public static Look Find(ModelChoices.Choice choice)
        {
            var copy = AssetDatabase.LoadAssetAtPath<GameObject>(CopyPath(choice.Id, choice.Model));
            if (copy == null)
            {
                copy = AssetDatabase.LoadAssetAtPath<GameObject>(LocalHudSetup.SpareIconPath(IconName(choice.Id, choice.Model)));
            }

            var prefab = copy != null ? copy : UsesCopy(choice.Id) ? null : FindPrefab(choice.Model);
            var animator = prefab != null && choice.Id == AssetRegistry.PlayerCharacterId ? prefab.GetComponentInChildren<Animator>(true) : null;
            var isZombie = IsZombie(choice.Id);
            return new Look
            {
                Prefab = prefab, Avatar = animator != null ? animator.avatar : null, HasData = isZombie,
                Data = isZombie ? AssetDatabase.LoadAssetAtPath<ScriptableObject>(MeshesPath(choice.Id, choice.Model)) : null,
            };
        }

        private static bool IsZombie(string id) => id.StartsWith("zombie.", StringComparison.Ordinal);

        // ------------------------------------------------------------------ a zombie's lighter meshes (ADR 026)

        /// <summary>
        /// Every chosen zombie has its own file beside the setup's: a setup that runs again writes its own only, and the choice
        /// can be put back while Unity saves, when no file may be made.
        /// </summary>
        private static string MeshesName(string id, ModelChoices.Source model) => $"{id}.{model.Pack}.{model.Name}";

        private static string MeshesPath(string id, ModelChoices.Source model) => $"{LocalAssetRegistrySetup.LocalFolder}/Zombies/{MeshesName(id, model)}.asset";

        /// <summary>
        /// Makes the meshes that are drawn far away. By name, because the builder arrives with another branch; without it, or
        /// without the artist's lighter versions, the original is drawn at every distance.
        /// </summary>
        private static bool MakeLighterMeshes(string id, GameObject prefab, ModelChoices.Source source)
        {
            var build = Type.GetType("Game.Zombies.Editor.ZombieLocalLook, Game.Zombies.Editor")?.GetMethod("BuildLighterMeshes", new[] { typeof(string), typeof(GameObject) });
            return build?.Invoke(null, new object[] { MeshesName(id, source), prefab }) is ScriptableObject meshes && meshes != null;
        }

        /// <summary>Once more for every chosen zombie: the artist may have sent new meshes since the choice.</summary>
        internal static void MakeLighterMeshesAgain()
        {
            foreach (var choice in ModelChoices.Shared.Choices.Where(c => IsZombie(c.Id)))
            {
                var prefab = FindPrefab(choice.Model);
                if (prefab != null)
                {
                    MakeLighterMeshes(choice.Id, prefab, choice.Model);
                }
            }
        }

        private static bool UsesCopy(string id) => id == AssetRegistry.PlayerCharacterId || id.StartsWith("icon.", StringComparison.Ordinal);

        public static GameObject FindPrefab(ModelChoices.Source model)
        {
            var path = PathOf(model, "t:Prefab", ".prefab");
            return path != null ? AssetDatabase.LoadAssetAtPath<GameObject>(path) : null;
        }

        public static Sprite FindSprite(ModelChoices.Source model)
        {
            var path = PathOf(model, "t:Sprite", ".png");
            return path != null ? AssetDatabase.LoadAssetAtPath<Sprite>(path) : null;
        }

        private static string PathOf(ModelChoices.Source model, string filter, string extension) => string.IsNullOrEmpty(model.Name)
            ? null
            : ModelSearch.PathsByName(model.Name, filter, extension).Find(p => LocalAssetRegistrySetup.PackOf(p) == model.Pack);

        public static ModelChoices.Source SourceOf(Object asset)
        {
            var path = AssetDatabase.GetAssetPath(asset);
            return new ModelChoices.Source(System.IO.Path.GetFileNameWithoutExtension(path), LocalAssetRegistrySetup.PackOf(path));
        }

        private static string CopyPath(string id, ModelChoices.Source model) => $"{CopyFolder}/{id}/{model.Pack}.{model.Name}.prefab";

        private static string IconName(string id, ModelChoices.Source model) => $"{id}.{model.Pack}.{model.Name}";

        // ------------------------------------------------------------------ choosing

        /// <summary>
        /// Uses <paramref name="model"/> (a prefab of a pack, or a picture for an icon) for <paramref name="slot"/>. Returns why
        /// not, in plain words, or null when it worked. With Undo; what was there before is remembered with its numbers.
        /// </summary>
        /// <param name="notes">What the owner should look at afterwards.</param>
        public static string Choose(ModelSlot slot, Object model, List<string> notes, ModelChoices.Placement? place = null, string hold = null)
        {
            if (model == null)
            {
                return "This model is not on this computer.";
            }

            var source = SourceOf(model);
            if (string.IsNullOrEmpty(source.Pack))
            {
                return "Only models from your packs can be used here.";
            }

            if (ModelSlots.Local == null)
            {
                return "The local models are not set up on this computer. Use the menu Tools > Setup > Create Local Asset Registry first.";
            }

            if (slot.Need == ModelNeed.Icon)
            {
                return model is Sprite sprite ? ChooseIcon(slot, sprite, source) : "An icon is a picture, not a model.";
            }

            var prefab = model as GameObject;
            var why = ModelRules.WhyNot(slot.Need, prefab);
            if (why != null)
            {
                return why;
            }

            var choices = ModelChoices.Shared;
            if (slot.Need == ModelNeed.Weapon)
            {
                Undo.RecordObject(choices, "Choose Model");
                RememberWeapon(slot.Weapon);
                var result = !string.IsNullOrEmpty(hold)
                    ? WeaponModelSetup.ChooseAgain(slot.Weapon, hold)
                    : WeaponModelSetup.Choose(slot.Weapon, ExampleFor(slot.Weapon, prefab), prefab);
                WeaponItemSync.Sync(slot.Weapon);
                AssetDatabase.SaveAssets();
                notes?.AddRange(result.Notes);
                return result.Done ? null : string.Join("\n", result.Problems);
            }

            if (slot.Need == ModelNeed.Player)
            {
                MakePlayer(prefab, CopyPath(slot.Id, source));
                notes?.Add("The fitted helmet, vest and packs were made for the Hunter. Another character may not show them.");
            }
            else if (slot.Need == ModelNeed.Person || slot.Need == ModelNeed.Prop)
            {
                MakeTrimmed(prefab, CopyPath(slot.Id, source));
            }
            else if (IsZombie(slot.Id) && !MakeLighterMeshes(slot.Id, prefab, source))
            {
                notes?.Add("There is no lighter version of this zombie for far away. Many of them cost the browser more.");
            }

            Set(slot.Id, source, place ?? choices.FindFavourite(slot.Id, source)?.Place ?? ModelChoices.Placement.None);
            return null;
        }

        /// <summary>Moves, turns or resizes the model that is in use. With Undo.</summary>
        public static string Place(ModelSlot slot, ModelChoices.Placement place)
        {
            if (!(place.Scale > 0f))
            {
                return "The size must be more than nothing.";
            }

            var choices = ModelChoices.Shared;
            var choice = choices.Find(slot.Id);
            if (choice == null)
            {
                // The game's own model, only placed in another way.
                var source = InUse(slot).Source;
                return string.IsNullOrEmpty(source.Pack) ? "Choose a model first." : Choose(slot, FindPrefab(source), null, place);
            }

            Set(slot.Id, choice.Model, place);
            return null;
        }

        private static void Set(string id, ModelChoices.Source source, ModelChoices.Placement place)
        {
            var choices = ModelChoices.Shared;
            Undo.RecordObject(choices, "Choose Model");
            var choice = choices.Find(id);
            if (choice == null)
            {
                choice = new ModelChoices.Choice { Id = id, Own = OwnOf(ModelSlots.Local.TryGet(id, out var entry) ? entry : null) };
                choices.Choices.Add(choice);
            }

            (choice.Model, choice.Place) = (source, place);
            choices.Remember(id, source, place, null);
            choices.Save();
            Apply(choices, ModelSlots.Local, Find, isFromSetup: false);
            SaveRegistry();
        }

        /// <summary>Back to what the game uses without the owner's choice. Returns why not, or null. With Undo.</summary>
        public static string Reset(ModelSlot slot)
        {
            var choices = ModelChoices.Shared;
            Undo.RecordObject(choices, "Back To The Game's Own Model");
            if (slot.Need == ModelNeed.Weapon)
            {
                RememberWeapon(slot.Weapon);
                var problem = WeaponVisualsGenerator.IsStarter(slot.Weapon.Id)
                    ? WeaponModelSetup.UseFirstLook(slot.Weapon)
                    : WeaponModelSetup.UseLookOf(slot.Weapon, FirstOfItsType(slot.Weapon));
                WeaponItemSync.Sync(slot.Weapon);
                RemoveUnusedWeapons();
                AssetDatabase.SaveAssets();
                return problem;
            }

            if (slot.Need == ModelNeed.Icon && slot.IsOwnIcon)
            {
                var parts = AttachmentCatalog.Load();
                var part = parts != null ? Array.Find(parts.Attachments, p => p != null && p.IconId == slot.Id) : null;
                if (part != null)
                {
                    return LocalHudSetup.MakeIconOfPart(part);
                }

                var weapon = Weapons().Find(w => w.IconId == slot.Id);
                return weapon == null ? "No weapon has this icon any more." : LocalHudSetup.MakeIcon(slot.Id, weapon.ModelId);
            }

            var choice = choices.Find(slot.Id);
            if (choice == null)
            {
                return null;
            }

            choices.Choices.Remove(choice);
            choices.Save();
            PutBack(choice);
            return null;
        }

        private static void PutBack(ModelChoices.Choice choice)
        {
            var registry = ModelSlots.Local;
            var own = choice.Own;
            if (!own.Listed)
            {
                Remove(registry, choice.Id);
            }
            else
            {
                registry.TryGet(choice.Id, out var entry);
                registry.Set(new AssetRegistry.Entry
                {
                    Id = choice.Id, Prefab = AssetDatabase.LoadAssetAtPath<GameObject>(own.PrefabPath), Offset = own.Place.Offset,
                    Rotation = own.Place.Rotation, Scale = own.Place.Scale > 0f ? own.Place.Scale : 1f, Controller = entry?.Controller,
                    Data = IsZombie(choice.Id) ? AssetDatabase.LoadAssetAtPath<ScriptableObject>(own.DataPath) : entry?.Data,
                    Avatar = string.IsNullOrEmpty(own.AvatarPath) ? null : AssetDatabase.LoadAllAssetsAtPath(own.AvatarPath).OfType<Avatar>().FirstOrDefault(),
                });
            }

            SaveRegistry();
        }

        /// <summary>
        /// After Undo or Redo: brings the registry and the weapons' copies in line with the choices.
        /// <paramref name="before"/> are the choices from before the step.
        /// </summary>
        public static void AfterUndo(IReadOnlyList<ModelChoices.Choice> before)
        {
            var choices = ModelChoices.Shared;
            choices.Save();
            if (ModelSlots.Local != null)
            {
                Apply(choices, ModelSlots.Local, Find, isFromSetup: false); // before anything saves the registry
            }

            foreach (var gone in before.Where(b => choices.Find(b.Id) == null))
            {
                PutBack(gone);
            }

            foreach (var weapon in Weapons().Where(w => LocalWeaponSetup.IsOld(w.ModelId)))
            {
                LocalWeaponSetup.Refresh(weapon.ModelId);
            }

            if (ModelSlots.Local != null)
            {
                foreach (var weapon in Weapons().Where(w => !LocalHudSetup.IsFixedIcon(w.IconId) && !LocalHudSetup.HasIcon(w.IconId)))
                {
                    // Its files are still there; only the line in the registry went.
                    var icon = AssetDatabase.LoadAssetAtPath<GameObject>(LocalHudSetup.SpareIconPath(weapon.IconId));
                    if (icon != null)
                    {
                        ModelSlots.Local.Set(new AssetRegistry.Entry { Id = weapon.IconId, Prefab = icon, Scale = 1f });
                    }
                }

                RemoveUnusedWeapons();
                SaveRegistry();
            }
        }

        private static void SaveRegistry()
        {
            EditorUtility.SetDirty(ModelSlots.Local);
            AssetDatabase.SaveAssets(); // the choices go in on the way (BeforeRegistryIsSaved)
            AssetRegistry.ResetLocalOverrideCache();
        }

        /// <summary>Takes ids out of a registry.</summary>
        public static void Remove(AssetRegistry registry, params string[] ids)
        {
            var serialized = new SerializedObject(registry);
            var entries = serialized.FindProperty("_entries");
            for (var i = entries.arraySize - 1; i >= 0; i--)
            {
                if (ids.Contains(entries.GetArrayElementAtIndex(i).FindPropertyRelative(nameof(AssetRegistry.Entry.Id)).stringValue))
                {
                    entries.DeleteArrayElementAtIndex(i);
                }
            }

            serialized.ApplyModifiedPropertiesWithoutUndo();
            AssetRegistry.ResetLocalOverrideCache();
        }

        // ------------------------------------------------------------------ weapons

        private static List<WeaponDefinition> Weapons()
        {
            var catalog = ItemContentGenerator.LoadItems().Weapons;
            return catalog != null ? catalog.Weapons.Where(w => w != null).ToList() : new List<WeaponDefinition>();
        }

        /// <summary>The first weapon of the game that is of the same type.</summary>
        private static WeaponDefinition FirstOfItsType(WeaponDefinition weapon)
        {
            var firsts = Weapons().Where(w => WeaponVisualsGenerator.IsStarter(w.Id) && w.IsMelee == weapon.IsMelee).ToList();
            return firsts.Find(w => w.Class == weapon.Class) ?? firsts.FirstOrDefault();
        }

        /// <summary>Whose hands a new model starts with: a weapon like the model, else the weapon itself.</summary>
        public static WeaponDefinition ExampleFor(WeaponDefinition weapon, GameObject prefab)
        {
            var id = WeaponModelSetup.KindOf(prefab.name) switch
            {
                WeaponModelSetup.Kind.Pistol => "weapon.pistol_light",
                WeaponModelSetup.Kind.Shotgun => "weapon.shotgun_pump",
                WeaponModelSetup.Kind.Sniper => "weapon.sniper_bolt",
                WeaponModelSetup.Kind.Rifle => "weapon.ar_carbine",
                WeaponModelSetup.Kind.Smg => "weapon.ar_carbine",
                WeaponModelSetup.Kind.Melee => "weapon.melee_fireaxe",
                _ => null,
            };
            var like = Weapons().Find(w => w.Id == id && w.IsMelee == weapon.IsMelee);
            return like != null && like.ModelId == like.Id ? like : weapon;
        }

        /// <summary>Keeps how the weapon's model is held now, so that coming back to it loses nothing.</summary>
        private static void RememberWeapon(WeaponDefinition weapon)
        {
            if (WeaponModelSetup.TryFindOwn(weapon, out var entry))
            {
                ModelChoices.Shared.Remember(weapon.Id, new ModelChoices.Source(entry.PrefabName, entry.PackName), ModelChoices.Placement.None,
                    WeaponModelSetup.Numbers(weapon));
                ModelChoices.Shared.Save();
            }
        }

        /// <summary>A model no weapon uses any more would still be loaded by every player.</summary>
        private static void RemoveUnusedWeapons()
        {
            var used = new HashSet<string>(Weapons().SelectMany(w => new[] { w.ModelId, w.IconId }));
            var registry = ModelSlots.Local;
            var unused = Weapons().SelectMany(w => new[] { WeaponModelSetup.OwnModelId(w), WeaponModelSetup.OwnIconId(w) })
                .Where(id => !used.Contains(id) && registry != null && registry.TryGet(id, out _) && !LocalHudSetup.IsChosen(id)).ToArray();
            if (unused.Length > 0)
            {
                Remove(registry, unused);
            }
        }

        // ------------------------------------------------------------------ the copies

        private static string ChooseIcon(ModelSlot slot, Sprite sprite, ModelChoices.Source source)
        {
            if (slot.IsOwnIcon)
            {
                return LocalHudSetup.SetIcon(slot.Id, sprite);
            }

            LocalHudSetup.MakeSpareIcon(IconName(slot.Id, source), sprite);
            Set(slot.Id, source, ModelChoices.Placement.None);
            return null;
        }

        /// <summary>
        /// The setup makes the character in one place. The copy goes beside it and the setup's own is put back, so the way back
        /// stays open and a later run of the setup does not touch the choice.
        /// </summary>
        private static void MakePlayer(GameObject prefab, string copyPath)
        {
            const string made = LocalAssetRegistrySetup.PlayerPrefabPath;
            var registry = ModelSlots.Local;
            var choice = ModelChoices.Shared.Find(AssetRegistry.PlayerCharacterId);
            var way = choice?.Own ?? default;
            var hadOwn = registry.TryGet(AssetRegistry.PlayerCharacterId, out var before);
            var own = System.IO.File.Exists(made) ? System.IO.File.ReadAllBytes(made) : null;
            LocalAssetRegistrySetup.EnsureFolder(System.IO.Path.GetDirectoryName(copyPath)?.Replace('\\', '/'));
            try
            {
                LocalAssetRegistrySetup.Create(prefab, withOthers: false);
                AssetDatabase.DeleteAsset(copyPath);
                if (!AssetDatabase.CopyAsset(made, copyPath))
                {
                    throw new InvalidOperationException($"Could not save {copyPath}.");
                }
            }
            finally
            {
                if (own != null)
                {
                    System.IO.File.WriteAllBytes(made, own);
                    AssetDatabase.ImportAsset(made, ImportAssetOptions.ForceUpdate);
                }

                if (choice != null)
                {
                    choice.Own = way; // the run above looked like a new choice of the setup
                }

                if (hadOwn)
                {
                    registry.TryGet(AssetRegistry.PlayerCharacterId, out var now);
                    before.Controller = now?.Controller != null ? now.Controller : before.Controller;
                    registry.Set(before);
                }
            }
        }

        /// <summary>
        /// A copy without what the game does not need. The packs' characters carry all others of the pack, switched off: every
        /// player would load them.
        /// </summary>
        private static void MakeTrimmed(GameObject prefab, string copyPath)
        {
            var copy = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            try
            {
                PrefabUtility.UnpackPrefabInstance(copy, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                copy.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                copy.SetActive(true);
                Trim(copy);
                LocalAssetRegistrySetup.EnsureFolder(System.IO.Path.GetDirectoryName(copyPath)?.Replace('\\', '/'));
                PrefabUtility.SaveAsPrefabAsset(copy, copyPath, out var isSaved);
                if (!isSaved)
                {
                    throw new InvalidOperationException($"Could not save {copyPath}.");
                }
            }
            finally
            {
                Object.DestroyImmediate(copy);
            }
        }

        /// <summary>Takes away what is not shown, except bones, and what one can bump into.</summary>
        public static void Trim(GameObject model)
        {
            var needed = new HashSet<Transform>();
            foreach (var shown in ModelFacts.Shown(model))
            {
                Need(shown.transform);
                if (shown is SkinnedMeshRenderer skin)
                {
                    Need(skin.rootBone);
                    foreach (var bone in skin.bones)
                    {
                        Need(bone);
                    }
                }
            }

            foreach (var t in model.GetComponentsInChildren<Transform>(true))
            {
                if (t != null && t != model.transform && !t.gameObject.activeSelf && !needed.Contains(t))
                {
                    Object.DestroyImmediate(t.gameObject);
                }
            }

            foreach (var thing in model.GetComponentsInChildren<Joint>(true).Cast<Component>().Concat(model.GetComponentsInChildren<Collider>(true))
                         .Concat(model.GetComponentsInChildren<Rigidbody>(true)).ToList())
            {
                Object.DestroyImmediate(thing);
            }

            void Need(Transform t)
            {
                for (; t != null && needed.Add(t); t = t.parent)
                {
                }
            }
        }

        // ------------------------------------------------------------------ what is used now

        /// <summary>What an id shows now.</summary>
        public sealed class Current
        {
            /// <summary>Null = the simple shape of a clean copy of the game.</summary>
            public GameObject Prefab;

            /// <summary>The model in the pack; empty names when it is the game's own or cannot be told.</summary>
            public ModelChoices.Source Source;

            public ModelChoices.Placement Place = ModelChoices.Placement.None;

            /// <summary>The owner chose it.</summary>
            public bool IsChosen;

            /// <summary>It was chosen, but its pack is not on this PC.</summary>
            public string Missing;

            /// <summary>For a weapon that looks like another one: that one's name.</summary>
            public string LooksLike;
        }

        public static Current InUse(ModelSlot slot)
        {
            var id = slot.Need == ModelNeed.Weapon ? slot.Weapon.ModelId : slot.Id;
            var entry = AssetRegistry.Resolve(id, ModelSlots.Committed, ModelSlots.Local);
            var current = new Current { Prefab = entry?.Prefab, Place = entry != null ? PlaceOf(entry) : ModelChoices.Placement.None };
            if (slot.Need == ModelNeed.Weapon)
            {
                var visual = Array.Find(WeaponVisualsGenerator.Ensure().Entries, e => e.ModelId == id && !string.IsNullOrEmpty(e.PrefabName));
                current.Source = new ModelChoices.Source(visual.PrefabName, visual.PackName);
                current.IsChosen = WeaponModelSetup.HasOwnModel(slot.Weapon);
                if (!string.IsNullOrEmpty(visual.PrefabName))
                {
                    var model = LocalWeaponSetup.FindSource(visual);
                    if (model == null)
                    {
                        current.Missing = visual.PrefabName;
                    }
                    else if (string.IsNullOrEmpty(visual.PackName))
                    {
                        current.Source = SourceOf(model);
                    }
                }

                if (!current.IsChosen && id != slot.Weapon.Id)
                {
                    var like = Weapons().Find(w => w != slot.Weapon && w.ModelId == id);
                    current.LooksLike = like != null ? like.DisplayName : id;
                }

                return current;
            }

            var choice = ModelChoices.Shared.Find(slot.Id);
            current.IsChosen = choice != null || slot.IsOwnIcon && LocalHudSetup.IsChosen(slot.Id);
            if (choice != null)
            {
                current.Source = choice.Model;
                current.Missing = Find(choice).Prefab == null ? choice.Model.Name : null;
            }
            else if (current.Prefab != null)
            {
                current.Source = SourceOf(current.Prefab);
                if (string.IsNullOrEmpty(current.Source.Pack))
                {
                    current.Source = MadeFrom(current.Prefab);
                }
            }

            return current;
        }

        /// <summary>For a copy in the local folder: the pack its body comes from, and the body's name.</summary>
        private static ModelChoices.Source MadeFrom(GameObject copy)
        {
            foreach (var renderer in ModelFacts.Shown(copy).OrderByDescending(r => ModelFacts.MeshOf(r) is { } m ? m.vertexCount : 0))
            {
                var mesh = ModelFacts.MeshOf(renderer);
                var pack = mesh != null ? LocalAssetRegistrySetup.PackOf(AssetDatabase.GetAssetPath(mesh)) : null;
                if (pack != null)
                {
                    return new ModelChoices.Source(mesh.name, pack);
                }
            }

            return default;
        }
    }

    /// <summary>The registry is written by many tools; this is the one place all of them pass.</summary>
    internal sealed class RegistrySaveWatcher : AssetModificationProcessor
    {
        private static string[] OnWillSaveAssets(string[] paths)
        {
            if (Array.IndexOf(paths, LocalAssetRegistrySetup.RegistryPath) >= 0)
            {
                try
                {
                    ModelSwitch.BeforeRegistryIsSaved();
                }
                catch (Exception e)
                {
                    Debug.LogException(e); // a broken choice must not stop Unity from saving
                }
            }

            return paths;
        }
    }
}
