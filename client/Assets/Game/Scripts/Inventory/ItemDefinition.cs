using System;
using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using Game.Weapons;
using UnityEngine;

namespace Game.Inventory
{
    /// <summary>
    /// What an item is (ADR 007 I1), shared by server and clients. <see cref="Bake"/> turns it into the engine-free
    /// <see cref="ItemSettings"/> the rules use. A weapon's magazine and ammo are not repeated here: they come from the
    /// <see cref="WeaponDefinition"/> with the same id.
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Items/Item", fileName = "item.new")]
    public sealed class ItemDefinition : ScriptableObject
    {
        [Tooltip("Stable forever: weapon.*, ammo.*, armor.*, helmet.*, backpack.*, med.*, food.*, drink.*, attachment.*, misc.*")]
        public string Id = "misc.new";

        public string DisplayName = "New item";
        public ItemCategory Category;

        [Min(1), Tooltip("1 = does not stack.")]
        public int MaxStack = 1;

        [Min(0), Tooltip("One unit, grams.")]
        public int WeightGrams = 100;

        [Tooltip("The equipment slots it fits.")]
        public EquipSlotFlags EquipSlots;

        [Min(0), Tooltip("0 = does not wear.")]
        public int MaxDurability;

        [Range(0, 1000), Tooltip("Armor and helmets: share of a hit stopped, permille. It wears by what it stops (durability = health points).")]
        public int ArmorPermille;

        [Min(0), Tooltip("Backpacks: slots on top of the base slots.")]
        public int ExtraSlots;

        [Min(0), Tooltip("Backpacks: grams on top of the base limit.")]
        public int ExtraCarryGrams;

        [Tooltip("Can be used up (a bandage).")]
        public bool Usable;

        [Header("When used (ADR 023)")]
        [Min(0), Tooltip("Seconds the use takes; the player can walk meanwhile. 0 = used up at once, without an effect.")]
        public float UseSeconds;

        [Min(0), Tooltip("HP it gives back.")]
        public int HealHp;

        [Tooltip("It stops bleeding.")]
        public bool StopsBleeding;

        [Range(0, 100), Tooltip("Percent of a full food bar it adds.")]
        public int FoodPercent;

        [Range(0, 100), Tooltip("Percent of a full water bar it adds.")]
        public int WaterPercent;

        /// <summary><see cref="UseSeconds"/> in server ticks, as the rules and the hash see it.</summary>
        public int UseTicks => UseSeconds > 0f ? Mathf.RoundToInt(UseSeconds * NetworkTimings.ServerTickRate) : 0;

        [Tooltip("Asset id of the model, never a paid file. Empty = the grey-box stand-in.")]
        public string ModelId = string.Empty;

        [Tooltip("Asset id of the icon.")]
        public string IconId = string.Empty;

        /// <param name="parts">Null = nothing is a part of a weapon (a single item in a tool or test).</param>
        public ItemSettings Bake(WeaponCatalog weapons, AttachmentCatalog parts = null)
        {
            var settings = new ItemSettings
            {
                Id = Id, Category = Category, MaxStack = MaxStack, WeightGrams = WeightGrams, EquipSlots = EquipSlots,
                MaxDurability = MaxDurability, ArmorPermille = ArmorPermille, ExtraSlots = ExtraSlots,
                ExtraCarryGrams = ExtraCarryGrams, Usable = Usable, UseTicks = UseTicks, HealCentiHp = HealHp * 100,
                StopsBleeding = StopsBleeding, FoodPermille = FoodPercent * 10, WaterPermille = WaterPercent * 10,
            };
            var weapon = Category == ItemCategory.Weapon && weapons != null ? weapons.FindWeapon(Id) : null;
            if (weapon != null && !weapon.IsMelee)
            {
                var ammo = new List<string> { weapon.AmmoId };
                foreach (var id in weapon.CompatibleAmmoIds ?? Array.Empty<string>())
                {
                    if (!ammo.Contains(id))
                    {
                        ammo.Add(id);
                    }
                }

                settings.MagazineSize = weapon.MagazineSize;
                settings.AmmoIds = ammo.ToArray();
            }

            var number = Category == ItemCategory.Attachment && parts != null
                ? Array.FindIndex(parts.Attachments, a => a != null && a.Id == Id) + 1
                : 0;
            if (number > 0)
            {
                // ADR 034: like a weapon's magazine, what a part does comes from the attachment with the same id.
                var part = parts.Attachments[number - 1];
                settings.PartNumber = number;
                settings.PartPlace = PlaceOf(part.Slot);
                settings.PartRounds = part.Effects.MagazineRounds;
                settings.PartWeaponIds = Array.ConvertAll(
                    Array.FindAll(weapons != null ? weapons.Weapons : Array.Empty<WeaponDefinition>(), part.Fits), w => w.Id);
                settings.PartStandardOnIds = Array.FindAll(settings.PartWeaponIds,
                    id => parts.StandardOf(weapons.FindWeapon(id), part.Slot) == part);
            }

            return settings;
        }

        /// <summary>The place of a part among the five of <see cref="WeaponParts"/>: the number of the flag's bit. -1 = none.</summary>
        public static int PlaceOf(AttachmentSlotFlags slot)
        {
            for (var place = 0; place < WeaponParts.Places; place++)
            {
                if ((int)slot == 1 << place)
                {
                    return place;
                }
            }

            return -1;
        }

        /// <summary>What the rules use; names and asset ids are not part of it.</summary>
        public uint ComputeHash()
        {
            var h = StableHash.Add(StableHash.Begin(), Id ?? string.Empty);
            h = StableHash.Add(h, (int)Category);
            h = StableHash.Add(h, MaxStack);
            h = StableHash.Add(h, WeightGrams);
            h = StableHash.Add(h, (int)EquipSlots);
            h = StableHash.Add(h, MaxDurability);
            h = StableHash.Add(h, ArmorPermille);
            h = StableHash.Add(h, ExtraSlots);
            h = StableHash.Add(h, ExtraCarryGrams);
            h = StableHash.Add(h, Usable);
            h = StableHash.Add(h, UseTicks);
            h = StableHash.Add(h, HealHp);
            h = StableHash.Add(h, StopsBleeding);
            h = StableHash.Add(h, FoodPercent);
            return StableHash.Add(h, WaterPercent);
        }
    }
}
