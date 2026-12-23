using System;

namespace Game.Inventory
{
    /// <summary>What a character can carry without a backpack (ADR 007 I3). Design data.</summary>
    public readonly struct CarrySettings
    {
        public readonly int BaseSlots;
        public readonly int BaseCarryGrams;

        public CarrySettings(int baseSlots, int baseCarryGrams)
        {
            if (baseSlots < 1 || baseSlots > ItemCatalog.MaxExtraSlots)
            {
                throw new ArgumentOutOfRangeException(nameof(baseSlots), baseSlots, $"1..{ItemCatalog.MaxExtraSlots}");
            }

            if (baseCarryGrams < 0 || baseCarryGrams > ItemCatalog.MaxWeightGrams)
            {
                throw new ArgumentOutOfRangeException(nameof(baseCarryGrams), baseCarryGrams, $"0..{ItemCatalog.MaxWeightGrams}");
            }

            BaseSlots = baseSlots;
            BaseCarryGrams = baseCarryGrams;
        }
    }

    /// <summary>Slot and weight rules. Shared, so the client can grey out what the server would refuse.</summary>
    public static class CarryRules
    {
        public const int EquipSlotCount = 7;

        /// <summary>Backpack slots usable while <paramref name="backpack"/> (may be empty) is worn.</summary>
        public static int UsableSlots(ItemCatalog catalog, in CarrySettings carry, in ItemInstance backpack) =>
            carry.BaseSlots + (backpack.IsEmpty ? 0 : catalog[backpack.Item].ExtraSlots);

        /// <summary>Most grams a character may carry, worn items included.</summary>
        public static int LimitGrams(ItemCatalog catalog, in CarrySettings carry, in ItemInstance backpack) =>
            carry.BaseCarryGrams + (backpack.IsEmpty ? 0 : catalog[backpack.Item].ExtraCarryGrams);

        /// <summary>Weight of an item or stack with the rounds in it and the parts on it, grams.</summary>
        public static long WeightGrams(ItemCatalog catalog, in ItemInstance item)
        {
            if (item.IsEmpty)
            {
                return 0;
            }

            var grams = (long)catalog[item.Item].WeightGrams * item.Quantity;
            if (item.LoadedRounds > 0)
            {
                grams += (long)catalog[item.LoadedAmmo].WeightGrams * item.LoadedRounds;
            }

            for (var place = 0; place < WeaponParts.Places && !item.Parts.IsEmpty; place++)
            {
                var part = catalog.PartItem(item.Parts[place]);
                grams += part >= 0 ? catalog[part].WeightGrams : 0;
            }

            return grams;
        }

        public static bool Fits(ItemSettings item, EquipSlot slot) => ((int)item.EquipSlots >> (int)slot & 1) != 0;
    }
}
