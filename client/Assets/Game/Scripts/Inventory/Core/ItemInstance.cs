using System;

namespace Game.Inventory
{
    /// <summary>
    /// One real item or stack (ADR 007 I1). Immutable: changing an item means writing a new value to its slot, which is what
    /// makes undo possible. <c>default</c> is an empty slot.
    /// </summary>
    public readonly struct ItemInstance : IEquatable<ItemInstance>
    {
        /// <summary>UUID, never reused.</summary>
        public readonly Guid Id;

        /// <summary>Index in the <see cref="ItemCatalog"/>.</summary>
        public readonly int Item;

        public readonly int Quantity;
        public readonly int Durability;

        /// <summary>Rounds in the weapon.</summary>
        public readonly int LoadedRounds;

        /// <summary>What is fitted to the weapon (ADR 034). It belongs to it like its rounds and goes wherever it goes.</summary>
        public readonly WeaponParts Parts;

        private readonly int _loadedAmmoPlusOne;

        public ItemInstance(Guid id, int item, int quantity, int durability = 0, int loadedAmmo = -1, int loadedRounds = 0,
            WeaponParts parts = default)
        {
            Id = id;
            Item = item;
            Quantity = quantity;
            Durability = durability;
            LoadedRounds = loadedRounds;
            Parts = parts;

            // One way to write "empty", so equal items compare equal.
            _loadedAmmoPlusOne = loadedRounds == 0 ? 0 : loadedAmmo + 1;
        }

        public bool IsEmpty => Id == Guid.Empty;

        /// <summary>Catalog index of the rounds in the weapon, -1 when it is empty.</summary>
        public int LoadedAmmo => _loadedAmmoPlusOne - 1;

        public ItemInstance WithQuantity(int quantity) =>
            new ItemInstance(Id, Item, quantity, Durability, LoadedAmmo, LoadedRounds, Parts);

        public ItemInstance WithDurability(int durability) =>
            new ItemInstance(Id, Item, Quantity, durability, LoadedAmmo, LoadedRounds, Parts);

        public ItemInstance WithLoaded(int ammo, int rounds) =>
            new ItemInstance(Id, Item, Quantity, Durability, ammo, rounds, Parts);

        public ItemInstance WithParts(WeaponParts parts) =>
            new ItemInstance(Id, Item, Quantity, Durability, LoadedAmmo, LoadedRounds, parts);

        public bool Equals(ItemInstance o) =>
            Id == o.Id && Item == o.Item && Quantity == o.Quantity && Durability == o.Durability &&
            LoadedRounds == o.LoadedRounds && _loadedAmmoPlusOne == o._loadedAmmoPlusOne && Parts.Equals(o.Parts);

        public override bool Equals(object obj) => obj is ItemInstance other && Equals(other);

        public override int GetHashCode() => Id.GetHashCode();

        public override string ToString() =>
            IsEmpty ? "empty" : $"{Id} #{Item} x{Quantity} d{Durability} {LoadedRounds}@{LoadedAmmo}{(Parts.IsEmpty ? string.Empty : $" parts {Parts}")}";
    }

    /// <summary>An item to create: a loot roll or a line of the starter kit. Amounts above the stack size become several stacks.</summary>
    public readonly struct ItemSpec : IEquatable<ItemSpec>
    {
        public readonly int Item;
        public readonly int Quantity;

        /// <summary>Weapons: rounds in it, of the weapon's usual ammo.</summary>
        public readonly int LoadedRounds;

        /// <summary>-1 = as new.</summary>
        public readonly int Durability;

        public ItemSpec(int item, int quantity = 1, int loadedRounds = 0, int durability = -1)
        {
            Item = item;
            Quantity = quantity;
            LoadedRounds = loadedRounds;
            Durability = durability;
        }

        public bool Equals(ItemSpec o) =>
            Item == o.Item && Quantity == o.Quantity && LoadedRounds == o.LoadedRounds && Durability == o.Durability;

        public override bool Equals(object obj) => obj is ItemSpec other && Equals(other);

        public override int GetHashCode() => unchecked(((Item * 397 ^ Quantity) * 397 ^ LoadedRounds) * 397 ^ Durability);

        public override string ToString() => $"#{Item} x{Quantity} loaded {LoadedRounds} d{Durability}";
    }
}
