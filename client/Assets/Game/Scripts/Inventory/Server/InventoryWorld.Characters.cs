using System;
using System.Collections.Generic;

namespace Game.Inventory.Server
{
    /// <summary>One item of a saved character and its place.</summary>
    public readonly struct StoredItem
    {
        /// <summary>In an equipment slot, else in the backpack.</summary>
        public readonly bool Equipped;

        public readonly int Slot;
        public readonly ItemInstance Item;

        public StoredItem(bool equipped, int slot, in ItemInstance item)
        {
            Equipped = equipped;
            Slot = slot;
            Item = item;
        }
    }

    /// <summary>Characters that come from the API and go back to it (ADR 011 S6).</summary>
    public sealed partial class InventoryWorld
    {
        /// <summary>
        /// Puts a saved character in the world with every item exactly where it was, whatever today's limits say. Not in the
        /// journal: the API has it already. Call <see cref="Repair"/> next. Nothing happened when it throws.
        /// </summary>
        /// <exception cref="ArgumentException">The items cannot all be put there.</exception>
        public CharacterInventory LoadCharacter(Guid id, IReadOnlyList<StoredItem> items)
        {
            RefuseWhileBusy();
            var slots = 0;
            var ids = new HashSet<Guid>();
            var places = new HashSet<(bool, int)>();
            foreach (var stored in items)
            {
                var item = stored.Item;
                if (item.IsEmpty || !Catalog.IsItem(item.Item) || item.Quantity < 1 || item.Durability < 0 || item.LoadedRounds < 0 ||
                    (item.LoadedRounds > 0 && !Catalog.IsItem(item.LoadedAmmo)) || HasUnknownPart(item) || stored.Slot < 0 ||
                    (stored.Equipped && stored.Slot >= CarryRules.EquipSlotCount))
                {
                    throw new ArgumentException($"Not an item or not a place: {item} in slot {stored.Slot}.", nameof(items));
                }

                if (Index.ContainsKey(item.Id) || !ids.Add(item.Id) || !places.Add((stored.Equipped, stored.Slot)))
                {
                    throw new ArgumentException($"{item.Id}, or something in its slot {stored.Slot}, is there already.", nameof(items));
                }

                slots = stored.Equipped ? slots : Math.Max(slots, stored.Slot + 1);
            }

            var character = AddCharacter(id);
            character.Backpack.Resize(Math.Max(slots, character.Backpack.SlotCount));
            foreach (var stored in items)
            {
                var container = stored.Equipped ? character.Equipment : character.Backpack;
                container.Set(stored.Slot, stored.Item);
                Index.Add(stored.Item.Id, new SlotAddress(container.Id, stored.Slot));
                AddUnits(Catalog, _created, stored.Item, 1);
            }

            return character;
        }

        /// <summary>
        /// Takes a character out of the world with everything it carries, and its stash. Not in the journal: in the API
        /// everything stays whose it is. False when it is not here.
        /// </summary>
        public bool UnloadCharacter(Guid id)
        {
            RefuseWhileBusy();
            if (!_characters.TryGetValue(id, out var character))
            {
                return false;
            }

            TakeOut(character.Equipment);
            TakeOut(character.Backpack);
            if (character.Stash != null)
            {
                TakeOut(character.Stash.Items);
            }

            return RemoveCharacter(id);
        }

        private bool HasUnknownPart(in ItemInstance item)
        {
            for (var place = 0; place < WeaponParts.Places; place++)
            {
                if (item.Parts[place] != 0 && Catalog.PartItem(item.Parts[place]) < 0)
                {
                    return true;
                }
            }

            return false;
        }

        private void TakeOut(ItemContainer container)
        {
            for (var slot = 0; slot < container.SlotCount; slot++)
            {
                var item = container[slot];
                if (!item.IsEmpty)
                {
                    AddUnits(Catalog, _used, item, 1);
                    Index.Remove(item.Id);
                    container.Set(slot, default);
                }
            }
        }

