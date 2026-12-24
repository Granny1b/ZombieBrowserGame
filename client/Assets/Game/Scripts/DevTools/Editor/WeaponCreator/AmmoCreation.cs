using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.DevTools.Editor;
using Game.Inventory;
using Game.Inventory.Editor;
using Game.Weapons;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>
    /// New kinds of ammo, and taking one away again. Ammo is two assets, like a weapon: what it does to a shot
    /// (<see cref="AmmoDefinition"/>) and the item in the backpack. Its id is forever and its place in both lists is a number on
    /// the wire, so it goes at the end, and one that players may have is never deleted.
    /// </summary>
    public static class AmmoCreation
    {
        public static string Name(AmmoDefinition ammo) =>
            ammo == null ? "(missing ammo)" : string.IsNullOrWhiteSpace(ammo.DisplayName) ? ammo.Id : ammo.DisplayName;

        /// <summary>"Rubber 9mm" -> ammo.rubber_9mm. Empty when the name has no letter or digit.</summary>
        public static string IdOf(string name)
        {
            var id = WeaponCreation.IdOf(name);
            return id.Length > 0 ? AmmoDefinition.IdPrefix + id.Substring(WeaponDefinition.IdPrefix.Length) : string.Empty;
        }

        /// <summary>Why no new ammo can have this name, or null.</summary>
        public static string NameProblem(string name, ICollection<string> takenIds)
        {
            var id = IdOf(name);
            if (id.Length == 0)
            {
                return "Type a name with letters or numbers, for example: .300 Magnum";
            }

            if (!WeaponDefinition.IsItemId(id, AmmoDefinition.IdPrefix))
            {
                return "This name is too long.";
            }

            return takenIds.Contains(id) ? "There is already ammo with this name, or some had it before." : null;
        }

        public static HashSet<string> TakenIds(WeaponCatalog weapons, ItemCatalogDefinition items)
        {
            var taken = WeaponCreation.TakenIds(weapons, items);
            taken.UnionWith(weapons.Ammo.Where(a => a != null).Select(a => a.Id));
            var folder = Path.GetDirectoryName(StarterWeaponsGenerator.AmmoPath("ammo.any"));
            if (Directory.Exists(folder))
            {
                taken.UnionWith(Directory.GetFiles(folder, "*.asset").Select(Path.GetFileNameWithoutExtension));
            }

            return taken;
        }

        /// <summary>Makes ammo from a copy of <paramref name="source"/> and saves it.</summary>
        public static AmmoDefinition Create(string name, AmmoDefinition source)
        {
            var (items, weapons) = ItemContentGenerator.LoadItems();
            if (items == null || weapons == null)
            {
                throw new InvalidOperationException("The list of weapons or items is missing. Use the menu Tools > Setup > Create Item Content.");
            }

            var ammo = Make(weapons, items, TakenIds(weapons, items), name, source, AssetDatabase.CreateAsset);
            AssetDatabase.SaveAssets();
            return ammo;
        }

        /// <summary>The same for any catalogs; <paramref name="store"/> gets each new asset and its path.</summary>
        public static AmmoDefinition Make(WeaponCatalog weapons, ItemCatalogDefinition items, ICollection<string> takenIds, string name,
            AmmoDefinition source, Action<Object, string> store)
        {
            var problem = NameProblem(name, takenIds);
            if (problem != null)
            {
                throw new ArgumentException(problem);
            }

            var id = IdOf(name);
            var ammo = ScriptableObject.CreateInstance<AmmoDefinition>();
            EditorUtility.CopySerialized(source, ammo);
            ammo.name = ammo.Id = id;
            ammo.DisplayName = name.Trim();

            var item = ScriptableObject.CreateInstance<ItemDefinition>();
            var sourceItem = Item(items, source.Id);
            if (sourceItem != null)
            {
                EditorUtility.CopySerialized(sourceItem, item); // also its picture, until it gets another one
            }

            item.name = item.Id = id;
            item.Category = ItemCategory.Ammo;
            item.DisplayName = ammo.DisplayName;
            store(ammo, StarterWeaponsGenerator.AmmoPath(id));
            store(item, WeaponItemSync.ItemPath(id));

            // At the end: the place in both lists is a number on the wire.
            weapons.Ammo = weapons.Ammo.Append(ammo).ToArray();
            EditorUtility.SetDirty(weapons);
            WeaponItemSync.Append(items, item);
            return ammo;
        }

        public static ItemDefinition Item(ItemCatalogDefinition items, string ammoId) => WeaponItemSync.Find(items, ammoId);

        public static List<WeaponDefinition> UsersOf(WeaponCatalog weapons, AmmoDefinition ammo) => weapons.Weapons
            .Where(w => w != null && !w.IsMelee && (w.AmmoId == ammo.Id || (w.CompatibleAmmoIds ?? Array.Empty<string>()).Contains(ammo.Id))).ToList();

        /// <summary>A new name goes on the ammo and on its item. With Undo.</summary>
        public static void Rename(AmmoDefinition ammo, ItemDefinition item, string name)
        {
            Undo.RecordObjects(new Object[] { ammo, item }, "Rename Ammo");
            ammo.DisplayName = item.DisplayName = name.Trim();
            EditorUtility.SetDirty(ammo);
            EditorUtility.SetDirty(item);
        }

        // ------------------------------------------------------------------ taking one away

        /// <summary>Why this ammo cannot be deleted, or null when it can.</summary>
        public static string WhyNotDelete(WeaponCatalog weapons, AmmoDefinition ammo)
        {
            var name = Name(ammo);
            if (StarterWeaponsGenerator.AmmoIds.Contains(ammo.Id))
            {
                return $"{name} came with the game.";
            }

            var users = UsersOf(weapons, ammo);
            if (users.Count > 0)
            {
                return $"{string.Join(", ", users.Select(WeaponWords.Name))} still uses {name}. Give it other ammo first.";
            }

            var kit = weapons.StarterKit;
            if (kit != null && kit.Reserves != null && kit.Reserves.Any(r => r.Ammo == ammo))
            {
                return $"New players start with {name}.";
            }

            return ItemCreation.WhyAMissionNeedsIt(ammo.Id, name) ?? ItemCreation.WhyPlayersMayHaveIt(name, AssetDatabase.GetAssetPath(ammo));
        }

        /// <summary>Takes ammo away with its item and its lines in the loot; the files go to the recycle bin. Ask first, there is no Undo.</summary>
        public static void Delete(AmmoDefinition ammo)
        {
            var (items, weapons) = ItemContentGenerator.LoadItems();
            var why = WhyNotDelete(weapons, ammo);
            if (why != null)
            {
                throw new InvalidOperationException(why);
            }

            var item = Item(items, ammo.Id);
            if (item != null)
            {
                ItemCreation.TakeAway(item);
            }

            weapons.Ammo = weapons.Ammo.Where(a => a != ammo).ToArray();
            EditorUtility.SetDirty(weapons);
            AssetDatabase.MoveAssetToTrash(AssetDatabase.GetAssetPath(ammo));
            AssetDatabase.SaveAssets();
        }

        /// <summary>
        /// New players start with some rounds for the guns they start with (the starter kit, which the window does not show). These
        /// become the new ammo too, unless another of these guns still uses the old one or there are rounds of the new one already.
        /// </summary>
        public static void SetAmmo(WeaponCatalog catalog, WeaponDefinition weapon, AmmoDefinition ammo)
        {
            var old = weapon.AmmoId;
            weapon.AmmoId = ammo.Id;
            var kit = catalog.StarterKit;
            if (kit == null || kit.Reserves == null || old == ammo.Id)
            {
                return;
            }

            var guns = new[] { kit.Primary, kit.Secondary, kit.Sidearm };
            if (!guns.Contains(weapon) || guns.Any(g => g != null && g.AmmoId == old) || kit.Reserves.Any(r => r.Ammo == ammo))
            {
                return;
            }

            Undo.RecordObject(kit, "Change Ammo");
            for (var i = 0; i < kit.Reserves.Length; i++)
            {
                if (kit.Reserves[i].Ammo != null && kit.Reserves[i].Ammo.Id == old)
                {
                    kit.Reserves[i].Ammo = ammo;
                }
            }

            EditorUtility.SetDirty(kit);
        }
    }
}
