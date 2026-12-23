using System;
using System.Collections.Generic;

namespace Game.Inventory.Server
{
    /// <summary>
    /// One all-or-nothing change of the world (ADR 007 I4). Operations write slots freely; the old value of every slot is
    /// kept. <see cref="Check"/> then judges the result, not the steps, and <see cref="Rollback"/> restores everything.
    /// </summary>
    internal sealed class InventoryTransaction
    {
        private struct Touched
        {
            public Guid Id;

            /// <summary>The item and its place when the transaction started; empty and nowhere for a new one.</summary>
            public ItemInstance Before;

            public SlotAddress From;
            public Guid Related;
        }

        private readonly InventoryWorld _world;
        private readonly Dictionary<SlotAddress, ItemInstance> _slots = new Dictionary<SlotAddress, ItemInstance>();
        private readonly List<SlotAddress> _slotOrder = new List<SlotAddress>();
        private readonly Dictionary<Guid, int> _itemIndex = new Dictionary<Guid, int>();
        private readonly List<Touched> _items = new List<Touched>();
        private readonly HashSet<Guid> _minted = new HashSet<Guid>();
        private readonly Dictionary<int, int> _grown = new Dictionary<int, int>();

        internal InventoryTransaction(InventoryWorld world) => _world = world;

        /// <summary>Units created and used up on purpose, per item type. Everything else has to balance.</summary>
        internal Dictionary<int, long> Created { get; } = new Dictionary<int, long>();

        internal Dictionary<int, long> Used { get; } = new Dictionary<int, long>();

        /// <summary>Reported in <see cref="InventoryResult.Amount"/> and <see cref="InventoryResult.Item"/>.</summary>
        internal int Amount { get; set; }

        internal Guid ResultItem { get; set; }

        /// <summary>Only for <see cref="InventoryWorld.Repair"/>: what it changes may still be above another limit.</summary>
        internal bool AllowInvalid { get; set; }

        internal bool IgnoreWeight { get; set; }

        /// <summary>Whose limit refused the result (<see cref="InventoryError.NoSpace"/>, <see cref="InventoryError.TooHeavy"/>).</summary>
        internal Guid Refused { get; private set; }

        internal ItemInstance this[SlotAddress at] => _world.ContainerAt(at)[at.Slot];

        internal void Set(SlotAddress at, in ItemInstance item)
        {
            var container = _world.ContainerAt(at);
            var old = container[at.Slot];
            Touch(old.Id);
            Touch(item.Id);
            if (!_slots.ContainsKey(at))
            {
                _slots.Add(at, old);
                _slotOrder.Add(at);
            }

            container.Set(at.Slot, item);
            if (!old.IsEmpty && _world.Index.TryGetValue(old.Id, out var place) && place.Equals(at))
            {
                _world.Index.Remove(old.Id);
            }

            if (!item.IsEmpty)
            {
                _world.Index[item.Id] = at;
            }
        }

        /// <summary>An id for a new item (a spawn or the taken half of a split).</summary>
        internal Guid Mint()
        {
            var id = _world.NextId();
            _minted.Add(id);
            return id;
        }

        internal void Create(int item, long units) => Add(Created, item, units);

        internal void Use(int item, long units) => Add(Used, item, units);

        /// <summary>Records the other side of a split, merge, load or unload on <paramref name="id"/>'s change.</summary>
        internal void Relate(Guid id, Guid related)
        {
            var i = Touch(id);
            var touched = _items[i];
            touched.Related = related;
            _items[i] = touched;
        }

        /// <summary>A free slot of a container; the ground grows when it is full. -1 when there is none.</summary>
        internal int FreeSlot(ItemContainer container, int usable)
        {
            var free = container.FirstFree(usable);
            if (free >= 0 || container.Kind != ContainerKind.Ground)
            {
                return free;
            }

            if (!_grown.ContainsKey(container.Id))
            {
                _grown.Add(container.Id, container.SlotCount);
            }

            container.Resize(container.SlotCount + 1);
            return container.SlotCount - 1;
        }