        /// <summary>
        /// The content may have changed since a character was saved, and every later operation insists on its limits. Ordinary
        /// operations, in the journal, put right what is no longer allowed, first in the stash and then on the character: a part
        /// that no longer goes on its weapon comes off, rounds that do not fit become stacks, better than new becomes new, a stack that is too big is split. What finds no room on
        /// the character goes to its stash, and only then to the ground. Nothing leaves the stash (<see cref="LoadStash"/>
        /// made sure there is room). More slots or weight than allowed may stay (ADR 007 I3).
        /// </summary>
        public List<InventoryResult> Repair(Guid id)
        {
            var results = new List<InventoryResult>();
            var character = FindCharacter(id);
            if (character == null)
            {
                return results;
            }

            // By id: any operation may tidy the backpack and move others.
            var items = new List<Guid>();
            foreach (var container in new[] { character.Equipment, character.Backpack })
            {
                for (var slot = 0; slot < container.SlotCount; slot++)
                {
                    if (!container[slot].IsEmpty)
                    {
                        items.Add(container[slot].Id);
                    }
                }
            }

            if (character.Stash != null)
            {
                RepairStash(character.Stash, results);
            }

            foreach (var item in items)
            {
                while (RepairStep(character, item) is { } step)
                {
                    if (!step.Ok)
                    {
                        throw new InvalidOperationException($"Could not put item {item} right: {step.Error}.");
                    }

                    results.Add(step);
                }
            }

            return results;
        }

        /// <summary>The next thing that has to change on this item, done. Null = it is fine.</summary>
        private InventoryResult? RepairStep(CharacterInventory character, Guid id)
        {
            if (!TryFind(id, out var at, out var item))
            {
                return null;
            }

            var settings = Catalog[item.Item];
            var wrong = Catalog.FirstWrongPart(item.Item, item.Parts);
            if (wrong >= 0)
            {
                return Run(ItemChangeReason.Unfit, tx =>
                {
                    tx.AllowInvalid = true; // the next steps look after the rest
                    tx.Set(at, item.WithParts(item.Parts.With(wrong, 0)));
                    var part = new ItemInstance(tx.Mint(), Catalog.PartItem(item.Parts[wrong]), 1);
                    tx.Set(FreePlace(tx, character), part);
                    tx.Relate(part.Id, id);
                    return InventoryError.None;
                });
            }

            var surplus = SurplusRounds(item);
            if (surplus > 0)
            {
                return Run(ItemChangeReason.Unloaded, tx =>
                {
                    tx.AllowInvalid = true; // the next steps look after the rest
                    tx.Set(at, item.WithLoaded(item.LoadedAmmo, item.LoadedRounds - surplus));
                    for (var left = surplus; left > 0;)
                    {
                        var stack = new ItemInstance(tx.Mint(), item.LoadedAmmo, Math.Min(left, Catalog[item.LoadedAmmo].MaxStack));
                        tx.Set(FreePlace(tx, character), stack);
                        tx.Relate(stack.Id, id);
                        left -= stack.Quantity;
                    }

                    return InventoryError.None;
                });
            }

            if (item.Durability > settings.MaxDurability)
            {
                return Run(ItemChangeReason.Worn, tx =>
                {
                    tx.AllowInvalid = true;
                    tx.Set(at, item.WithDurability(settings.MaxDurability));
                    return InventoryError.None;
                });
            }

            if (item.Quantity > settings.MaxStack)
            {
                return Run(ItemChangeReason.Split, tx =>
                {
                    tx.AllowInvalid = true;
                    var part = Math.Min(settings.MaxStack, item.Quantity - settings.MaxStack);
                    var split = new ItemInstance(tx.Mint(), item.Item, part, item.Durability);
                    tx.Set(at, item.WithQuantity(item.Quantity - part));
                    tx.Set(FreePlace(tx, character), split);
                    tx.Relate(id, split.Id);
                    tx.Relate(split.Id, id);
                    return InventoryError.None;
                });
            }

            if (at.Container == character.Equipment.Id && !CarryRules.Fits(settings, (EquipSlot)at.Slot))
            {
                return Run(ItemChangeReason.Move, tx =>
                {
                    tx.Set(at, default);
                    tx.Set(FreePlace(tx, character), item);
                    return InventoryError.None;
                });
            }

            return null;
        }

        /// <summary>The ground is the last resort: there anybody can take it (ADR 020 Z3).</summary>
        private SlotAddress FreePlace(InventoryTransaction tx, CharacterInventory character)
        {
            var free = character.Backpack.FirstFree(character.UsableSlots);
            if (free >= 0)
            {
                return new SlotAddress(character.Backpack.Id, free);
            }

            free = character.Stash?.Items.FirstFree(character.Stash.UsableSlots) ?? -1;
            return free >= 0
                ? new SlotAddress(character.Stash.Items.Id, free)
                : new SlotAddress(Ground.Id, tx.FreeSlot(Ground, Ground.SlotCount));
        }

        private void RefuseWhileBusy()
        {
            RefuseInPreview();
            if (_busy)
            {
                throw new InvalidOperationException("An inventory operation is running.");
            }
        }
    }
}
