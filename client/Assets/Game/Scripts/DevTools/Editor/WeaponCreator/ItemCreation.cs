using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.DevTools.Editor;
using Game.Inventory;
using Game.Inventory.Editor;
using Game.Inventory.Match;
using Game.Weapons;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>
    /// New medicine, food, vests, helmets and backpacks, and taking one away again. The rules are the ones of weapons (ADR 012
    /// E5): the id is forever, the place in the list is a number on the wire, and what players may own is never deleted.
    /// </summary>
    public static class ItemCreation
    {
        private const string ServerBuild = "Builds/LinuxServer", Content = "Assets/Game/Content";

        /// <summary>A part is an item and an attachment with a model, a place and a number of its own on the wire.</summary>
        public const string NoNewParts = "A new weapon part needs a model and a place on the weapons. That cannot be made here yet.";

        public static string Name(ItemDefinition item) => string.IsNullOrWhiteSpace(item.DisplayName) ? item.Id : item.DisplayName;

        /// <summary>"Canned soup" and food -> food.canned_soup. Empty when the name has no letter or digit.</summary>
        public static string IdOf(string name, ItemCategory kind)
        {
            var id = WeaponCreation.IdOf(name);
            return id.Length > 0 ? ItemFields.Prefix(kind) + id.Substring(WeaponDefinition.IdPrefix.Length) : string.Empty;
        }

        /// <summary>Why no new item can have this name, or null.</summary>
        public static string NameProblem(string name, ItemCategory kind, ICollection<string> takenIds)
        {
            var id = IdOf(name, kind);
            return kind == ItemCategory.Attachment ? NoNewParts
                : id.Length == 0 ? "Type a name with letters or numbers."
                : !WeaponDefinition.IsItemId(id, ItemFields.Prefix(kind)) ? "This name is too long."
                : takenIds.Contains(id) ? "There is already something with this name." : null;
        }

        /// <summary>The ids of the list and of files that are left without being in it.</summary>
        public static HashSet<string> TakenIds(ItemCatalogDefinition items)
        {
            var taken = new HashSet<string>(items.Items.Where(i => i != null).Select(i => i.Id));
            taken.UnionWith(Directory.GetFiles(ItemContentGenerator.Folder, "*.asset").Select(Path.GetFileNameWithoutExtension));
            return taken;
        }

        /// <summary>Makes an item from a copy of <paramref name="source"/> and saves it.</summary>
        public static ItemDefinition Create(string name, ItemDefinition source)
        {
            var items = ItemContentGenerator.LoadItems().Items;
            var item = Make(items, TakenIds(items), name, source, AssetDatabase.CreateAsset);
            AssetDatabase.SaveAssets();
            return item;
        }

        /// <summary>The same for any catalog; <paramref name="store"/> gets the new asset and its path.</summary>
        public static ItemDefinition Make(ItemCatalogDefinition items, ICollection<string> takenIds, string name, ItemDefinition source, Action<Object, string> store)
        {
            var problem = NameProblem(name, source.Category, takenIds);
            if (problem != null)
            {
                throw new ArgumentException(problem);
            }

            var item = ScriptableObject.CreateInstance<ItemDefinition>();
            EditorUtility.CopySerialized(source, item); // also its picture, until it gets another one
            item.name = item.Id = IdOf(name, source.Category);
            item.DisplayName = name.Trim();
            store(item, WeaponItemSync.ItemPath(item.Id));
            WeaponItemSync.Append(items, item);
            return item;
        }

        /// <summary>What the game's checks say about one item, in plain words.</summary>
        public static List<string> Problems(ItemCatalogDefinition items, WeaponCatalog weapons, ItemDefinition item) => items.Validate(weapons)
            .Where(p => p.StartsWith(item.Id + ":", StringComparison.Ordinal)).Select(p => Plain(p.Substring(item.Id.Length + 1).Trim()))
            .Concat(PartProblems(weapons, item)).ToList();

        /// <summary>"id: ..." for the part itself, "id on weapon: ..." for what it does to a weapon.</summary>
        private static IEnumerable<string> PartProblems(WeaponCatalog weapons, ItemDefinition item)
        {
            var parts = item.Category == ItemCategory.Attachment ? AttachmentCatalog.Load() : null;
            foreach (var problem in parts != null ? parts.Validate(weapons) : new List<string>())
            {
                if (problem.StartsWith(item.Id + ": ", StringComparison.Ordinal))
                {
                    yield return Plain(problem.Substring(item.Id.Length + 2));
                }
                else if (problem.StartsWith(item.Id + " on ", StringComparison.Ordinal))
                {
                    var weapon = weapons.FindWeapon(problem.Substring(item.Id.Length + 4).Split(':')[0]);
                    yield return $"With it, the {(weapon != null ? WeaponWords.Name(weapon) : "weapon")} is drawn and put away so fast that switching would shoot faster. Make drawing slower.";
                }
            }
        }

        private static string Plain(string problem) => problem.Contains("needs a use time") ? "Using it takes no time. Give it some."
            : problem.Contains("only a usable item") ? "Players cannot use it, so what it gives does nothing."
            : char.ToUpperInvariant(problem[0]) + problem.Substring(1);

        // ------------------------------------------------------------------ loot

        /// <summary>Puts an item in a loot list as the Loot Editor does: a small share in one kind of area (1 to 4). With Undo.</summary>
        public static void AddToLoot(LootTableDefinition table, ItemDefinition item, int level)
        {
            Undo.RecordObject(table, "Add To Loot");
            LootTableEdits.AddRow(table, item.Id, item.Bake(ItemContentGenerator.LoadItems().Weapons), level);
            EditorUtility.SetDirty(table);
            AssetDatabase.SaveAssetIfDirty(table);
        }

        // ------------------------------------------------------------------ taking one away

        /// <summary>Why this item cannot be deleted, or null when it can.</summary>
        public static string WhyNotDelete(ItemDefinition item)
        {
            var name = Name(item);
            var path = AssetDatabase.GetAssetPath(item);
            if (LocalHudSetup.IsFixedIcon("icon." + item.Id))
            {
                return $"{name} came with the game.";
            }

            if (item.Category == ItemCategory.Attachment)
            {
                return "Weapon parts cannot be deleted. Take it out of the loot instead.";
            }

            var user = UsedBy(item.Id, path);
            return user != null ? $"{user} still gives or uses {name}." : WhyPlayersMayHaveIt(name, path);
        }

        /// <summary>
        /// Why players may already own what is in this file, or null when nobody can. Builds remember the weapons they had, not
        /// the other items: a server build that is newer than the file may have it.
        /// </summary>
        public static string WhyPlayersMayHaveIt(string name, string path)
        {
            if (Directory.Exists(ServerBuild) && Directory.GetLastWriteTimeUtc(ServerBuild) >= File.GetCreationTimeUtc(path))
            {
                return $"The server was built after {name} was made, so players may already have some.";
            }

            return WeaponCreation.IsNewToGit(path) switch
            {
                true => null,
                false => $"{name} may already be in the game. A player who has some in a saved character could not join any more.",
                null => $"Git did not answer, so it is not certain that no player has {name} yet.",
            };
        }

        /// <summary>A mission, crate or other content that names the item; loot lists do not count, they let go of it.</summary>
        private static string UsedBy(string id, string itemPath)
        {
            foreach (var file in Directory.GetFiles(Content, "*.asset", SearchOption.AllDirectories).Select(f => f.Replace('\\', '/')))
            {
                if (file != itemPath && !file.StartsWith(ItemContentGenerator.TableFolder, StringComparison.Ordinal) &&
                    File.ReadLines(file).Any(line => line.TrimEnd().EndsWith(": " + id, StringComparison.Ordinal) || line.Trim() == "- " + id))
                {
                    return Path.GetFileNameWithoutExtension(file);
                }
            }

            return null;
        }

        /// <summary>Why a mission keeps this thing from being deleted, or null: a crate with an unknown thing stops every build.</summary>
        public static string WhyAMissionNeedsIt(string id, string name)
        {
            const string missions = Content + "/Missions";
            var user = !Directory.Exists(missions) ? null : Directory.GetFiles(missions, "*.asset", SearchOption.AllDirectories)
                .FirstOrDefault(file => File.ReadLines(file).Any(line => line.TrimEnd().EndsWith("ItemId: " + id, StringComparison.Ordinal)));
            return user != null ? $"{Path.GetFileNameWithoutExtension(user)} still gives {name}. Take it out of the crate in the Mission Editor first." : null;
        }

        /// <summary>Takes an item away with its lines in the loot; the file goes to the recycle bin. Ask first, there is no Undo.</summary>
        public static void Delete(ItemDefinition item)
        {
            var why = WhyNotDelete(item);
            if (why != null)
            {
                throw new InvalidOperationException(why);
            }

            TakeAway(item);
            AssetDatabase.SaveAssets();
        }

        /// <summary>Without asking: the caller checked that nobody can own it.</summary>
        internal static void TakeAway(ItemDefinition item)
        {
            WeaponCreation.TakeOutOfLoot(item.Id);
            foreach (var table in ItemContentGenerator.FindTables())
            {
                Undo.ClearUndo(table); // an older step would bring the line back without the item
            }

            var items = ItemContentGenerator.LoadItems().Items;
            items.Items = items.Items.Where(i => i != item).ToArray();
            EditorUtility.SetDirty(items);
            AssetDatabase.MoveAssetToTrash(AssetDatabase.GetAssetPath(item));
        }
    }
}
