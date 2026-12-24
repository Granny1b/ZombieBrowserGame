namespace Game.Inventory
{
    /// <summary>
    /// One thing a player carries, for somebody who only looks (<see cref="IInventoryServer.TryLook"/>). Plain values without a
    /// handle or a UUID: nothing can be asked for with it.
    /// </summary>
    public readonly struct CarriedItem
    {
        /// <summary>Worn or in the hands (<see cref="InventoryPlace.Equipment"/>), or in the backpack.</summary>
        public readonly InventoryPlace Place;

        /// <summary>An <see cref="EquipSlot"/>, or the slot of the backpack.</summary>
        public readonly int Slot;

        /// <summary>Index in the item catalog.</summary>
        public readonly int Item;

        public readonly int Amount;

        /// <summary>Rounds in a weapon.</summary>
        public readonly int Rounds;

        /// <summary>Its durability, in the units of the item's definition.</summary>
        public readonly int Condition;

        /// <summary>What is fitted to a weapon (ADR 034).</summary>
        public readonly WeaponParts Parts;

        public CarriedItem(InventoryPlace place, int slot, in ItemInstance item)
            : this(place, slot, item.Item, item.Quantity, item.LoadedRounds, item.Durability, item.Parts)
        {
        }

        public CarriedItem(InventoryPlace place, int slot, int item, int amount, int rounds, int condition, WeaponParts parts) =>
            (Place, Slot, Item, Amount, Rounds, Condition, Parts) = (place, slot, item, amount, rounds, condition, parts);
    }
}