        private int Touch(Guid id)
        {
            if (id == Guid.Empty)
            {
                return -1;
            }

            if (_itemIndex.TryGetValue(id, out var i))
            {
                return i;
            }

            var touched = new Touched { Id = id };
            if (_world.Index.TryGetValue(id, out var at))
            {
                touched.From = at;
                touched.Before = this[at];
            }

            _itemIndex.Add(id, _items.Count);
            _items.Add(touched);
            return _items.Count - 1;
        }

        private static void Add(Dictionary<int, long> books, int item, long units)
        {
            books.TryGetValue(item, out var sum);
            books[item] = sum + units;
        }

        // ------------------------------------------------------------------ check

        /// <summary>Is the result allowed? Compacts a shrunken backpack first (ADR 007 I3).</summary>
        internal InventoryError Check()
        {
            var error = CheckSlots();
            if (error == InventoryError.None)
            {
                error = CompactBackpacks();
            }

            if (error == InventoryError.None)
            {
                error = CheckBooks();
            }

            return error == InventoryError.None && !IgnoreWeight ? CheckCarryLimits() : error;
        }

        private List<CharacterInventory> TouchedCharacters()
        {
            var characters = new List<CharacterInventory>();
            foreach (var at in _slotOrder)
            {
                var character = _world.CharacterOf(_world.ContainerAt(at).Owner);
                if (character != null && !characters.Contains(character))
                {
                    characters.Add(character);
                }
            }

            return characters;
        }

        private InventoryError CompactBackpacks()
        {
            foreach (var character in TouchedCharacters())
            {
                var usable = character.UsableSlots;
                var shrunk = usable < CarryRules.UsableSlots(_world.Catalog, _world.Carry, WornPackBefore(character));
                var backpack = character.Backpack;
                for (var slot = usable; slot < backpack.SlotCount; slot++)
                {
                    if (backpack[slot].IsEmpty)
                    {
                        continue;
                    }

                    var item = backpack[slot];
                    var at = new SlotAddress(backpack.Id, slot);
                    var free = backpack.FirstFree(usable);
                    if (free < 0)
                    {
                        // Already over the limit before this operation (a designer lowered it): as long as this slot was
                        // in use before, it is no worse, also when a swap put something else in it. Otherwise the
                        // character could not even change weapons any more.
                        if (!shrunk && (!_slots.TryGetValue(at, out var old) || !old.IsEmpty))
                        {
                            continue;
                        }

                        Refused = character.Id;
                        return InventoryError.NoSpace;
                    }

                    Set(at, default);
                    Set(new SlotAddress(backpack.Id, free), item);
                }
            }

            return InventoryError.None;
        }

        private InventoryError CheckSlots()
        {
            foreach (var at in _slotOrder)
            {
                var item = this[at];
                if (item.IsEmpty)
                {
                    continue;
                }

                if (!_world.Catalog.IsItem(item.Item) || _world.ContainerAt(at).IsLocked(at.Slot))
                {
                    return InventoryError.Internal;
                }

                if (AllowInvalid)
                {
                    continue;
                }

                if (_world.ContainerAt(at).Kind == ContainerKind.Equipment &&
                    !CarryRules.Fits(_world.Catalog[item.Item], (EquipSlot)at.Slot))
                {
                    return InventoryError.WrongSlot;
                }

                if (!InventoryWorld.IsValid(_world.Catalog, item))
                {
                    return InventoryError.Internal;
                }
            }

            return InventoryError.None;
        }

