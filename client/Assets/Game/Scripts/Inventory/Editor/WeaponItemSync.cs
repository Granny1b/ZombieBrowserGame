using System.Linq;
using Game.Net.Combat;
using Game.Weapons;
using UnityEditor;
using UnityEngine;

namespace Game.Inventory.Editor
{
    /// <summary>
    /// The item of a weapon follows the weapon (ADR 012 E5): the slots it fits, its name, its look and its icon. They are
    /// written twice because the inventory must not read a weapon to draw a slot; this is the only place that copies them.
    /// What the item has of its own is its weight.
    /// </summary>
    public static class WeaponItemSync
    {
        /// <summary>A long gun fits both slots for long guns, whichever the weapon names.</summary>
        public static EquipSlotFlags SlotsFor(WeaponSlot slot) => slot switch
        {
            WeaponSlot.Sidearm => EquipSlotFlags.Sidearm,
            WeaponSlot.Melee => EquipSlotFlags.Melee,
            _ => EquipSlotFlags.LongGun,
        };

        public static string ItemPath(string weaponId) => $"{ItemContentGenerator.Folder}/{weaponId}.asset";

        public static bool Matches(WeaponDefinition weapon, ItemDefinition item) =>
            item.Id == weapon.Id && item.Category == ItemCategory.Weapon && item.EquipSlots == SlotsFor(weapon.Slot) &&
            item.DisplayName == weapon.DisplayName && item.ModelId == weapon.ModelId && item.IconId == weapon.IconId;

        /// <summary>Copies what the item has from the weapon. Not the weight.</summary>
        public static void Copy(WeaponDefinition weapon, ItemDefinition item)
        {
            item.Id = weapon.Id;
            item.Category = ItemCategory.Weapon;
            item.EquipSlots = SlotsFor(weapon.Slot);
            item.DisplayName = weapon.DisplayName;
            item.ModelId = weapon.ModelId;
            item.IconId = weapon.IconId;
        }

        /// <summary>The item in the item catalog, or null.</summary>
        public static ItemDefinition Find(string weaponId)
        {
            var items = ItemContentGenerator.LoadItems().Items;
            return items != null ? Find(items, weaponId) : null;
        }

        public static ItemDefinition Find(ItemCatalogDefinition items, string weaponId) =>
            items.Items.FirstOrDefault(i => i != null && i.Id == weaponId);

        /// <summary>Puts an item at the end of the catalog (its order is the wire's) when it is not in it.</summary>
        public static void Append(ItemCatalogDefinition items, ItemDefinition item)
        {
            if (!items.Items.Contains(item))
            {
                items.Items = items.Items.Append(item).ToArray();
                EditorUtility.SetDirty(items);
            }
        }

        /// <summary>
        /// Call after every change of a weapon. Makes the item and puts it in the item catalog when it is missing (that has no
        /// Undo), and brings the rest up to date (with Undo). Null without an item catalog.
        /// </summary>
        public static ItemDefinition Sync(WeaponDefinition weapon)
        {
            var items = ItemContentGenerator.LoadItems().Items;
            if (items == null)
            {
                return null;
            }

            var item = Find(items, weapon.Id);
            if (item == null)
            {
                item = AssetDatabase.LoadAssetAtPath<ItemDefinition>(ItemPath(weapon.Id));
                if (item == null)
                {
                    item = ScriptableObject.CreateInstance<ItemDefinition>();
                    item.WeightGrams = ItemContentGenerator.WeaponGrams(weapon.Id);
                    Copy(weapon, item);
                    AssetDatabase.CreateAsset(item, ItemPath(weapon.Id));
                }

                Append(items, item);
            }

            if (!Matches(weapon, item))
            {
                Undo.RecordObject(item, "Update Weapon Item");
                Copy(weapon, item);
                EditorUtility.SetDirty(item);
            }

            return item;
        }

        /// <summary>What one weapon weighs in the backpack, with Undo.</summary>
        public static void SetWeight(WeaponDefinition weapon, int grams)
        {
            var item = Sync(weapon);
            if (item != null)
            {
                Undo.RecordObject(item, "Change Weapon Weight");
                item.WeightGrams = Mathf.Clamp(grams, 0, ItemCatalog.MaxWeightGrams);
                EditorUtility.SetDirty(item);
            }
        }
    }
}
