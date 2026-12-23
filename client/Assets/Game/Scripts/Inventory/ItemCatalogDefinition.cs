using System;
using System.Collections.Generic;
using Game.Net;
using Game.Weapons;
using UnityEngine;

namespace Game.Inventory
{
    /// <summary>
    /// Every item in wire order (append, never reorder) and the base carry limits. Loaded from <c>Resources</c> by server and
    /// clients. The two must be the same build: compare the <c>[Inventory] ... items</c> hashes in the logs.
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Items/Item Catalog", fileName = "ItemCatalog")]
    public sealed class ItemCatalogDefinition : ScriptableObject
    {
        public const string ResourcePath = "ItemCatalog";

        public ItemDefinition[] Items = Array.Empty<ItemDefinition>();

        [Min(1), Tooltip("Backpack slots without a backpack.")]
        public int BaseSlots = 8;

        [Min(1), Tooltip("Grams a character can carry without a backpack.")]
        public int BaseCarryGrams = 20000;

        [Tooltip("The grey-box material of things on the ground.")]
        public Material PlaceholderMaterial;

        public static ItemCatalogDefinition Load() => Resources.Load<ItemCatalogDefinition>(ResourcePath);

        /// <param name="parts">Null = the game's own (<see cref="AttachmentCatalog.Load"/>).</param>
        public ItemSettings[] Bake(WeaponCatalog weapons, AttachmentCatalog parts = null)
        {
            parts = parts != null ? parts : AttachmentCatalog.Load();
            var items = new ItemSettings[Items.Length];
            var known = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in Items)
            {
                if (item != null && item.Category == ItemCategory.Weapon)
                {
                    known.Add(item.Id);
                }
            }

            for (var i = 0; i < items.Length; i++)
            {
                items[i] = Items[i] != null ? Items[i].Bake(weapons, parts) : new ItemSettings();
                items[i].PartWeaponIds = Array.FindAll(items[i].PartWeaponIds ?? Array.Empty<string>(), known.Contains);
            }

            return items;
        }

        public uint ComputeHash()
        {
            var h = StableHash.Add(StableHash.Add(StableHash.Begin(), BaseSlots), BaseCarryGrams);
            foreach (var item in Items)
            {
                h = StableHash.Add(h, item != null ? item.ComputeHash() : 0u);
            }

            return h;
        }

        public List<string> Validate(WeaponCatalog weapons)
        {
            var problems = new List<string>();
            var parts = AttachmentCatalog.Load();
            foreach (var item in Items)
            {
                if (item == null)
                {
                    problems.Add("An empty entry.");
                }
                else if (item.Category == ItemCategory.Weapon && (weapons == null || weapons.FindWeapon(item.Id) == null))
                {
                    problems.Add($"{item.Id}: no weapon with this id in the weapon catalog.");
                }
                else if (item.Category == ItemCategory.Ammo && (weapons == null || weapons.FindAmmo(item.Id) == null))
                {
                    problems.Add($"{item.Id}: no ammo with this id in the weapon catalog.");
                }
                else if (item.Category == ItemCategory.Attachment && (parts == null || parts.Find(item.Id) == null))
                {
                    problems.Add($"{item.Id}: no attachment with this id in the list of attachments.");
                }
            }

            if (problems.Count == 0)
            {
                problems.AddRange(ItemCatalog.Validate(Bake(weapons)));
            }

            return problems;
        }
    }
}
