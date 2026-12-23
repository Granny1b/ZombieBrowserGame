using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Game.Core;
using Game.DevTools.Editor;
using Game.Inventory;
using Game.Inventory.Editor;
using Game.Inventory.Match;
using Game.Net.Combat;
using Game.Player;
using Game.Weapons;
using UnityEditor;
using UnityEngine;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>
    /// New weapons, taking one away again, and what is wrong with them (ADR 012 E5). A new weapon is a copy of one that works.
    /// Its id is forever: saved characters name it, so a weapon that was in a server build or is known to git is never deleted,
    /// only taken out of the loot.
    /// </summary>
    public static class WeaponCreation
    {
        private const int GitTimeoutMs = 5000;

        // ------------------------------------------------------------------ names

        /// <summary>"Uzi" -> weapon.uzi, in the way the Loot Editor makes its ids. Empty when the name has no letter or digit.</summary>
        public static string IdOf(string name)
        {
            var id = LootTableEdits.IdOf(name);
            return id.Length > 0 ? WeaponDefinition.IdPrefix + id.Substring(LootTableDefinition.IdPrefix.Length) : string.Empty;
        }

        /// <summary>Why no new weapon can have this name, or null.</summary>
        public static string NameProblem(string name, ICollection<string> takenIds)
        {
            var id = IdOf(name);
            if (id.Length == 0)
            {
                return "Type a name with letters or numbers, for example: Uzi";
            }

            if (!IsNewId(id))
            {
                return "This name is too long.";
            }

            return takenIds.Contains(id) ? "There is already a weapon with this name, or one had it before." : null;
        }

        /// <summary>Stricter than the game's check: a dot more would break names that are made from the id.</summary>
        public static bool IsNewId(string id) =>
            WeaponDefinition.IsItemId(id, WeaponDefinition.IdPrefix) && id.IndexOf('.', WeaponDefinition.IdPrefix.Length) < 0;

        /// <summary>Every id that a weapon or an item has, also one whose file is there without being in a catalog.</summary>
        public static HashSet<string> TakenIds(WeaponCatalog weapons, ItemCatalogDefinition items)
        {
            var taken = new HashSet<string>(weapons.Weapons.Where(w => w != null).Select(w => w.Id), StringComparer.Ordinal);
            taken.UnionWith(items.Items.Where(i => i != null).Select(i => i.Id));
            foreach (var folder in new[] { StarterWeaponsGenerator.WeaponsFolder, ItemContentGenerator.Folder })
            {
                if (Directory.Exists(folder))
                {
                    taken.UnionWith(Directory.GetFiles(folder, "*.asset").Select(Path.GetFileNameWithoutExtension));
                }
            }

            return taken;
        }

        // ------------------------------------------------------------------ a new one

        /// <summary>
        /// Makes a weapon from a copy of <paramref name="source"/> and saves it. Throws with a message for the owner when the
        /// name cannot be used. Files have no Undo of their own; see <see cref="MadeWeapons"/>.
        /// </summary>
        /// <param name="start">Numbers to begin with instead of the source's, or null.</param>
        public static WeaponDefinition Create(string name, WeaponDefinition source, WeaponStart start = null)
        {
            var (items, weapons) = ItemContentGenerator.LoadItems();
            if (items == null || weapons == null)
            {
                throw new InvalidOperationException("The list of weapons or items is missing. Use the menu Tools > Setup > Create Item Content.");
            }

            var weapon = Make(weapons, items, TakenIds(weapons, items), name, source, AssetDatabase.CreateAsset);
            if (start != null)
            {
                Begin(weapons, items, weapon, start);
            }

            WeaponSounds.BorrowFrom(weapon, source); // what the source sounds like now, also when that is its own
            Undo.ClearUndo(weapon);
            AssetDatabase.SaveAssets();
            return weapon;
        }

        /// <summary>Gives a new weapon the numbers of a start, and its item the weight.</summary>
        public static void Begin(WeaponCatalog weapons, ItemCatalogDefinition items, WeaponDefinition weapon, WeaponStart start)
        {
            WeaponStarts.Apply(weapons, start, weapon);
            EditorUtility.SetDirty(weapon);
            var item = WeaponItemSync.Find(items, weapon.Id);
            if (item != null && start.Grams > 0)
            {
                item.WeightGrams = start.Grams;
                EditorUtility.SetDirty(item);
            }
        }

        /// <summary>The same for any catalogs, without sounds; <paramref name="store"/> gets each new asset and its path.</summary>
        public static WeaponDefinition Make(WeaponCatalog weapons, ItemCatalogDefinition items, ICollection<string> takenIds, string name,
            WeaponDefinition source, Action<UnityEngine.Object, string> store)
        {
            var problem = NameProblem(name, takenIds);
            if (problem != null)
            {
                throw new ArgumentException(problem);
            }

            var id = IdOf(name);
            var weapon = ScriptableObject.CreateInstance<WeaponDefinition>();
            EditorUtility.CopySerialized(source, weapon); // also the source's name
            weapon.name = weapon.Id = id;
            weapon.DisplayName = name.Trim();

            var item = ScriptableObject.CreateInstance<ItemDefinition>();
            var sourceItem = WeaponItemSync.Find(items, source.Id);
            if (sourceItem != null)
            {
                EditorUtility.CopySerialized(sourceItem, item);
            }

            item.name = id;
            WeaponItemSync.Copy(weapon, item);

            store(weapon, StarterWeaponsGenerator.WeaponPath(id));
            store(item, WeaponItemSync.ItemPath(id));

            // At the end: a weapon's place in the list is its number on the wire.
            weapons.Weapons = weapons.Weapons.Append(weapon).ToArray();
            EditorUtility.SetDirty(weapons);
            WeaponItemSync.Append(items, item);
            return weapon;
        }

        // ------------------------------------------------------------------ taking one away

        /// <summary>Why this weapon cannot be deleted, in words for the owner, or null when it can.</summary>
        public static string WhyNotDelete(WeaponDefinition weapon)
        {
            var weapons = ItemContentGenerator.LoadItems().Weapons;
            var name = WeaponWords.Name(weapon);
            if (WeaponVisualsGenerator.IsStarter(weapon.Id))
            {
                return $"{name} is one of the game's first weapons.";
            }

            if (weapons == null)
            {
                return "The list of weapons is missing.";
            }

            if (IsInKit(weapons.StarterKit, weapon))
            {
                return $"New players start with {name}.";
            }

            var users = weapons.Weapons.Where(w => w != null && w != weapon && Uses(w, weapon)).Select(WeaponWords.Name).ToList();
            if (users.Count > 0)
            {
                return $"{string.Join(", ", users)} looks or sounds like {name}. Give it another look and sound first.";
            }

            var mission = ItemCreation.WhyAMissionNeedsIt(weapon.Id, name);
            if (mission != null)
            {
                return mission;
            }

            if (BuildTools.BuiltIds(BuildTools.BuiltWeaponsPath).Contains(weapon.Id))
            {
                return $"{name} was in a build of the server. A player who has one in a saved character could not join any more.";
            }

            return IsNewToGit(AssetDatabase.GetAssetPath(weapon)) switch
            {
                true => null,
                false => $"{name} may already be in the game. A player who has one in a saved character could not join any more.",
                null => $"Git did not answer, so it is not certain that no player has {name} yet.",
            };
        }

        private static bool IsInKit(StarterKitDefinition kit, WeaponDefinition weapon) =>
            kit != null && (kit.Primary == weapon || kit.Secondary == weapon || kit.Sidearm == weapon || kit.Melee == weapon);

        private static bool Uses(WeaponDefinition user, WeaponDefinition weapon)
        {
            var sounds = PlayerAudio.OwnSoundId(weapon, string.Empty);
            return user.ModelId == WeaponModelSetup.OwnModelId(weapon) || user.IconId == WeaponModelSetup.OwnIconId(weapon) ||
                   new[] { user.FireSoundId, user.DryFireSoundId, user.ReloadSoundId }.Any(s => s != null && s.StartsWith(sounds, StringComparison.Ordinal));
        }

        /// <summary>True when git has never been told of a file, false when it knows it, null when git cannot be asked.</summary>
        public static bool? IsNewToGit(string assetPath)
        {
            try
            {
                using var git = new Process
                {
                    StartInfo = new ProcessStartInfo("git", $"ls-files --error-unmatch -- \"{assetPath}\"")
                    {
                        WorkingDirectory = Path.GetDirectoryName(Application.dataPath) ?? string.Empty,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                    },
                };
                git.OutputDataReceived += Ignore;
                git.ErrorDataReceived += Ignore;
                git.Start();
                git.BeginOutputReadLine(); // a full pipe would stop git
                git.BeginErrorReadLine();
                if (!git.WaitForExit(GitTimeoutMs))
                {
                    git.Kill();
                    return null;
                }

                return git.ExitCode switch
                {
                    0 => false,
                    1 => true,
                    _ => null, // not a repository, or one git does not trust
                };
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception || e is InvalidOperationException)
            {
                return null;
            }

            static void Ignore(object sender, DataReceivedEventArgs line)
            {
            }
        }

        /// <summary>What <see cref="Delete"/> takes away, one line each, for the question before it.</summary>
        public static List<string> WhatGoes(WeaponDefinition weapon)
        {
            var parts = new List<string> { "the weapon and its item" };
            var tables = TablesWith(weapon.Id);
            if (tables.Count > 0)
            {
                parts.Add("its lines in the loot lists: " + string.Join(", ", tables.Select(t => LootWords.Table(t.Id))));
            }

            if (WeaponModelSetup.HasOwnModel(weapon))
            {
                parts.Add("how its model is held, and the copy of the model (the bought pack stays)");
            }

            if (weapon.IconId == WeaponModelSetup.OwnIconId(weapon))
            {
                parts.Add("its icon");
            }

            var sounds = OwnSoundFiles(weapon).Count;
            if (sounds > 0)
            {
                parts.Add(sounds == 1 ? "the sound file you gave it (your own file stays)" : $"the {sounds} sound files you gave it (your own files stay)");
            }

            return parts;
        }

        /// <summary>Takes everything of a weapon away; the files go to the recycle bin. Ask first, there is no Undo.</summary>
        /// <param name="forget">Undo and Redo of making it do nothing any more.</param>
        public static void Delete(WeaponDefinition weapon, bool forget = true)
        {
            var why = WhyNotDelete(weapon);
            if (why != null)
            {
                throw new InvalidOperationException(why);
            }

            var id = weapon.Id;
            var (items, weapons) = ItemContentGenerator.LoadItems();
            WeaponChecklist.SetTried(id, false);
            if (forget)
            {
                MadeWeapons.instance.Forget(id);
            }

            TakeOutOfLoot(id);
            foreach (var table in ItemContentGenerator.FindTables())
            {
                Undo.ClearUndo(table); // Ctrl+Z must not bring back a line for a weapon that is gone
            }

            if (WeaponSounds.Ready)
            {
                foreach (var sound in WeaponSounds.Events(weapon))
                {
                    WeaponSounds.RemoveOwn(weapon, sound.Suffix);
                }
            }
            else
            {
                OwnSoundFiles(weapon).ForEach(f => AssetDatabase.MoveAssetToTrash(f));
            }

            var visuals = WeaponVisualsGenerator.Ensure();
            visuals.Entries = visuals.Entries.Where(e => e.ModelId != id).ToArray();
            EditorUtility.SetDirty(visuals);
            Undo.ClearUndo(visuals);
            RemoveLocalCopies(id, WeaponModelSetup.OwnIconId(weapon));

            var item = items != null ? WeaponItemSync.Find(items, id) : null;
            if (item != null)
            {
                items.Items = items.Items.Where(i => i != item).ToArray();
                EditorUtility.SetDirty(items);
                AssetDatabase.MoveAssetToTrash(AssetDatabase.GetAssetPath(item));
            }

            weapons.Weapons = weapons.Weapons.Where(w => w != weapon).ToArray();
            EditorUtility.SetDirty(weapons);
            AssetDatabase.MoveAssetToTrash(AssetDatabase.GetAssetPath(weapon));
            AssetDatabase.SaveAssets();
        }

        private static List<string> OwnSoundFiles(WeaponDefinition weapon) =>
            WeaponSounds.Events(weapon).SelectMany(e => WeaponSounds.OwnFiles(weapon, e.Suffix)).Distinct().ToList();

        /// <summary>The trimmed model and the icon on this PC, and their lines in the local registry.</summary>
        private static void RemoveLocalCopies(string modelId, string iconId)
        {
            var registry = AssetDatabase.LoadAssetAtPath<AssetRegistry>(LocalAssetRegistrySetup.RegistryPath);
            if (registry != null)
            {
                var serialized = new SerializedObject(registry);
                var entries = serialized.FindProperty("_entries");
                for (var i = entries.arraySize - 1; i >= 0; i--)
                {
                    var id = entries.GetArrayElementAtIndex(i).FindPropertyRelative(nameof(AssetRegistry.Entry.Id)).stringValue;
                    if (id == modelId || id == iconId)
                    {
                        entries.DeleteArrayElementAtIndex(i);
                    }
                }

                serialized.ApplyModifiedPropertiesWithoutUndo();
                AssetRegistry.ResetLocalOverrideCache();
            }

            var modelFolder = Path.GetDirectoryName(LocalWeaponSetup.CopyPath(modelId, "any"))?.Replace('\\', '/');
            if (modelFolder == null || Path.GetFileName(modelFolder) != modelId)
            {
                throw new InvalidOperationException($"{modelFolder} is not the folder of {modelId} alone.");
            }

            foreach (var path in new[] { modelFolder, $"{LocalHudSetup.HudFolder}/{iconId}.prefab", $"{LocalHudSetup.HudFolder}/Icons/{iconId}.png" })
            {
                if (AssetDatabase.IsValidFolder(path) || File.Exists(path))
                {
                    AssetDatabase.MoveAssetToTrash(path);
                }
            }
        }

        // ------------------------------------------------------------------ loot

        public static List<LootTableDefinition> TablesWith(string weaponId) =>
            ItemContentGenerator.FindTables().Where(t => t.Rows.Any(r => r.Id == weaponId)).ToList();

        /// <summary>Nobody finds it any more; those who have one keep it. With Undo.</summary>
        public static void TakeOutOfLoot(string weaponId)
        {
            foreach (var table in TablesWith(weaponId))
            {
                Undo.RecordObject(table, "Take Weapon Out Of Loot");
                for (var row = table.Rows.Length - 1; row >= 0; row--)
                {
                    if (table.Rows[row].Id == weaponId)
                    {
                        LootTableEdits.RemoveRow(table, row);
                    }
                }

                EditorUtility.SetDirty(table);
                AssetDatabase.SaveAssetIfDirty(table);
            }
        }

        /// <summary>Puts a weapon in a list as the Loot Editor does: a small share in one level (1 to 4). With Undo.</summary>
        public static void AddToLoot(LootTableDefinition table, WeaponDefinition weapon, int level)
        {
            var (_, weapons) = ItemContentGenerator.LoadItems();
            var item = WeaponItemSync.Sync(weapon);
            if (item == null || weapons == null)
            {
                throw new InvalidOperationException("The list of items is missing. Use the menu Tools > Setup > Create Item Content.");
            }

            Undo.RecordObject(table, "Add Weapon To Loot");
            LootTableEdits.AddRow(table, weapon.Id, item.Bake(weapons), level);
            EditorUtility.SetDirty(table);
            AssetDatabase.SaveAssetIfDirty(table);
        }

        // ------------------------------------------------------------------ problems

        /// <summary>Something wrong. <see cref="Weapon"/> is null when it is about the game as a whole.</summary>
        public readonly struct Problem
        {
            public readonly WeaponDefinition Weapon;
            public readonly string Text;

            public Problem(WeaponDefinition weapon, string text) => (Weapon, Text) = (weapon, text);
        }

        private static readonly Regex Prefixed = new Regex(@"^(?<id>weapon\.[a-z0-9_.]*[a-z0-9_]):? (?<rest>.+)$");

        /// <summary>Everything wrong with the weapons, their items and the loot, in plain words. Empty = fine.</summary>
        public static List<Problem> AllProblems()
        {
            var (items, weapons) = ItemContentGenerator.LoadItems();
            if (items == null || weapons == null)
            {
                return new List<Problem> { new Problem(null, "The list of weapons or items is missing. Use the menu Tools > Setup > Create Item Content.") };
            }

            var problems = weapons.Validate().Select(p => Plain(p, weapons)).ToList();
            var visuals = WeaponVisualsGenerator.Ensure();
            foreach (var weapon in weapons.Weapons.Where(w => w != null))
            {
                var item = WeaponItemSync.Find(items, weapon.Id);
                if (item == null || !WeaponItemSync.Matches(weapon, item))
                {
                    problems.Add(new Problem(weapon, "Its item in the inventory is not up to date. Change something here, or use Tools > Setup > Create Item Content."));
                }

                if (!visuals.TryFind(weapon.ModelId, string.Empty, out _))
                {
                    problems.Add(new Problem(weapon, "It has no look, so it is invisible in the hands. Choose one on the tab Model."));
                }
            }

            var tables = ItemContentGenerator.FindTables();
            problems.AddRange(ItemContentGenerator.LootProblems().Select(p => Plain(LootWords.Plain(p, tables, items), weapons)));
            return problems.GroupBy(p => (p.Weapon, p.Text)).Select(g => g.First()).ToList();
        }

        private static readonly Regex InKit = new Regex(@"^starter kit: (?<slot>\w+): (?<id>weapon\.[a-z0-9_.]*[a-z0-9_]) is a \w+ weapon\.$");

        /// <summary>A message of the checks in plain words, with the weapon it is about.</summary>
        public static Problem Plain(string problem, WeaponCatalog weapons)
        {
            var inKit = InKit.Match(problem);
            var starter = inKit.Success ? weapons.FindWeapon(inKit.Groups["id"].Value) : null;
            if (starter != null && Enum.TryParse(inKit.Groups["slot"].Value, out WeaponSlot slot))
            {
                return new Problem(starter, $"New players start with it as: {WeaponWords.Carried(slot)}. Set \"Where it is carried\" back to that.");
            }

            var match = Prefixed.Match(problem);
            var weapon = match.Success ? weapons.FindWeapon(match.Groups["id"].Value) : null;
            return weapon != null ? new Problem(weapon, WeaponWords.Plain(match.Groups["rest"].Value)) : new Problem(null, WeaponWords.Plain(problem));
        }
    }
}
