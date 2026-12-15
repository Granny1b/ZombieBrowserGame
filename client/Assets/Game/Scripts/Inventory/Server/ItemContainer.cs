using System;
using System.Collections.Generic;

namespace Game.Inventory.Server
{
    /// <summary>
    /// A row of slots with one owner. Read-only from outside: only <see cref="InventoryWorld"/> writes, inside a
    /// transaction.
    /// </summary>
    public sealed class ItemContainer
    {
        private readonly List<ItemInstance> _slots;

        internal ItemContainer(int id, ContainerKind kind, ItemOwner owner, int slots)
        {
            Id = id;
            Kind = kind;
            Owner = owner;
            _slots = new List<ItemInstance>(slots);
            Resize(slots);
        }

        public int Id { get; }

        public ContainerKind Kind { get; }

        public ItemOwner Owner { get; }

        /// <summary>
        /// Slots it has. A character's backpack always has room for the largest pack; how many of them can be used is
        /// <see cref="CharacterInventory.UsableSlots"/>.
        /// </summary>
        public int SlotCount => _slots.Count;

        public ItemInstance this[int slot] => _slots[slot];

        public bool IsEmpty => _slots.TrueForAll(s => s.IsEmpty);

        internal void Set(int slot, in ItemInstance item) => _slots[slot] = item;

        internal void Resize(int count)
        {
            if (_slots.Count > count)
            {
                _slots.RemoveRange(count, _slots.Count - count);
            }

            while (_slots.Count < count)
            {
                _slots.Add(default);
            }
        }

        /// <summary>First empty slot below <paramref name="usable"/>, -1 when full.</summary>
        internal int FirstFree(int usable)
        {
            for (var i = 0; i < usable; i++)
            {
                if (_slots[i].IsEmpty)
                {
                    return i;
                }
            }

            return -1;
        }
    }

    /// <summary>What one character carries: two containers and the limits that span them.</summary>
    public sealed class CharacterInventory
    {
        private readonly InventoryWorld _world;

        internal CharacterInventory(Guid id, InventoryWorld world, ItemContainer equipment, ItemContainer backpack)
        {
            Id = id;
            _world = world;
            Equipment = equipment;
            Backpack = backpack;
        }

        public Guid Id { get; }

        /// <summary>One slot per <see cref="EquipSlot"/>.</summary>
        public ItemContainer Equipment { get; }

        public ItemContainer Backpack { get; }

        public int UsableSlots => CarryRules.UsableSlots(_world.Catalog, _world.Carry, Equipment[(int)EquipSlot.Backpack]);

        public int LimitGrams => CarryRules.LimitGrams(_world.Catalog, _world.Carry, Equipment[(int)EquipSlot.Backpack]);

        public long CarriedGrams => Weigh(Equipment) + Weigh(Backpack);

        /// <summary>Units of <paramref name="item"/> in the backpack: for ammo, the weapon's reserve (ADR 007 I5).</summary>
        public int CountInBackpack(int item)
        {
            var count = 0;
            for (var i = 0; i < Backpack.SlotCount; i++)
            {
                if (!Backpack[i].IsEmpty && Backpack[i].Item == item)
                {
                    count += Backpack[i].Quantity;
                }
            }

            return count;
        }

        private long Weigh(ItemContainer container)
        {
            long grams = 0;
            for (var i = 0; i < container.SlotCount; i++)
            {
                grams += CarryRules.WeightGrams(_world.Catalog, container[i]);
            }

            return grams;
        }
    }
}