        /// <summary>The safety net: no item in two places, none from nowhere, and every unit accounted for.</summary>
        private InventoryError CheckBooks()
        {
            var units = new Dictionary<int, long>();
            foreach (var at in _slotOrder)
            {
                var item = this[at];
                if (!item.IsEmpty && !(_world.Index.TryGetValue(item.Id, out var place) && place.Equals(at)))
                {
                    return InventoryError.Internal;
                }

                InventoryWorld.AddUnits(_world.Catalog, units, _slots[at], -1);
                InventoryWorld.AddUnits(_world.Catalog, units, item, 1);
            }

            foreach (var touched in _items)
            {
                var exists = _world.Index.TryGetValue(touched.Id, out var place);
                if (touched.Before.IsEmpty)
                {
                    if (exists && !_minted.Contains(touched.Id))
                    {
                        return InventoryError.Internal;
                    }

                    continue;
                }

                // Its old slot was never written, so it is still there: it may not be anywhere else.
                if (!_slots.ContainsKey(touched.From) && !(exists && place.Equals(touched.From)))
                {
                    return InventoryError.Internal;
                }

                if (exists && this[place].Item != touched.Before.Item)
                {
                    return InventoryError.Internal;
                }
            }

            foreach (var pair in Created)
            {
                Add(units, pair.Key, -pair.Value);
            }

            foreach (var pair in Used)
            {
                Add(units, pair.Key, pair.Value);
            }

            foreach (var pair in units)
            {
                if (pair.Value != 0)
                {
                    return InventoryError.Internal;
                }
            }

            return InventoryError.None;
        }

        private InventoryError CheckCarryLimits()
        {
            foreach (var character in TouchedCharacters())
            {
                var grams = character.CarriedGrams;
                var limit = character.LimitGrams;
                if (grams <= limit)
                {
                    continue;
                }

                // Already too heavy (a designer lowered a limit): allow what makes it no worse.
                var gramsBefore = grams;
                foreach (var at in _slotOrder)
                {
                    if (_world.ContainerAt(at).Owner.IsCharacter(character.Id))
                    {
                        gramsBefore += CarryRules.WeightGrams(_world.Catalog, _slots[at]) -
                                       CarryRules.WeightGrams(_world.Catalog, this[at]);
                    }
                }

                if (grams > gramsBefore ||
                    limit < CarryRules.LimitGrams(_world.Catalog, _world.Carry, WornPackBefore(character)))
                {
                    Refused = character.Id;
                    return InventoryError.TooHeavy;
                }
            }

            return InventoryError.None;
        }

        private ItemInstance WornPackBefore(CharacterInventory character)
        {
            var at = new SlotAddress(character.Equipment.Id, (int)EquipSlot.Backpack);
            return _slots.TryGetValue(at, out var old) ? old : this[at];
        }

        // ------------------------------------------------------------------ finish

        /// <summary>One change per item that is different from before, in the order they were touched.</summary>
        internal List<ItemChange> BuildChanges(ItemChangeReason reason, long firstSequence)
        {
            var changes = new List<ItemChange>(_items.Count);
            foreach (var touched in _items)
            {
                var exists = _world.Index.TryGetValue(touched.Id, out var to);
                var after = exists ? this[to] : default;
                if (touched.Before.Equals(after) && touched.From.Equals(to))
                {
                    continue;
                }

                changes.Add(new ItemChange(firstSequence + changes.Count, reason, touched.Before, after, touched.From, to,
                    OwnerAt(touched.From), OwnerAt(to), touched.Related));
            }

            return changes;
        }

        private ItemOwner OwnerAt(SlotAddress at) => at.IsNowhere ? ItemOwner.World : _world.ContainerAt(at).Owner;

        internal void Rollback()
        {
            foreach (var pair in _slots)
            {
                _world.ContainerAt(pair.Key).Set(pair.Key.Slot, pair.Value);
            }

            foreach (var touched in _items)
            {
                if (touched.Before.IsEmpty)
                {
                    _world.Index.Remove(touched.Id);
                }
                else
                {
                    _world.Index[touched.Id] = touched.From;
                }
            }

            foreach (var pair in _grown)
            {
                _world.FindContainer(pair.Key).Resize(pair.Value);
            }
        }
    }
}
