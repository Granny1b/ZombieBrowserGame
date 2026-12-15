using System;

namespace Game.Inventory
{
    /// <summary>
    /// What an item is, as the rules see it (ADR 007 I1): the engine-free values an <c>ItemDefinition</c> asset is baked
    /// into, as <c>WeaponDefinition</c> is baked into <c>WeaponSettings</c>. Integers only. Magazine size and ammo of a
    /// weapon come from its <c>WeaponDefinition</c>, so they are edited in one place. <see cref="ItemCatalog"/> copies and
    /// validates it; do not change it afterwards.
    /// </summary>
    public sealed class ItemSettings
    {
        /// <summary>Stable id (<c>weapon.*</c>, <c>ammo.*</c>, <c>backpack.*</c>, ...).</summary>
        public string Id = string.Empty;

        public ItemCategory Category;

        /// <summary>Most units in one slot; 1 = does not stack.</summary>
        public int MaxStack = 1;

        /// <summary>Weight of one unit, grams.</summary>
        public int WeightGrams;

        public EquipSlotFlags EquipSlots;

        /// <summary>Weapons: rounds the weapon holds (0 = melee).</summary>
        public int MagazineSize;

        /// <summary>Weapons: the ammo it accepts, the usual one first.</summary>
        public string[] AmmoIds = Array.Empty<string>();

        /// <summary>0 = does not wear.</summary>
        public int MaxDurability;

        /// <summary>Armor and helmets: damage stopped, permille (ADR 005 W9).</summary>
        public int ArmorPermille;

        /// <summary>Backpacks: slots added to the character's base slots.</summary>
        public int ExtraSlots;

        /// <summary>Backpacks: grams added to the character's carry limit.</summary>
        public int ExtraCarryGrams;

        /// <summary>A <c>Use</c> request may consume it.</summary>
        public bool Usable;

        internal ItemSettings Copy()
        {
            var copy = (ItemSettings)MemberwiseClone();
            copy.AmmoIds = AmmoIds != null ? (string[])AmmoIds.Clone() : Array.Empty<string>();
            return copy;
        }
    }
}
