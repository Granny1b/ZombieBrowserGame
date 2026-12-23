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

        // ---- Attachments (ADR 034), from the AttachmentDefinition with the same id.

        /// <summary>Its number on a weapon (<see cref="WeaponParts"/>), 1 and up; 0 = it is not a part.</summary>
        public int PartNumber;

        /// <summary>The one place it goes, below <see cref="WeaponParts.Places"/>.</summary>
        public int PartPlace;

        /// <summary>The weapons it fits.</summary>
        public string[] PartWeaponIds = Array.Empty<string>();

        /// <summary>Those of them that come with it: fitting a found one would use it up for nothing.</summary>
        public string[] PartStandardOnIds = Array.Empty<string>();

        /// <summary>Rounds it adds to the weapon's magazine.</summary>
        public int PartRounds;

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

        // ---- What using it does (ADR 023 S3). Only on usable items; never on worn ones.

        /// <summary>Server ticks a use takes; 0 = used up at once, without an effect of the survival layer.</summary>
        public int UseTicks;

        /// <summary>Health it gives back, centi-HP.</summary>
        public int HealCentiHp;

        public bool StopsBleeding;

        /// <summary>Food it adds, per mille of a full bar.</summary>
        public int FoodPermille;

        /// <summary>Water it adds, per mille of a full bar.</summary>
        public int WaterPermille;

        /// <summary>It has a use time or does something when used.</summary>
        public bool HasUseEffect => UseTicks > 0 || HealCentiHp > 0 || StopsBleeding || FoodPermille > 0 || WaterPermille > 0;

        internal ItemSettings Copy()
        {
            var copy = (ItemSettings)MemberwiseClone();
            copy.AmmoIds = AmmoIds != null ? (string[])AmmoIds.Clone() : Array.Empty<string>();
            copy.PartWeaponIds = PartWeaponIds != null ? (string[])PartWeaponIds.Clone() : Array.Empty<string>();
            copy.PartStandardOnIds = PartStandardOnIds != null ? (string[])PartStandardOnIds.Clone() : Array.Empty<string>();
            return copy;
        }
    }
}
